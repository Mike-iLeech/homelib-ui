using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;
using MyHomeLib.Web.Services;
using MyHomeLib.Web.Services.Search;

namespace MyHomeLib.Web.Controllers;

public partial class ShelfController
{
    private static readonly SemaphoreSlim Queries = new(2);

    [HttpGet("search")]
    public async Task<IActionResult> Explore([FromServices] MeiliClient engine, [FromServices] GenreLabelService labels,
        CancellationToken ct)
    {
        if (!store.Ready) return StatusCode(503);
        var p = Request.Query;
        if (p.Sum(pair => pair.Value.Count) > 160) return BadRequest();
        string Read(string k) => p[k].ToString().Trim();
        var shelf = Read("shelf");
        if (shelf.Length > 0 && !Current) return Unauthorized();
        int page = int.TryParse(Read("page"), out var pageNo) ? Math.Clamp(pageNo, 1, 1000000) : 1;
        int size = int.TryParse(Read("size"), out var len) ? Math.Clamp(len, 1, 100) : 30;
        var sort = Read("order");
        var dir = sort.StartsWith('-') ? " DESC" : " ASC";
        var sortKey = sort.TrimStart('-') switch
        {
            "authors" => "b.authors", "series" => "b.series" + dir + ",b.num IS NULL,b.num",
            "genres" => "genreName(b.genres)", "lang" => "b.lang", "added" => "b.added", "title" => "b.title",
            _ => ""
        };
        var order = sortKey != "" ? sortKey + dir :
            shelf == "history" ? "m.downloaded DESC" : shelf == "feed" || Read("days") != "" ? "b.arrived DESC" :
            Read("q") != "" ? "hits.rowid" : Read("series") != "" ? "b.num IS NULL,b.num,b.title" : "b.rowid";
        var joins = "";
        var filters = new List<string>();
        var values = new List<object?>();
        string Bind(object? v)
        {
            values.Add(v);
            return "@p" + (values.Count - 1);
        }

        if (shelf == "feed")
        {
            filters.Add($"b.arrived>0 AND EXISTS (SELECT 1 FROM follows f JOIN json_each(b.people) j ON j.value=f.author COLLATE facet WHERE f.owner={Bind(Owner)} AND b.arrived>f.since)");
        }
        else if (shelf != "")
        {
            joins += $" JOIN marks m ON m.uid=b.uid AND m.owner={Bind(Owner)}";
            filters.Add(shelf switch
            {
                "history" => "m.downloaded>0", "favorites" => "m.favorite=1", "rated" => "m.stars>0",
                _ when shelf.StartsWith("list:") => $"EXISTS (SELECT 1 FROM json_each(m.shelves) WHERE value={Bind(shelf[5..])})",
                _ => "m.status=" + Bind(shelf)
            });
        }
        if (Read("days") is "1" or "7" or "30")
            filters.Add("b.arrived>=" + Bind(ShelfStore.Now - long.Parse(Read("days")) * 86400000L));
        foreach (var column in new[] { "annotation", "publisher", "translator" })
        {
            var needle = Read(column);
            if (needle.Length == 0) continue;
            if (!joins.Contains("JOIN details")) joins += " JOIN details d ON d.uid=b.uid";
            filters.Add($"instr(fold(d.{column}),{Bind(ShelfStore.Fold(needle))})>0");
        }
        string Genre(string code) => code.Equals("__no_genre__", StringComparison.OrdinalIgnoreCase) ? "b.genres='[]'" :
            $"EXISTS (SELECT 1 FROM json_each(b.genres) WHERE value={Bind(code)} COLLATE facet)";
        var series = Read("series");
        var excludedSeries = p["notSeries"].OfType<string>().ToArray();
        if (excludedSeries.Length > 0) filters.Add("b.uid NOT IN (SELECT uid FROM temp.excludedSeries)");
        var facetsOnly = filters.Count == 0 && joins.Length == 0 && Read("q") == "" && series == ""
            && !p.ContainsKey("author") && !p.ContainsKey("notAuthor")
            && !p.ContainsKey("yearFrom") && !p.ContainsKey("yearTo") && !p.ContainsKey("work");
        foreach (var field in new[] { "author", "lang", "notAuthor", "notLang", "notGenre" })
        {
            foreach (var value in p[field].OfType<string>())
            {
                var condition = field switch
                {
                    "author" or "notAuthor" => $"b.uid IN (SELECT uid FROM book_authors WHERE name={Bind(value.ToUpperInvariant())})",
                    "notGenre" => Genre(value),
                    _ => "b.lang=" + Bind(value) + " COLLATE facet"
                };
                filters.Add(field.StartsWith("not") ? "NOT (" + condition + ")" : condition);
            }
        }
        if (int.TryParse(Read("yearFrom"), out var from)) filters.Add("b.added>=" + Bind($"{from:D4}"));
        if (int.TryParse(Read("yearTo"), out var to)) filters.Add("b.added<=" + Bind($"{to:D4}-12-31") + " AND b.added<>''");
        if (Read("work") != "") filters.Add("b.work=(SELECT work FROM books WHERE uid=" + Bind(Read("work")) + ")");
        var grouped = Read("unique") == "1";
        var genres = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        List<string> ids;
        long total;
        await Queries.WaitAsync(ct);
        try
        {
            using var db = store.Open();
            db.CreateCollation("facet", StringComparer.OrdinalIgnoreCase.Compare);
            db.CreateFunction("fold", (string? s) => ShelfStore.Fold(s), isDeterministic: true);
            var locale = Read("locale") == "en" ? "en" : "ru";
            var names = new Dictionary<string, string>();
            db.CreateFunction("genreName", (string codes) =>
            {
                if (!names.TryGetValue(codes, out var value))
                {
                    var list = JsonSerializer.Deserialize<string[]>(codes)!;
                    value = ShelfStore.Fold(string.Join(", ", list.Select(code => labels.Label(code, locale))));
                    if (names.Count < 50000) names[codes] = value;
                }
                return value;
            }, isDeterministic: true);
            // Keep the same typo-tolerant AND search and ranking as the main catalog.
            if (excludedSeries.Length > 0)
                await CollectHits(engine, db, "", excludedSeries, true, ct);
            var unfiltered = filters.Count == 0 && joins.Length == 0 && Read("q") == "" && series == "";
            var source = " FROM books b";
            if (Read("q") != "" || series != "")
            {
                await CollectHits(engine, db, Read("q"), series.Length == 0 ? [] : [series], false, ct);
                source = " FROM temp.hits hits CROSS JOIN books b ON hits.uid=b.uid";
            }
            source += joins + " WHERE ";
            var where = filters.Count == 0 ? "1" : string.Join(" AND ", filters);
            // Scan potentially long annotations once for counts, facets and the page.
            if (joins.Contains("JOIN details"))
            {
                using var materialize = db.Sql("DROP TABLE IF EXISTS temp.matched; CREATE TEMP TABLE matched AS SELECT b.uid"
                    + source + where, values.ToArray());
                materialize.ExecuteNonQuery();
                joins = joins.Replace(" JOIN details d ON d.uid=b.uid", "");
                if (Read("q") != "") joins += " JOIN temp.hits hits ON hits.uid=b.uid";
                source = " FROM temp.matched x CROSS JOIN books b ON b.uid=x.uid" + joins + " WHERE ";
                where = "1";
            }
            // The common language/genre filters need only a few thousand distinct combinations.
            // Evaluate them once per combination, not once per book for both facets and totals.
            var start = (page - 1) * size;
            var offset = start;
            var genreOrder = sortKey == "genreName(b.genres)";
            long? bucketTotal = null;
            if (facetsOnly && !grouped && (!unfiltered || p["genre"].Count > 0 || genreOrder))
            {
                var wanted = p["genre"].OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
                var sortBuckets = genreOrder ? " ORDER BY genreName(b.genres)" + dir + ",b.genres" : "";
                using var counts = db.Sql("""
                    SELECT b.genres,sum(b.n) FROM
                        (SELECT genres,lang,count(*) n FROM books GROUP BY genres,lang) b
                    WHERE
                    """ + " " + where + " GROUP BY b.genres" + sortBuckets, values.ToArray());
                var matching = new List<string>();
                bucketTotal = 0;
                foreach (var (list, count) in counts.Rows(r => (r.GetString(0), r.GetInt32(1))))
                {
                    var codes = JsonSerializer.Deserialize<string[]>(list)!;
                    if (codes.Length == 0) codes = ["__no_genre__"];
                    if (page == 1)
                        foreach (var code in codes.Distinct(StringComparer.OrdinalIgnoreCase))
                            genres[code] = genres.GetValueOrDefault(code) + count;
                    if (wanted.Count != 0 && !wanted.Overlaps(codes)) continue;
                    if (genreOrder)
                    {
                        if (matching.Count == 0 && offset >= count) offset -= count;
                        else if (bucketTotal < start + size) matching.Add(list);
                    }
                    bucketTotal += count;
                }
                // Read only genre groups intersecting the requested page, also for deep pages.
                if (genreOrder)
                {
                    where += " AND b.genres IN (SELECT value FROM json_each(" + Bind(JsonSerializer.Serialize(matching)) + "))";
                    order += ",b.genres";
                }
            }
            else if (page == 1)
            {
                if (grouped)
                {
                    // Count a work once per genre, including a genre present only on a
                    // hidden edition. Selecting that genre can surface that edition.
                    using var counts = db.Sql("SELECT coalesce(lower(g.value),'__no_genre__'),count(DISTINCT b.work)"
                        + source.Replace(" WHERE ", " LEFT JOIN json_each(b.genres) g ON true WHERE ")
                        + where + " GROUP BY g.value COLLATE facet", values.ToArray());
                    genres = counts.Rows(r => (r.GetString(0), r.GetInt32(1))).ToDictionary();
                }
                else if (unfiltered)
                    genres = (await search.SearchCatalogAsync(new BookQuery(PageSize: 1), ct)).GenreCounts.ToDictionary();
                else
                {
                    using var counts = db.Sql("SELECT b.genres,count(*)" + source + where + " GROUP BY b.genres", values.ToArray());
                    foreach (var (list, count) in counts.Rows(r => (r.GetString(0), r.GetInt32(1))))
                    {
                        var codes = JsonSerializer.Deserialize<string[]>(list)!;
                        foreach (var code in codes.Length == 0 ? ["__no_genre__"] : codes.Distinct(StringComparer.OrdinalIgnoreCase))
                            genres[code] = genres.GetValueOrDefault(code) + count;
                    }
                }
            }
            ct.ThrowIfCancellationRequested();
            var include = p["genre"].OfType<string>().Select(Genre).ToArray();
            if (include.Length > 0) where += " AND (" + string.Join(" OR ", include) + ")";
            var scope = source + where;
            var countSql = grouped ? "SELECT count(DISTINCT b.work)" : "SELECT count(*)";
            using var countCmd = unfiltered && !grouped && include.Length == 0
                ? db.Sql("SELECT count(*) FROM books")
                : db.Sql(countSql + scope, values.ToArray());
            total = bucketTotal ?? (long)countCmd.ExecuteScalar()!;
            ct.ThrowIfCancellationRequested();
            var sql = "SELECT b.uid" + scope + (grouped ? " GROUP BY b.work HAVING min(b.rowid)" : "")
                + $" ORDER BY {order},b.rowid LIMIT {size} OFFSET {offset}";
            using var select = db.Sql(sql, values.ToArray());
            ids = start >= total ? [] : select.Rows(r => r.GetString(0));
            using var cleanup = db.Sql("DROP TABLE IF EXISTS temp.matched; DROP TABLE IF EXISTS temp.hits; DROP TABLE IF EXISTS temp.excludedSeries");
            cleanup.ExecuteNonQuery();
        }
        finally { Queries.Release(); }
        var books = new List<BookDocument>();
        foreach (var chunk in ids.Chunk(6))
            books.AddRange((await Task.WhenAll(chunk.Select(id => search.GetBookAsync(id, ct)))).OfType<BookDocument>());
        return Ok(new { books, total, page, pageSize = size, totalPages = (total + size - 1) / size, genreCounts = genres });
    }

