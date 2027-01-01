using System.IO.Compression;
using Microsoft.Extensions.Options;
using MyHomeLib.Web.Models;
using MyHomeLib.Web.Services.Models;
using MyHomeLib.Web.Services.Search;
using MyHomeLib.Web.Services.TorrServe;

namespace MyHomeLib.Web.Services;

/// <summary>Serve only entries identified by a server-side book document.</summary>
public class BookDownloadService(
    DownloadManager downloads,
    TorrServeThrottle throttle,
    IOptions<LibraryConfig> libraryConfig,
    ILogger<BookDownloadService> logger)
{
    public const string Fb2ContentType = "application/fb2+xml";
    public const string Fb2ZipContentType = "application/fb2+zip";

    private readonly LibraryConfig _config = libraryConfig.Value;

    public async Task DownloadAsync(BookDocument book, bool zipped, HttpContext context, CancellationToken ct)
    {
        var entryName = $"{book.File}.{book.Ext}";
        logger.LogInformation("[Download] {Uid} {Archive}::{Entry}", book.Uid, book.Archive, entryName);

        if (!string.IsNullOrWhiteSpace(_config.ArchiveDirectory))
        {
            if (!book.Archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                || book.Archive.IndexOfAny(['/', '\\', ':', '\0']) >= 0
                || entryName.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
                throw new FileNotFoundException("Invalid library entry.");

            using var slot = await throttle.EnterAsync(ct);
            var path = Path.Combine(_config.ArchiveDirectory, book.Archive);
            if (new FileInfo(path).LinkTarget is not null)
                throw new FileNotFoundException("Invalid library archive.");

            await using var archive = await ZipFile.OpenReadAsync(path, ct);
            var entry = archive.GetEntry(entryName) ?? throw new FileNotFoundException("Book not found in archive.");
            await using var source = await entry.OpenAsync(ct);
            await SendAsync(source, entry.Length, book, zipped, context, ct);
            return;
        }

        if (string.IsNullOrWhiteSpace(_config.MagnetUri))
        {
            throw new InvalidOperationException(
                "This instance has no Library:MagnetUri configured, so books cannot be fetched. " +
                "Search works from the local index only.");
        }

        var magnetUri = _config.MagnetUri;
        var hash = MagnetUriHelper.ParseInfoHash(magnetUri);

        var response = await downloads.DownloadFile(
            new DownloadRequest(hash, book.Archive, entryName) { MagnetUri = magnetUri }, ct);

        using var data = new MemoryStream(response.Data, writable: false);
        await SendAsync(data, data.Length, book, zipped, context, ct);
    }

    private static async Task SendAsync(Stream source, long length, BookDocument book, bool zipped,
        HttpContext context, CancellationToken ct)
    {
        var fileName = book.DownloadName().Replace('\\', '_');

        if (!zipped)
        {
            var contentType = book.Ext.Equals("fb2", StringComparison.OrdinalIgnoreCase)
                ? Fb2ContentType
                : "application/octet-stream";

            context.Response.ContentLength = length;
            await Results.Stream(output => source.CopyToAsync(output, ct), contentType, fileName)
                .ExecuteAsync(context);
            return;
        }

        // ZipArchive finalizes entries synchronously, which Kestrel forbids on the response stream.
        await using var output = new FileStream(Path.GetTempFileName(), FileMode.Truncate, FileAccess.ReadWrite,
            FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = zip.CreateEntry(fileName, CompressionLevel.Fastest).Open();
            await source.CopyToAsync(entry, ct);
        }
        output.Position = 0;
        await Results.Stream(output, Fb2ZipContentType, $"{fileName}.zip").ExecuteAsync(context);
    }
}
