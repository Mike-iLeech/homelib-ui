using System.IO.Compression;
using System.Text.Json;
using System.Xml;
using Microsoft.Data.Sqlite;
using MyHomeLib.Library;
using MyHomeLib.Web.Services.Search;

namespace MyHomeLib.Web.Services;

// Follow the committed Meili inventory, never an empty/unreachable SMB directory.
// A source checkpoint and its rows commit together. Do not mark the initial import as new.
public sealed class ShelfIndex(ShelfStore store, IndexState state, MeiliClient meili,
    BookDetails details, ILogger<ShelfIndex> log) : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private DateTimeOffset? _lastSync;
    private readonly Dictionary<string, DateTime> _retry = [];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var snapshot = state.Snapshot();
                if (snapshot.Ready)
                {
                    if (_lastSync == null || _lastSync != snapshot.IndexedAt)
                    {
                        if (await Sync(ct)) _lastSync = snapshot.IndexedAt;
                    }
                    if (store.Ready && await Scan(ct)) continue;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(ex, "Retrying shelf update");
            }
            await Task.Delay(TimeSpan.FromSeconds(4), ct);
        }
    }

    private async Task<bool> Sync(CancellationToken ct, bool reconcile = false)
    {
        using var db = store.Open();
        using var initial = db.Sql("PRAGMA user_version");
        var baseline = (long)initial.ExecuteScalar()! == 0;
        if (baseline && !state.LocalScanCompleted) return false;
        var index = await meili.GetIndexStateAsync(ct) ?? throw new IOException("Missing catalog.");
        var filtered = index.IncludeDeleted == false;
        var zips = index.LocalZips ?? [];
        if ((zips.Count == 0 || index.Total == 0) && !(filtered && index.Total == 0))
            throw new IOException("Incomplete catalog.");
        using var known = db.Sql("SELECT archive,stamp FROM sources");
        var sources = known.Rows(r => (r.GetString(0), r.GetString(1))).ToDictionary();
        store.Total = (int)index.Total;
        foreach (var (archive, version) in zips)
        {
            if (version is "removing" or "importing") continue;
            var stamp = version + "|" + index.Archives.GetValueOrDefault(archive) + (filtered ? "|filtered" : "");
            // Different libraries can reuse archive names, sizes and timestamps.
            if (meili.IndexUid.StartsWith("books_switch_", StringComparison.Ordinal))
                stamp += "|" + meili.IndexUid;
            // A partial INPX can edit existing rows before the last FB2 arrives.
            var unchanged = index.Archives.GetValueOrDefault(archive) != "pending"
                && sources.GetValueOrDefault(archive) == stamp;
            if (unchanged && !reconcile) continue;
            var query = new MeiliSearchRequest
            {
                Filter = [$"archive = '{archive.Replace("'", "\\'")}'"], HitsPerPage = 3000,
                AttributesToRetrieve = ["uid","archive","file","ext","title","authors","authorList","series","seriesIndex","genres","lang","added"]
            };
            if (unchanged)
            {
                // A withdrawal after a partial INPX can change membership while the
                // surviving INPX rows and physical ZIP retain both fingerprints.
                using var countInZip = db.Sql("SELECT count(*) FROM books WHERE archive=@p0", archive);
                query.HitsPerPage = 1;
                var first = await meili.SearchAsync(meili.IndexUid, query, ct);
                if (first.TotalHits == (long)countInZip.ExecuteScalar()!) continue;
                query.HitsPerPage = 3000;
            }
            var books = new List<BookDocument>();
            while (true)
            {
                var page = await meili.SearchAsync(meili.IndexUid, query, ct);
                books.AddRange(page.Hits.Where(b => b.Archive == archive));
                if (page.Page >= page.TotalPages) break;
                query.Page++;
            }
            // A replacement catalog may reuse an archive name for non-book files (e.g. covers).
            // Only guard against unexpected loss of books from the same unfiltered source.
            if (books.Count == 0 && !store.Switching && !filtered && sources.ContainsKey(archive))
            {
                using var hadBooks = db.Sql("SELECT 1 FROM books WHERE archive=@p0 LIMIT 1", archive);
                if (hadBooks.ExecuteScalar() != null) throw new IOException("Empty source.");
            }
            Replace(db, archive, stamp, books, baseline, ct);
        }
        foreach (var archive in sources.Keys.Except(zips.Keys))
            Replace(db, archive, null, [], baseline, ct);
        // On startup read the book rows and UID index once in order. A cold sorted
        // text search otherwise does thousands of random reads on a spinning disk.
        if (!store.Ready)
        {
            using var warm = db.Sql("SELECT count(uid) FROM books NOT INDEXED");
            warm.ExecuteScalar();
        }
        using var count = db.Sql(store.Ready ? "SELECT count(*) FROM books" : "SELECT count(uid) FROM books");
        var actual = (long)count.ExecuteScalar()!;
        if (actual != index.Total && !zips.Values.Any(v => v is "removing" or "importing"))
        {
            if (!reconcile) return await Sync(ct, reconcile: true);
            throw new IOException($"Shelf has {actual} of {index.Total} rows.");
        }
        store.Total = (int)actual;
        using var done = db.Sql("PRAGMA user_version=1");
        done.ExecuteNonQuery();
        using var progress = db.Sql("SELECT count(*),coalesce(sum(failed),0) FROM details");
        (store.Checked, store.Skipped) = progress.Rows(r => (r.GetInt32(0), r.GetInt32(1))).Single();
        store.RestoreMarks(db);
        store.Ready = true;
        log.LogInformation("Shelf ready: {Total} books, {Checked} descriptions checked", actual, store.Checked);
        return true;
    }

    private static void Replace(SqliteConnection db, string archive, string? stamp, List<BookDocument> books,
        bool baseline, CancellationToken ct)
    {
        using var tx = db.BeginTransaction();
        using var old = db.Sql("SELECT uid,arrived FROM books WHERE archive=@p0", archive);
        old.Transaction = tx;
        var seen = old.Rows(r => (r.GetString(0), r.GetInt64(1))).ToDictionary();
        if (stamp == null) ShelfStore.ParkMarks(db, tx, archive);
        using var clear = db.Sql("""
            DELETE FROM details WHERE uid IN (SELECT uid FROM books WHERE archive=@p0);
            DELETE FROM books WHERE archive=@p0;
            DELETE FROM sources WHERE archive=@p0;
            """, archive);
        clear.Transaction = tx;
        clear.ExecuteNonQuery();
        if (stamp != null)
        {
            using var source = db.Sql("INSERT INTO sources VALUES(@p0,@p1)", archive, stamp);
            source.Transaction = tx;
            source.ExecuteNonQuery();
            var now = baseline ? 0 : ShelfStore.Now;
            using var insert = db.Sql("INSERT INTO books VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12)",
                new object?[13]);
            insert.Transaction = tx;
            insert.Prepare();
            foreach (var b in books)
            {
                ct.ThrowIfCancellationRequested();
                var title = ShelfStore.Fold(b.Title.Trim());
                var authors = ShelfStore.Fold(b.Authors.Trim());
                var work = title == "" || authors == "" ? b.Uid : BookUid.For(title, authors, b.Lang);
                object?[] values = [b.Uid, archive, $"{b.File}.{b.Ext}", title, authors,
                    JsonSerializer.Serialize(b.AuthorList, Json), ShelfStore.Fold(b.Series), b.SeriesIndex,
                    JsonSerializer.Serialize(b.Genres, Json), b.Lang, b.Added ?? "", seen.GetValueOrDefault(b.Uid, now), work];
                for (int i = 0; i < values.Length; i++) insert.Parameters[i].Value = values[i] ?? DBNull.Value;
                insert.ExecuteNonQuery();
            }
        }
        tx.Commit();
    }

    private async Task<bool> Scan(CancellationToken ct)
    {
        if (store.Checked >= store.Total) return false;
        using var db = store.Open();
        using var next = db.Sql("""
            SELECT archive FROM books b WHERE NOT EXISTS (SELECT 1 FROM details d WHERE d.uid=b.uid)
            AND archive NOT IN (SELECT value FROM json_each(@p0)) ORDER BY archive LIMIT 1
            """, JsonSerializer.Serialize(_retry.Where(k => k.Value > DateTime.UtcNow).Select(k => k.Key)));
        if (next.ExecuteScalar() is not string archive) return false;
        using var entries = db.Sql("""
            SELECT uid,file FROM books b WHERE archive=@p0 AND NOT EXISTS (SELECT 1 FROM details d WHERE d.uid=b.uid)
            """, archive);
        var pending = entries.Rows(r => (Uid: r.GetString(0), File: r.GetString(1)));
        try
        {
            using var zip = ZipFile.OpenRead(details.PathFor(archive, ""));
            foreach (var batch in pending.Chunk(100))
            {
                var results = new List<(string,Description?)>();
                foreach (var (uid, file) in batch)
                {
                    ct.ThrowIfCancellationRequested();
                    Description? info = null;
                    try
                    {
                        if (zip.GetEntry(file) is { } entry) info = BookDetails.Header(entry);
                    }
                    catch (Exception e) when (e is XmlException or InvalidDataException or NotSupportedException) { }
                    results.Add((uid, info));
                    await Task.Delay(6, ct);
                }
                using var tx = db.BeginTransaction();
                int added = 0, skipped = 0;
                foreach (var (uid, d) in results)
                {
                    using var save = db.Sql("INSERT OR IGNORE INTO details VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6)",
                        uid, d?.Annotation, d?.Publisher, d?.Translator, d?.Year, d?.Isbn, d == null);
                    save.Transaction = tx;
                    if (save.ExecuteNonQuery() == 1)
                    {
                        added++;
                        if (d == null) skipped++;
                    }
                }
                tx.Commit();
                Interlocked.Add(ref store.Checked, added);
                Interlocked.Add(ref store.Skipped, skipped);
                if (state.Snapshot().IndexedAt != _lastSync) break;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _retry[archive] = DateTime.UtcNow.AddMinutes(5);
            log.LogWarning(e, "Will retry metadata for {Archive}", archive);
            await Task.Delay(5000, ct);
        }
        return true;
    }
}
