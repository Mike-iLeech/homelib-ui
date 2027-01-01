using Format = MyHomeLib.Web.Services.BookDownloadService.Format;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MyHomeLib.Web.Services;
using MyHomeLib.Web.Services.Search;
using MyHomeLib.Web.Services.TorrServe;

namespace MyHomeLib.Web.Controllers;

/// <summary>
/// Plain GET download links. OPDS acquisition links and the e-ink pages both need a URL
/// that a dumb client can follow — no POST, no JSON body, no custom headers.
/// </summary>
[ApiController]
[EnableCors("Api")]
[EnableRateLimiting(DownloadGuard.PolicyName)]
public class DownloadController(
    LibrarySearchService search,
    BookDownloadService downloads,
    IndexState state,
    ILogger<DownloadController> logger) : ControllerBase
{
    [HttpGet("/download/{uid}")]
    public Task<IActionResult> Raw(string uid, CancellationToken ct) => Serve(uid, Format.Original, ct);

    [HttpGet("/download/{uid}.epub")]
    public Task<IActionResult> Epub(string uid, CancellationToken ct) => Serve(uid, Format.Epub, ct);

    [HttpGet("/download/{uid}.zip")]
    public Task<IActionResult> Zipped(string uid, CancellationToken ct) => Serve(uid, Format.Zip, ct);

    private async Task<IActionResult> Serve(string uid, Format format, CancellationToken ct)
    {
        if (!state.IsReady)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, $"Library is not ready: {state.Message}");

        var store = HttpContext.RequestServices.GetService<ShelfStore>();
        // OPDS and plain download links carry neither header.
        if (store != null && (Request.Headers.ContainsKey("X-Catalog") || Request.Headers.ContainsKey("X-Shelf"))
            && (Request.Headers["X-Catalog"].FirstOrDefault() ?? "books") != store.Catalog)
            return Conflict();

        var book = await search.GetBookAsync(uid, ct);
        if (book is null) return NotFound($"Unknown book {uid}.");

        try
        {
            await downloads.DownloadAsync(book, format, HttpContext, ct);
            if (User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value is { } owner
                && Request.Headers["X-Shelf"] == owner)
                store?.Record(owner, [book]);
            return new EmptyResult();
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // client went away
        }
        catch (TorrServeBusyException ex)
        {
            logger.LogWarning("[Download] {Uid} refused: {Message}", uid, ex.Message);
            Response.Headers.RetryAfter = "30";
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ex.Message);
        }
        catch (EpubException ex) when (!Response.HasStarted)
        {
            logger.LogWarning("[Download] Cannot convert {Uid}: {Reason}", uid, ex.Message);
            return UnprocessableEntity("Cannot convert this book to EPUB. Download the original FB2.");
        }
        catch (FileNotFoundException ex) when (!Response.HasStarted)
        {
            logger.LogWarning(ex, "[Download] {Uid} missing in archive", uid);
            return NotFound("Book or archive not found.");
        }
        catch (Exception ex) when (!Response.HasStarted && ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "[Download] Unable to read archive for {Uid}", uid);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "Library archive is unavailable.");
        }
        catch (InvalidOperationException ex) when (!Response.HasStarted)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ex.Message);
        }
        catch (Exception ex) when (!Response.HasStarted && ex is HttpRequestException or TimeoutException or TaskCanceledException)
        {
            logger.LogWarning(ex, "[Download] TorrServe unavailable for {Uid}", uid);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "TorrServe is unavailable. Try again later.");
        }
    }
}
