using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MyHomeLib.Web.Services;
using MyHomeLib.Web.Services.Search;

namespace MyHomeLib.Web.Controllers;

[ApiController, Route("api/shelf"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public partial class ShelfController(ShelfStore store, LibrarySearchService search, BookDetails details) : ControllerBase
{
    private string? Owner => User.FindFirstValue(ClaimTypes.NameIdentifier);
    // This route deliberately has no cross-origin policy. Require a non-simple request
    // and reject stale tabs after another account has signed in on this device.
    private bool Current => Owner != null && Request.Headers["X-Shelf"] == Owner;
    private static bool ValidName(string? name) => !string.IsNullOrWhiteSpace(name)
        && name.Length <= 200 && !name.Any(char.IsControl);

    [HttpGet("profile")]
    public IActionResult Profile()
    {
        var index = new { store.Catalog, store.Switching, store.Ready, store.Total, store.Checked, store.Skipped };
        using var db = store.Open();
        using var registration = db.Sql("SELECT enabled FROM registration");
        var registrationOpen = registration.ExecuteScalar() is 1L;
        if (Owner == null) return Ok(new { index, registrationOpen });
        using var user = db.Sql("SELECT name FROM users WHERE id=@p0", Owner);
        if (user.ExecuteScalar() is not string name) return Ok(new { index });
        using var admin = db.Sql("SELECT (SELECT count(*) FROM users) FROM administrator WHERE owner=@p0", Owner);
        using var marks = db.Sql("""
            SELECT uid,favorite,status,stars,shelves,downloaded FROM marks WHERE owner=@p0 AND length(uid)=16 ORDER BY downloaded DESC
            """, Owner);
        using var authors = db.Sql("SELECT author FROM favorite_authors WHERE owner=@p0 ORDER BY rowid DESC", Owner);
        var favoriteAuthors = authors.Rows(r => r.GetString(0));
        // Keep marks for withdrawn archives, but count only books that can be opened.
        using var counts = db.Sql("""
            SELECT count(*) FILTER (WHERE status='reading'), count(*) FILTER (WHERE status='want'),
                   count(*) FILTER (WHERE status='read'), count(*) FILTER (WHERE status='dropped'),
                   count(*) FILTER (WHERE favorite=1)
            FROM marks m JOIN books b ON b.uid=m.uid WHERE m.owner=@p0
            """, Owner);
        using var collections = db.Sql("""
            SELECT s.value, count(b.uid) FROM marks m CROSS JOIN json_each(m.shelves) s
            LEFT JOIN books b ON b.uid=m.uid WHERE m.owner=@p0 GROUP BY s.value
            """, Owner);
        using var follows = db.Sql("SELECT author FROM follows WHERE owner=@p0 ORDER BY author", Owner);
        using var presets = db.Sql("SELECT name,query FROM presets WHERE owner=@p0 ORDER BY name", Owner);
        return Ok(new
        {
            index, registrationOpen, name, id = Owner, registeredUsers = admin.ExecuteScalar(),
            favoriteAuthors,
            favoriteAuthor = favoriteAuthors.FirstOrDefault(), // Older tabs display the most recent choice.
            counts = store.Ready ? counts.Rows(r => new
            {
                reading = r.GetInt64(0), want = r.GetInt64(1), read = r.GetInt64(2),
                dropped = r.GetInt64(3), favorites = r.GetInt64(4)
            }).Single() : null,
            collectionCounts = store.Ready ? collections.Rows(r => (r.GetString(0), r.GetInt64(1))).ToDictionary() : null,
            marks = marks.Rows(r => new
            {
                uid = r.GetString(0), favorite = r.GetBoolean(1), status = r.GetString(2),
                stars = r.GetInt32(3), shelves = JsonSerializer.Deserialize<string[]>(r.GetString(4)),
                downloaded = r.GetInt64(5)
            }),
            follows = follows.Rows(r => r.GetString(0)),
            presets = presets.Rows(r => new { name = r.GetString(0), query = r.GetString(1) })
        });
    }

    public record Login(string Name, string Password, bool Register);

    [HttpPost("login"), EnableRateLimiting("login"), RequestSizeLimit(4096)]
    public async Task<IActionResult> SignInUser(Login body)
    {
        if (Request.Headers["X-Shelf"] != "login") return BadRequest();
        var name = body.Name.Trim();
        if (!ShelfStore.ValidCredentials(name, body.Password))
            return BadRequest();
        using var db = store.Open();
        var hasher = new PasswordHasher<string>();
        string id;
        string stamp = "";
        if (body.Register)
        {
            if (CreateReader(db, name, body.Password, false, out id) is { } error) return error;
        }
        else
        {
            using var select = db.Sql("""
                SELECT id,password,coalesce(stamp,'') FROM users LEFT JOIN account_access ON owner=id
                WHERE login=@p0 AND coalesce(blocked,0)=0
                """, name.ToUpperInvariant());
            var row = select.Rows(r => (Id: r.GetString(0), Hash: r.GetString(1), Stamp: r.GetString(2))).SingleOrDefault();
            if (row.Id == null || hasher.VerifyHashedPassword(row.Id, row.Hash, body.Password)
                == PasswordVerificationResult.Failed) return Unauthorized();
            id = row.Id;
            stamp = row.Stamp;
        }
        return await StartSession(id, stamp);
    }

    private async Task<IActionResult> StartSession(string id, string stamp)
    {
        const string scheme = CookieAuthenticationDefaults.AuthenticationScheme;
        await HttpContext.SignInAsync(scheme, new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, id), new Claim("stamp", stamp)], scheme)), new AuthenticationProperties { IsPersistent = true });
        return NoContent();
    }

    [HttpPost("logout"), Authorize]
    public async Task<IActionResult> Logout()
    {
        if (!Current) return Conflict();
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return NoContent();
    }

    public record Mark(string Uid, bool Favorite, string Status, int Stars, string[] Shelves,
        string[]? PreviousShelves = null, string? Catalog = null);

    [HttpPost("mark"), Authorize, RequestSizeLimit(65536)]
    public async Task<IActionResult> SaveMark(Mark mark, CancellationToken ct)
    {
        if (!Current) return Conflict();
        if ((mark.Catalog ?? "books") != store.Catalog) return Conflict();
        if (store.Switching) return StatusCode(503);
        if (!Regex.IsMatch(mark.Uid, "^[a-f0-9]{16}$") || mark.Stars is < 0 or > 5
            || mark.Status is not ("" or "want" or "reading" or "read" or "dropped")
            || mark.Shelves.Length > 30 || mark.Shelves.Any(s => !ValidName(s))) return BadRequest();
        if (await search.GetBookAsync(mark.Uid, ct) is not { } book) return NotFound();
        using var db = store.Open();
        using var tx = db.BeginTransaction();
        store.ActivateMark(db, tx, Owner!, book);
        // An open book card must not restore a collection renamed or deleted in another tab.
        if (mark.PreviousShelves is { } previous)
        {
            using var read = db.Sql("SELECT shelves FROM marks WHERE owner=@p0 AND uid=@p1", Owner, mark.Uid);
            read.Transaction = tx;
            var current = JsonSerializer.Deserialize<string[]>(read.ExecuteScalar() as string ?? "[]")!;
            if (previous.SequenceEqual(mark.Shelves)) mark = mark with { Shelves = current };
            else if (!previous.SequenceEqual(current)) return StatusCode(StatusCodes.Status412PreconditionFailed);
        }
        using var update = db.Sql("""
            INSERT INTO marks(owner,uid,favorite,status,stars,shelves) VALUES(@p0,@p1,@p2,@p3,@p4,@p5)
            ON CONFLICT(owner,uid) DO UPDATE SET favorite=excluded.favorite,status=excluded.status,
                stars=excluded.stars,shelves=excluded.shelves
            """, Owner, mark.Uid, mark.Favorite, mark.Status, mark.Stars,
            JsonSerializer.Serialize(mark.Shelves.Select(s => s.Trim()).Distinct()));
        update.Transaction = tx;
        update.ExecuteNonQuery();
        tx.Commit();
        return NoContent();
    }

    public record CollectionChange(string Name, string? NewName, bool Remove);

    [HttpPost("collection"), Authorize, RequestSizeLimit(4096)]
    public IActionResult ChangeCollection(CollectionChange body)
    {
        if (!Current) return Conflict();
        var next = body.NewName?.Trim();
        if (!ValidName(body.Name) || (body.Remove ? body.NewName != null : !ValidName(body.NewName) || next == body.Name))
            return BadRequest();

        using var db = store.Open();
        using var tx = db.BeginTransaction();
        if (!body.Remove)
        {
            using var exists = db.Sql("""
                SELECT 1 FROM marks m, json_each(m.shelves) s
                WHERE m.owner=@p0 AND s.value=@p1 LIMIT 1
                """, Owner, next);
            exists.Transaction = tx;
            if (exists.ExecuteScalar() != null) return Conflict();
        }

        // Include marks for temporarily missing archives so an old name cannot reappear.
        using var change = db.Sql("""
            UPDATE marks SET shelves=(
                SELECT json_group_array(CASE WHEN value=@p1 THEN @p2 ELSE value END)
                FROM json_each(marks.shelves) WHERE @p2 IS NOT NULL OR value<>@p1
            )
            WHERE owner=@p0 AND EXISTS (SELECT 1 FROM json_each(marks.shelves) WHERE value=@p1)
            """, Owner, body.Name, next);
        change.Transaction = tx;
        if (change.ExecuteNonQuery() == 0) return NotFound();

        using var presets = db.Sql("SELECT name,query FROM presets WHERE owner=@p0", Owner);
        presets.Transaction = tx;
        foreach (var (name, query) in presets.Rows(r => (r.GetString(0), r.GetString(1))))
        {
            var updated = UpdatePresetShelf(query, body.Name, next);
            if (updated == query) continue;
            using var update = db.Sql("UPDATE presets SET query=@p2 WHERE owner=@p0 AND name=@p1", Owner, name, updated);
            update.Transaction = tx;
            update.ExecuteNonQuery();
        }
        tx.Commit();
        return NoContent();
    }

    private static string UpdatePresetShelf(string query, string oldName, string? newName)
    {
        static string? ShelfValue(string part)
        {
            var pair = part.Split('=', 2);
            return WebUtility.UrlDecode(pair[0]) == "shelf" ? WebUtility.UrlDecode(pair.ElementAtOrDefault(1) ?? "") : null;
        }

        // Update even repeated shelf parameters, preserving unrelated parameters verbatim.
        var prefix = query.StartsWith('?') ? "?" : "";
        var parts = query[prefix.Length..].Split('&');
        var target = "list:" + oldName;
        var i = Array.FindIndex(parts, part => ShelfValue(part) == target);
        if (i < 0) return query;
        if (newName == null)
        {
            var remaining = string.Join('&', parts.Where(part => ShelfValue(part) != target));
            return remaining.Length == 0 ? "" : prefix + remaining;
        }
        var replacement = "shelf=" + WebUtility.UrlEncode("list:" + newName);
        for (; i < parts.Length; i++)
            if (ShelfValue(parts[i]) == target) parts[i] = replacement;
        return prefix + string.Join('&', parts);
    }

    public record Preference(string Name, string? Query, bool Remove);

    [HttpPost("favorite-author"), Authorize, RequestSizeLimit(4096)]
    public IActionResult SetFavoriteAuthor(Preference body)
    {
        if (!Current) return Conflict();
        if (!ValidName(body.Name)) return BadRequest();
        using var db = store.Open();
        using var cmd = db.Sql(body.Remove
            ? "DELETE FROM favorite_authors WHERE owner=@p0 AND author=@p1"
            : "INSERT INTO favorite_authors(owner,author) VALUES(@p0,@p1) ON CONFLICT(owner,author) DO NOTHING",
            Owner, body.Name);
        cmd.ExecuteNonQuery();
        return NoContent();
    }

    [HttpPost("follow"), HttpPost("preset"), Authorize, RequestSizeLimit(16000)]
    public IActionResult PreferenceChange(Preference body)
    {
        if (!Current) return Conflict();
        if (!ValidName(body.Name) || body.Query?.Length > 6000) return BadRequest();
        using var db = store.Open();
        var follow = Request.Path.Value!.TrimEnd('/').EndsWith("/follow", StringComparison.OrdinalIgnoreCase);
        using var cmd = follow
            ? db.Sql(body.Remove ? "DELETE FROM follows WHERE owner=@p0 AND author=@p1"
                : "INSERT OR IGNORE INTO follows VALUES(@p0,@p1,@p2)", Owner, body.Name, ShelfStore.Now)
            : db.Sql(body.Remove ? "DELETE FROM presets WHERE owner=@p0 AND name=@p1"
                : "INSERT OR REPLACE INTO presets VALUES(@p0,@p1,@p2)", Owner, body.Name.Trim(), body.Query ?? "");
        cmd.ExecuteNonQuery();
        return NoContent();
    }
}
