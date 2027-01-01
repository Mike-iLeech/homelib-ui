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
    public enum Format { Original, Zip, Epub }
    public const string Fb2ContentType = "application/fb2+xml";
    public const string Fb2ZipContentType = "application/fb2+zip";

    private readonly LibraryConfig _config = libraryConfig.Value;

    public async Task DownloadAsync(BookDocument book, Format format, HttpContext context, CancellationToken ct)
    {
        var entryName = $"{book.File}.{book.Ext}";
        logger.LogInformation("[Download] {Uid} {Archive}::{Entry}", book.Uid, book.Archive, entryName);

        if (!string.IsNullOrWhiteSpace(_config.ArchiveDirectory))
        {
            using var slot = await throttle.EnterAsync(ct);
            var path = BookDetails.ArchivePath(_config.ArchiveDirectory, book.Archive, entryName);

            await using var archive = await ZipFile.OpenReadAsync(path, ct);
            var entry = archive.GetEntry(entryName) ?? throw new FileNotFoundException("Book not found in archive.");
            await using var source = await entry.OpenAsync(ct);
            await SendAsync(source, entry.Length, book, format, context, ct);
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
        await SendAsync(data, data.Length, book, format, context, ct);
    }

    private static async Task SendAsync(Stream source, long length, BookDocument book, Format format,
        HttpContext context, CancellationToken ct)
    {
        var fileName = book.DownloadName().Replace('\\', '_');

        if (format == Format.Epub)
        {
            await using var epub = await Fb2Epub.CreateAsync(source, length, book, ct);
            await Results.Stream(epub, Fb2Epub.ContentType, Path.ChangeExtension(fileName, ".epub")).ExecuteAsync(context);
            return;
        }

        if (format == Format.Original)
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
