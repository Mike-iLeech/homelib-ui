using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MyHomeLib.Web.Services;
using MyHomeLib.Web.Services.Search;
using MyHomeLib.Web.Services.TorrServe;

namespace MyHomeLib.Web.Controllers;

public partial class ShelfController
{
    [HttpGet("info/{uid}"), HttpGet("cover/{uid}")]
    public async Task<IActionResult> Card(string uid, CancellationToken ct)
    {
        if (!Regex.IsMatch(uid, @"\A[a-f0-9]{16}\z")) return NotFound();
        var book = await search.GetBookAsync(uid, ct);
        if (book == null) return NotFound();
        try
        {
            if (Request.Path.StartsWithSegments("/api/shelf/info"))
                return Ok(await details.InfoAsync(book, ct));
            var image = await details.CoverAsync(book, ct);
            Response.Headers.XContentTypeOptions = "nosniff";
            return image switch
            {
                [255, 216, 255, ..] => File(image, "image/jpeg"),
                [137, 80, 78, 71, 13, 10, 26, 10, ..] => File(image, "image/png"),
                [71, 73, 70, 56, ..] => File(image, "image/gif"),
                [82, 73, 70, 70, _, _, _, _, 87, 69, 66, 80, ..] => File(image, "image/webp"),
                _ => NotFound()
            };
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException
            or XmlException or NotSupportedException or FormatException) { return NotFound(); }
    }

    public record Bundle(string[] Uids, string? Series, int Part = 1, string Format = "fb2");

    [HttpPost("bundle"), EnableRateLimiting(DownloadGuard.PolicyName), RequestSizeLimit(16000)]
    public async Task<IActionResult> BundleBooks(Bundle body, [FromServices] TorrServeThrottle throttle, CancellationToken ct)
    {
        const int limit = 300;
        if (Request.Headers["X-Shelf"] != (Owner ?? "guest")) return Conflict();
        if ((Request.Headers["X-Catalog"].FirstOrDefault() ?? "books") != store.Catalog) return Conflict();
        if (body.Format is not ("fb2" or "epub")) return BadRequest();
        bool epub = body.Format == "epub";
        var books = new List<BookDocument>();
        if (body.Series is { } series)
        {
            if (!ValidName(series) || body.Part is < 1 or > 4000) return BadRequest();
            for (int i = 1; i <= 3; i++)
            {
                var result = await search.SearchAsync(new BookQuery(Series: series, SeriesOrder: true,
                    PageSize: 100, Page: (body.Part - 1) * 3 + i), ct);
                Response.Headers["X-Parts"] = ((result.Total + limit - 1) / limit).ToString();
                books.AddRange(result.Books);
                if (!result.HasNextPage) break;
            }
        }
        else
        {
            if (body.Uids.Length > limit || body.Uids.Any(id => id == null || !Regex.IsMatch(id, @"\A[a-f0-9]{16}\z")))
                return BadRequest();
            foreach (var id in body.Uids.Distinct())
            {
                if (await search.GetBookAsync(id, ct) is not { } book) return NotFound();
                books.Add(book);
            }
        }
        if (books.Count == 0) return NotFound();
        try
        {
            using var slot = await throttle.EnterAsync(ct);
            await using var output = new FileStream(Path.GetTempFileName(), FileMode.Truncate, FileAccess.ReadWrite,
                FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            long remaining = 512L * 1024 * 1024;
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                int i = body.Series == null ? 0 : (body.Part - 1) * limit;
                foreach (var book in books)
                {
                    var name = $"{book.File}.{book.Ext}";
                    using var source = ZipFile.OpenRead(details.PathFor(book.Archive, name));
                    var entry = source.GetEntry(name) ?? throw new FileNotFoundException();
                    if ((remaining -= entry.Length) < 0) return StatusCode(413);
                    var safe = Regex.Replace(book.DownloadName(), @"[\\/:*?""<>|\p{Cc}]", "_");
                    if (epub) safe = Path.ChangeExtension(safe, ".epub");
                    while (System.Text.Encoding.UTF8.GetByteCount(safe) > 225)
                        safe = safe[..^12] + (epub ? ".epub" : ".fb2");
                    var prefix = $"{++i:D3} - ";
                    using var input = entry.Open();
                    await using var converted = epub ? await Fb2Epub.CreateAsync(input, entry.Length, book, ct) : null;
                    if (converted != null && (remaining -= Math.Max(0, converted.Length - entry.Length)) < 0)
                        return StatusCode(413);
                    using var dest = zip.CreateEntry(prefix + safe, epub ? CompressionLevel.NoCompression : CompressionLevel.Fastest).Open();
                    await (converted ?? input).CopyToAsync(dest, ct);
                }
            }
            output.Position = 0;
            await Results.Stream(output, "application/zip", body.Series == null ? "books.zip" : $"series-{body.Part}.zip")
                .ExecuteAsync(HttpContext);
            store.Record(Owner, books);
            return new EmptyResult();
        }
        catch (EpubException) when (!Response.HasStarted)
        {
            return UnprocessableEntity("Cannot convert one of the selected books to EPUB. Download FB2 instead.");
        }
        catch (Exception ex) when (!Response.HasStarted && ex is IOException or InvalidDataException
            or UnauthorizedAccessException or TorrServeBusyException or NotSupportedException)
        {
            return StatusCode(503);
        }
    }
}
