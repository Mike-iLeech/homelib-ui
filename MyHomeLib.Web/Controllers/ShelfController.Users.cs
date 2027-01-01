using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.Sqlite;
using MyHomeLib.Web.Services;

namespace MyHomeLib.Web.Controllers;

public partial class ShelfController
{
    private IActionResult? CheckAdmin(string? password = null)
    {
        if (!Current) return Conflict();
        using var db = store.Open();
        using var admin = db.Sql("SELECT password FROM users JOIN administrator ON owner=id WHERE id=@p0", Owner);
        if (admin.ExecuteScalar() is not string hash) return StatusCode(403);
        if (!HttpMethods.IsGet(Request.Method) && (password is not { Length: >= 10 and <= 128 } ||
            new PasswordHasher<string>().VerifyHashedPassword(Owner!, hash, password)
                == PasswordVerificationResult.Failed)) return Unauthorized();
        return null;
    }

    private IActionResult? CreateReader(SqliteConnection db, string name, string password, bool byAdmin, out string id)
    {
        id = Guid.NewGuid().ToString("N");
        if (!ShelfStore.ValidCredentials(name, password)) return BadRequest();
        var hash = new PasswordHasher<string>().HashPassword(id, password);
        using var tx = db.BeginTransaction();
        using var registration = db.Sql("SELECT enabled FROM registration");
        registration.Transaction = tx;
        if (!byAdmin && registration.ExecuteScalar() is not 1L) return StatusCode(403);
        using var insert = db.Sql("INSERT OR IGNORE INTO users VALUES(@p0,@p1,@p2,@p3)",
            id, name.ToUpperInvariant(), name, hash);
        insert.Transaction = tx;
        if (insert.ExecuteNonQuery() != 1) return Conflict();
        tx.Commit();
        return null;
    }

    [HttpGet("users"), Authorize]
    public IActionResult Users()
    {
        if (CheckAdmin() is { } error) return error;
        using var db = store.Open();
        using var users = db.Sql("""
            SELECT id,name,coalesce(blocked,0) FROM users LEFT JOIN account_access ON owner=id
            ORDER BY id=@p0 DESC,login
            """, Owner);
        return Ok(users.Rows(r => new { id = r.GetString(0), name = r.GetString(1), blocked = r.GetBoolean(2) }));
    }

    public record PasswordChange(string Password, string NewPassword);

    [HttpPost("password"), Authorize, EnableRateLimiting("login"), RequestSizeLimit(4096)]
    public async Task<IActionResult> ChangePassword(PasswordChange body)
    {
        if (!Current) return Conflict();
        if (body.Password is not { Length: >= 10 and <= 128 } || body.NewPassword is not { Length: >= 10 and <= 128 } ||
            body.Password == body.NewPassword) return BadRequest();

        var id = Owner!;
        using var db = store.Open();
        using var current = db.Sql("SELECT password FROM users WHERE id=@p0", id);
        var hasher = new PasswordHasher<string>();
        if (current.ExecuteScalar() is not string hash ||
            hasher.VerifyHashedPassword(id, hash, body.Password) == PasswordVerificationResult.Failed)
            return Unauthorized();

        var stamp = Guid.NewGuid().ToString("N");
        if (!SavePassword(db, id, hasher.HashPassword(id, body.NewPassword), stamp,
            User.FindFirstValue("stamp") ?? "")) return Conflict();
        return await StartSession(id, stamp);
    }

    private static bool SavePassword(SqliteConnection db, string id, string hash, string stamp, string? expectedStamp = null)
    {
        using var tx = db.BeginTransaction();
        // Recheck the session under the write lock in case access changed during password verification.
        using var update = db.Sql("""
            UPDATE users SET password=@p1 WHERE id=@p0 AND CASE
                WHEN @p2 IS NULL THEN NOT EXISTS(SELECT 1 FROM administrator WHERE owner=@p0)
                ELSE @p2=coalesce((SELECT stamp FROM account_access WHERE owner=@p0),'')
                    AND NOT EXISTS(SELECT 1 FROM account_access WHERE owner=@p0 AND blocked=1)
                END
            """, id, hash, expectedStamp);
        update.Transaction = tx;
        if (update.ExecuteNonQuery() != 1) return false;
        using var access = db.Sql("""
            INSERT INTO account_access(owner,blocked,stamp) VALUES(@p0,0,@p1)
            ON CONFLICT(owner) DO UPDATE SET stamp=excluded.stamp
            """, id, stamp);
        access.Transaction = tx;
        access.ExecuteNonQuery();
        tx.Commit();
        return true;
    }

    public record UserChange(string Action, string Password, string? Id, string? Name, string? NewPassword);

    [HttpPost("users"), Authorize, EnableRateLimiting("login"), RequestSizeLimit(4096)]
    public IActionResult ChangeUser(UserChange body)
    {
        if (CheckAdmin(body.Password) is { } error) return error;
        using var db = store.Open();
        if (body.Action == "create")
            return CreateReader(db, body.Name?.Trim() ?? "", body.NewPassword ?? "", true, out _) ?? NoContent();
        if (body.Action is "open" or "close")
        {
            using var registration = db.Sql("UPDATE registration SET enabled=@p0", body.Action == "open");
            registration.ExecuteNonQuery();
            return NoContent();
        }

        if (body.Id == null || body.Id == Owner) return BadRequest();
        var stamp = Guid.NewGuid().ToString("N");
        if (body.Action == "password")
        {
            if (body.NewPassword is not { Length: >= 10 and <= 128 }) return BadRequest();
            var hash = new PasswordHasher<string>().HashPassword(body.Id, body.NewPassword);
            return SavePassword(db, body.Id, hash, stamp) ? NoContent() : NotFound();
        }

        if (body.Action is not ("block" or "unblock")) return BadRequest();
        // Rotate the stamp even on unblock so old sessions cannot become valid again.
        using var access = db.Sql("""
            INSERT INTO account_access(owner,blocked,stamp)
            SELECT id,@p1,@p2 FROM users WHERE id=@p0 AND NOT EXISTS(SELECT 1 FROM administrator WHERE owner=id)
            ON CONFLICT(owner) DO UPDATE SET stamp=excluded.stamp, blocked=excluded.blocked
            """, body.Id, body.Action == "block", stamp);
        return access.ExecuteNonQuery() == 1 ? NoContent() : NotFound();
    }
}
