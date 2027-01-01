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

        if (body.Id == Owner || body.Action is not ("block" or "unblock" or "password")) return BadRequest();
        string? hash = null;
        if (body.Action == "password")
        {
            if (body.NewPassword is not { Length: >= 10 and <= 128 } || body.Id == null) return BadRequest();
            hash = new PasswordHasher<string>().HashPassword(body.Id, body.NewPassword);
        }

        using var tx = db.BeginTransaction();
        // Rotate the stamp even on unblock so old sessions cannot become valid again.
        using var access = db.Sql("""
            INSERT INTO account_access(owner,blocked,stamp)
            SELECT id,@p1,@p2 FROM users WHERE id=@p0 AND NOT EXISTS(SELECT 1 FROM administrator WHERE owner=id)
            ON CONFLICT(owner) DO UPDATE SET stamp=excluded.stamp,
                blocked=CASE WHEN @p3 THEN account_access.blocked ELSE excluded.blocked END
            """, body.Id, body.Action == "block", Guid.NewGuid().ToString("N"), hash != null);
        access.Transaction = tx;
        if (access.ExecuteNonQuery() != 1) return NotFound();
        if (hash != null)
        {
            using var update = db.Sql("UPDATE users SET password=@p1 WHERE id=@p0", body.Id, hash);
            update.Transaction = tx;
            update.ExecuteNonQuery();
        }
        tx.Commit();
        return NoContent();
    }
}
