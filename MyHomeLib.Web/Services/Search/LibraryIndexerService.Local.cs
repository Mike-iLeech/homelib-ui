using System.IO.Compression;
using MyHomeLib.Library;

namespace MyHomeLib.Web.Services.Search;

public partial class LibraryIndexerService
{
    private static string Stamp(FileInfo file) => $"zip:{file.Length}:{file.LastWriteTimeUtc.Ticks}";
    private readonly Dictionary<string, string?> _waitingForZip = [];

    private Dictionary<string, string> LocalFiles()
    {
        var files = new DirectoryInfo(_config.ArchiveDirectory!).EnumerateFiles()
            .Where(f => f.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
                && f.Name.IndexOfAny(['\\', ':']) < 0 && !f.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .ToDictionary(f => f.Name, Stamp);
        var inpx = new FileInfo(_config.InpxPath!);
        if (inpx.Exists) files[""] = Stamp(inpx);
        return files;
    }

    private static Dictionary<string, string> StableFiles(Dictionary<string, string> previous,
        Dictionary<string, string> files) =>
        files.Where(p => previous.GetValueOrDefault(p.Key) == p.Value).ToDictionary();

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
                var files = LocalFiles();
                if (previous.Count == 0 && (_config.IncludeDeleted || _config.RemoveMissingArchives))
                {
                    // Legacy indexes knew only INPX rows. Record which named ZIPs actually
                    // exist at migration, without reading the whole collection over SMB.
                    var stored = await meili.GetIndexStateAsync(ct);
                    if (stored is { LocalZips: null })
                    {
                        stored.LocalZips = files.Where(p => stored.Archives.ContainsKey(p.Key)).ToDictionary();
                        await meili.SaveIndexStateAsync(stored, ct);
                    }
                }
                var stable = StableFiles(previous, files);
                previous = files;
                if (stable.Count > 0) appliedInpx = await ScanStableAsync(files, stable, appliedInpx, ct);
                else ResetMissing();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // A failed Meilisearch write may have consumed the last pending ZIP.
                ResetMissing();
                appliedInpx = null;
                logger.LogWarning(ex, "[Index] local scan failed, will retry");
            }

