using System.IO.Compression;
using MyHomeLib.Library;

namespace MyHomeLib.Web.Services.Search;

public partial class LibraryIndexerService
{
    private static string Stamp(FileInfo file) => $"zip:{file.Length}:{file.LastWriteTimeUtc.Ticks}";

    // SMB change notifications can be missed. Require two identical observations before reading.
    private async Task MonitorLocalAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(_config.LocalScanSeconds);
        logger.LogInformation("[Index] watching local library every {Interval}", interval);
        Dictionary<string, string> previous = [];
        string? appliedInpx = null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var files = new DirectoryInfo(_config.ArchiveDirectory!).EnumerateFiles()
                    .Where(f => f.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
                        && f.Name.IndexOfAny(['\\', ':']) < 0 && !f.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    .ToDictionary(f => f.Name, Stamp);
                var inpx = new FileInfo(_config.InpxPath!);
                if (inpx.Exists) files[""] = Stamp(inpx);
                var stable = files.Where(p => previous.GetValueOrDefault(p.Key) == p.Value)
                    .ToDictionary();
                previous = files;
                if (stable.Count > 0) appliedInpx = await ScanStableAsync(stable, appliedInpx, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "[Index] local scan failed, will retry");
            }

            await Task.Delay(interval, ct);
        }
    }

    private async Task<string?> ScanStableAsync(Dictionary<string, string> stable, string? appliedInpx,
        CancellationToken ct)
    {
        var stored = await meili.GetIndexStateAsync(ct)
            ?? throw new InvalidOperationException("Missing local index state.");
        if (stable.Remove("", out var stamp) && stamp != appliedInpx)
        {
            try
            {
                await RefreshInpxAsync(stored, stable, stamp, ct);
                appliedInpx = stamp;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "[Index] cannot refresh local INPX yet");
            }
        }

        // Without INPX rows we cannot tell whether a book has been withdrawn.
        if (!_config.IncludeDeleted) return appliedInpx;
        foreach (var (name, version) in stable)
        {
            ct.ThrowIfCancellationRequested();
            if (stored.Archives.TryGetValue(name, out var known)
                && (!known.StartsWith("zip:", StringComparison.Ordinal) || known == version)) continue;
            try
            {
                await IndexZipAsync(name, version, null, ct);
                stored.Archives[name] = version;
                await PublishLocalAsync(stored, ct);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or NotSupportedException)
            {
                logger.LogWarning(ex, "[Index] cannot read {Archive} yet", name);
            }
        }
        return appliedInpx;
    }

    private async Task RefreshInpxAsync(IndexStateDocument stored, Dictionary<string, string> stable,
        string stamp, CancellationToken ct)
    {
        var bytes = await File.ReadAllBytesAsync(_config.InpxPath!, ct);
        if (Stamp(new FileInfo(_config.InpxPath!)) != stamp) throw new IOException("INPX changed during read.");
        using var stream = new MemoryStream(bytes, writable: false);
        // Check the cheap central directory before parsing hundreds of thousands of rows.
        using (var index = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        {
            foreach (var entry in index.Entries.Where(e => e.Name.EndsWith(".inp", StringComparison.OrdinalIgnoreCase)))
            {
                var name = InpxReader.ToArchiveFile(entry.Name);
                if (!stored.Archives.ContainsKey(name) && !stable.ContainsKey(name))
                    throw new IOException($"Waiting for {name}.");
            }
        }
        stream.Position = 0;
        var signature = InpxSignature.Compute(stream, _config.IncludeDeleted);
        if (_config.IncludeDeleted && signature.BookCount == 0) throw new InvalidDataException("Empty local INPX.");
        if (_config.IncludeDeleted && signature.Value == stored.Signature) return;

        var changed = signature.Archives.Where(p => stored.Archives.GetValueOrDefault(p.Key) != p.Value)
            .Select(p => p.Key).ToHashSet();
        // A new archive can contain more FB2s than its INP lists. Read only missing titles
        // from the ZIP and always give rows from the catalog priority.
        stream.Position = 0;
        using var indexZip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var entry in indexZip.Entries.Where(e => e.Name.EndsWith(".inp", StringComparison.OrdinalIgnoreCase)))
        {
            var name = InpxReader.ToArchiveFile(entry.Name);
            if (!changed.Contains(name)) continue;
            var file = new FileInfo(Path.Combine(_config.ArchiveDirectory!, name));
            if (!stable.TryGetValue(name, out var version) || file.LinkTarget is not null || Stamp(file) != version)
                throw new IOException($"Waiting for {name}.");
            using var buffer = new MemoryStream();
            using (var source = entry.Open()) await source.CopyToAsync(buffer, ct);
            var rows = InpReader.ReadBooks(buffer.ToArray(), name)
                .Where(book => _config.IncludeDeleted || !book.Deleted).ToList();
            await IndexZipAsync(name, version, rows.Select(book => $"{book.File}.{book.Ext}").ToHashSet(), ct);
            foreach (var batch in rows.Select(BookDocument.From).Chunk(_config.IndexBatchSize))
                await FlushAsync(batch, ct);
        }

        // Explicit withdrawals can be the last row in an archive. Such an archive is
        // absent from the filtered signature, just like rows missing from a partial INPX.
        if (!_config.IncludeDeleted)
        {
            stream.Position = 0;
            var all = InpxReader.ReadLibrary(stream, new InpxLibrary(), includeDeleted: true);
            foreach (var batch in all.Where(b => b.Deleted).Chunk(_config.IndexBatchSize))
            {
                await meili.DeleteBooksAsync(batch.Select(b => BookUid.For(b)).ToArray(), ct);
                foreach (var book in batch)
                    if (!signature.Archives.ContainsKey(book.ArchiveFile!)) stored.Archives.Remove(book.ArchiveFile!);
            }
            if (signature.Value == stored.Signature && changed.Count == 0
                && stored.Total == await meili.CountDocumentsAsync(meili.IndexUid, ct)) return;
        }
        stream.Position = 0;
        var metadata = InpxReader.ReadMetadata(stream);
        stored.Signature = signature.Value;
        stored.CollectionVersion = metadata.Version;
        stored.CollectionTitle = FirstLine(metadata.Description) ?? _config.Title;
        foreach (var name in changed) stored.Archives[name] = signature.Archives[name];
        await PublishLocalAsync(stored, ct);
    }

    private async Task IndexZipAsync(string name, string stamp, HashSet<string>? listed, CancellationToken ct)
    {
        var file = new FileInfo(Path.Combine(_config.ArchiveDirectory!, name));
        if (file.LinkTarget is not null || Stamp(file) != stamp) throw new IOException("Linked or changing archive.");
        using var zip = ZipFile.OpenRead(file.FullName);
        if (zip.Entries.Count == 0) throw new InvalidDataException($"Empty archive: {name}");
        if (listed != null && listed.Any(key => zip.GetEntry(key) == null))
            throw new InvalidDataException($"Missing entries in {name}.");
        if (!_config.IncludeDeleted) return;
        var batch = new List<BookDocument>();
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (listed?.Contains(entry.Name) == true || !entry.Name.EndsWith(".fb2", StringComparison.OrdinalIgnoreCase)
                || entry.FullName != entry.Name || entry.Name.IndexOfAny(['\\', ':']) >= 0) continue;
            try
            {
                batch.Add(BookDocument.From(LocalFb2.Read(entry, name)));
            }
            catch (System.Xml.XmlException ex)
            {
                logger.LogWarning("[Index] {Archive}/{File}: {Error}", name, entry.Name, ex.Message);
            }
            if (batch.Count < _config.IndexBatchSize) continue;
            file.Refresh();
            if (Stamp(file) != stamp) throw new IOException("Archive changed during read.");
            await FlushAsync(batch, ct);
            batch.Clear();
        }
        file.Refresh();
        if (Stamp(file) != stamp) throw new IOException("Archive changed during read.");
        if (batch.Count > 0) await FlushAsync(batch, ct);
    }

    private async Task PublishLocalAsync(IndexStateDocument stored, CancellationToken ct)
    {
        stored.Total = await meili.CountDocumentsAsync(meili.IndexUid, ct);
        var now = DateTimeOffset.UtcNow;
        stored.IndexedAt = now.ToString("O");
        await meili.SaveIndexStateAsync(stored, ct);
        state.Ready(stored.Total, stored.CollectionTitle, stored.CollectionVersion, now);
        logger.LogInformation("[Index] local update complete, {Count} books", stored.Total);
    }
}