    private async Task CollectHits(MeiliClient engine, SqliteConnection db, string term,
        string[] series, bool exclude, CancellationToken ct)
    {
        var table = exclude ? "excludedSeries" : "hits";
        using var create = db.Sql($"DROP TABLE IF EXISTS temp.{table}; CREATE TEMP TABLE {table}(uid TEXT PRIMARY KEY)");
        create.ExecuteNonQuery();
        var query = new MeiliSearchRequest
        {
            Q = RussianText.Fold(term), AttributesToRetrieve = ["uid"], HitsPerPage = 10000,
            Filter = series.Length == 0 ? null : ["(" + string.Join(" OR ",
                series.Select(s => "series = " + LibrarySearchService.Quote(s))) + ")"]
        };
        using var insert = db.Sql($"INSERT OR IGNORE INTO temp.{table} VALUES(@p0)", "");
        var key = (search.Status().IndexedAt, query.Q, query.Filter?.Single());
        if (store.Hits.TryGetValue(key, out string[]? cached) && cached != null)
        {
            foreach (var id in cached) Add(id);
            return;
        }

        List<string>? ids = null;
        while (true)
        {
            var result = await engine.SearchAsync(engine.IndexUid, query, ct);
            if (query.Page == 1 && result.TotalHits <= 30000) ids = new(result.TotalHits);
            foreach (var hit in result.Hits)
            {
                Add(hit.Uid);
                ids?.Add(hit.Uid);
            }
            if (query.Page >= result.TotalPages) break;
            query.Page++;
        }
        if (ids != null)
            store.Hits.Set(key, ids.ToArray(), new MemoryCacheEntryOptions()
                .SetSize(ids.Count + 32).SetAbsoluteExpiration(TimeSpan.FromMinutes(3)));

        void Add(string id)
        {
            ct.ThrowIfCancellationRequested();
            insert.Parameters[0].Value = id;
            insert.ExecuteNonQuery();
        }
    }
}