            await Task.Delay(interval, ct);
        }
    }

    private async Task<string?> ScanStableAsync(Dictionary<string, string> files,
        Dictionary<string, string> stable, string? appliedInpx, CancellationToken ct)
    {
        var stored = await meili.GetIndexStateAsync(ct)
            ?? throw new InvalidOperationException("Missing local index state.");
        if (stable.Remove("", out var stamp) && (stamp != appliedInpx
            || _waitingForZip.Any(p => stable.TryGetValue(p.Key, out var current) && current != p.Value)))
        {
            try
            {
                var bytes = await File.ReadAllBytesAsync(_config.InpxPath!, ct);
                if (Stamp(new FileInfo(_config.InpxPath!)) != stamp) throw new IOException("INPX changed during read.");
                using var stream = new MemoryStream(bytes, writable: false);
                var signature = InpxSignature.Compute(stream, _config.IncludeDeleted);
                await ApplyInpxAsync(stored, stable, stream, signature, ct);
                appliedInpx = stamp;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                appliedInpx = null;
                logger.LogWarning(ex, "[Index] cannot refresh local INPX yet");
            }
        }

        if (_config.RemoveMissingArchives)
        {
            if (appliedInpx == null || appliedInpx != stamp) ResetMissing();
            else if (await RemoveMissingAsync(stored, files, stable, ct)) return null;
        }

        // Without INPX rows we cannot tell whether a book has been withdrawn.
        if (!_config.IncludeDeleted)
        {
            if (_config.RemoveMissingArchives)
            {
                var changed = false;
                foreach (var (name, version) in stable)
                    if (stored.Archives.ContainsKey(name))
                        changed |= (stored.LocalZips ??= []).TryAdd(name, version);
                if (changed) await meili.SaveIndexStateAsync(stored, ct);
            }
            return appliedInpx;
        }
        stored.LocalZips ??= [];
        foreach (var (name, version) in stable)
        {
            ct.ThrowIfCancellationRequested();
            if (stored.LocalZips.GetValueOrDefault(name) == version) continue;
            try
            {
                await IndexZipAsync(name, version, null, stored, ct);
                stored.LocalZips[name] = version;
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

    private async Task ApplyInpxAsync(IndexStateDocument stored, Dictionary<string, string> stable,
        MemoryStream stream, InpxSignatureResult signature, CancellationToken ct)
    {
        if (_config.IncludeDeleted && signature.BookCount == 0) throw new InvalidDataException("Empty local INPX.");
        _waitingForZip.Clear();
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
            if (!stable.TryGetValue(name, out var version))
            {
                _waitingForZip[name] = null;
                continue;
            }
            try
            {
                using var buffer = new MemoryStream();
                using (var source = entry.Open()) await source.CopyToAsync(buffer, ct);
                var rows = InpReader.ReadBooks(buffer.ToArray(), name)
                    .Where(book => _config.IncludeDeleted || !book.Deleted).ToList();
                var complete = await IndexZipAsync(name, version, rows, stored, ct);
                foreach (var batch in rows.Select(BookDocument.From).Chunk(_config.IndexBatchSize))
                    await FlushAsync(batch, ct);
                stored.Archives[name] = complete ? signature.Archives[name] : "pending";
                (stored.LocalZips ??= [])[name] = version;
                if (!complete) _waitingForZip[name] = version;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or NotSupportedException)
            {
                _waitingForZip[name] = ex is InvalidDataException or NotSupportedException ? version : null;
                logger.LogWarning(ex, "[Index] deferring {Archive}", name);
            }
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
                    if (!signature.Archives.ContainsKey(book.ArchiveFile!) || _waitingForZip.ContainsKey(book.ArchiveFile!))
                        stored.Archives.Remove(book.ArchiveFile!);
            }
            if (signature.Value == stored.Signature && changed.Count == 0
                && stored.Total == await meili.CountDocumentsAsync(meili.IndexUid, ct)) return;
        }
        stream.Position = 0;
        var metadata = InpxReader.ReadMetadata(stream);
        stored.Signature = _waitingForZip.Count == 0 ? signature.Value : "pending";
        stored.CollectionVersion = metadata.Version;
        stored.CollectionTitle = FirstLine(metadata.Description) ?? _config.Title;
        await PublishLocalAsync(stored, ct);
    }

    private async Task<bool> IndexZipAsync(string name, string stamp, List<BookItem>? rows, IndexStateDocument stored, CancellationToken ct)
    {
        var file = new FileInfo(Path.Combine(_config.ArchiveDirectory!, name));
        if (file.LinkTarget is not null || Stamp(file) != stamp) throw new IOException("Linked or changing archive.");
        using var zip = ZipFile.OpenRead(file.FullName);
        if (zip.Entries.Count == 0) throw new InvalidDataException($"Empty archive: {name}");
        // A ZIP can disappear after the first batch. Keep it eligible for cleanup and retry.
        if (_config.RemoveMissingArchives && (stored.LocalZips ??= []).TryAdd(name, "importing"))
            await meili.SaveIndexStateAsync(stored, ct);
        var preserveExisting = stored.Archives.ContainsKey(name);
        // A release can advertise some entries before their files arrive. Publish the rest.
        var complete = rows == null || rows.RemoveAll(b => zip.GetEntry($"{b.File}.{b.Ext}") == null) == 0;
        if (!_config.IncludeDeleted) return complete;
        var listed = rows?.Select(b => $"{b.File}.{b.Ext}").ToHashSet();
        var batch = new List<BookDocument>();
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (listed?.Contains(entry.Name) == true || !entry.Name.EndsWith(".fb2", StringComparison.OrdinalIgnoreCase)
                || entry.FullName != entry.Name || entry.Name.IndexOfAny(['\\', ':']) >= 0) continue;
            // A resumed ZIP can contain new FB2s alongside books omitted by a partial INPX.
            if (preserveExisting)
            {
                var uid = BookUid.For(name, Path.GetFileNameWithoutExtension(entry.Name), entry.Name[^3..]);
                if (await meili.GetDocumentAsync(meili.IndexUid, uid, ct) != null) continue;
            }
            try
            {
                batch.Add(BookDocument.From(LocalFb2.Read(entry, name)));
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or InvalidDataException or NotSupportedException)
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
        return complete;
    }

    private async Task PublishLocalAsync(IndexStateDocument stored, CancellationToken ct)
    {
        stored.IncludeDeleted = _config.IncludeDeleted;
        stored.Total = await meili.CountDocumentsAsync(meili.IndexUid, ct);
        var now = DateTimeOffset.UtcNow;
        stored.IndexedAt = now.ToString("O");
        await meili.SaveIndexStateAsync(stored, ct);
        state.Ready(stored.Total, stored.CollectionTitle, stored.CollectionVersion, now);
        logger.LogInformation("[Index] local update complete, {Count} books", stored.Total);
    }
}
