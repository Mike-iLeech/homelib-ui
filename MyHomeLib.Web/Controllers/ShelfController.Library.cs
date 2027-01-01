using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MyHomeLib.Web.Services;

namespace MyHomeLib.Web.Controllers;

public partial class ShelfController
{
    public record LibraryChange(string Path, string Login, string Secret, string Password, string Revision);

    [HttpGet("library"), Authorize]
    public Task<IActionResult> LibraryStatus(CancellationToken ct) => ManageLibrary(null, ct);

    [HttpPost("library"), Authorize, EnableRateLimiting("login"), RequestSizeLimit(16384)]
    public Task<IActionResult> ChangeLibrary(LibraryChange body, CancellationToken ct) => ManageLibrary(body, ct);

    private async Task<IActionResult> ManageLibrary(LibraryChange? change, CancellationToken ct)
    {
        if (!Current) return Conflict();
        using (var db = store.Open())
        using (var admin = db.Sql("SELECT password FROM users JOIN administrator ON owner=id WHERE id=@p0", Owner))
        {
            if (admin.ExecuteScalar() is not string hash) return StatusCode(403);
            if (change != null)
            {
                if (change.Password.Length is < 10 or > 128 ||
                    new PasswordHasher<string>().VerifyHashedPassword(Owner!, hash, change.Password)
                        == PasswordVerificationResult.Failed) return Unauthorized();
                if (string.IsNullOrWhiteSpace(change.Path) || change.Path.Length > 2048 ||
                    change.Login.Length > 256 || change.Secret.Length > 512) return BadRequest();
            }
        }

        // Only the host helper handles mounts. Never forward the administrator password.
        var request = change == null ? "{}" : JsonSerializer.Serialize(new
        {
            path = change.Path, login = change.Login, secret = change.Secret, revision = change.Revision
        });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint("/control/library.sock"), timeout.Token);
            await using var stream = new NetworkStream(socket);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(request + "\n"), timeout.Token);
            using var reader = new StreamReader(stream);
            if (await reader.ReadLineAsync(timeout.Token) is string reply)
                return Content(reply, "application/json");
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            return StatusCode(503);
        }
        return StatusCode(503);
    }
}
