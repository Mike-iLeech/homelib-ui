using System.IO.Compression;

namespace MyHomeLib.Web.Services.Search;

public partial class LibraryIndexerService
{
    private const string Removing = "removing";
    private HashSet<string> _missing = [];
    private int _confirmations;

    private void ResetMissing()
    {
        _missing.Clear();
        _confirmations = 0;
    }

    private static bool UnsafeDrop(int known, int missing) =>
        missing >= known || missing > Math.Max(1, known / 10);

    // A forced rebuild may start after a permanent deletion, before the monitor is running.
    private async Task<bool> ConfirmRebuildSourceAsync(Dictionary<string, string> known,
        Dictionary<string, string> stable, string inpxStamp, CancellationToken ct)
    {
        var missing = known.Keys.Where(name => !stable.ContainsKey(name)).ToHashSet();
        if (missing.Count == 0) return true;
        var witness = stable.Keys.FirstOrDefault(name => known.GetValueOrDefault(name) == stable[name]);
        if (UnsafeDrop(known.Count, missing.Count) || witness == null) return false;
        for (var pass = 0; pass < 3; pass++)
        {
            if (pass > 0) await Task.Delay(TimeSpan.FromSeconds(_config.LocalScanSeconds), ct);
            var files = LocalFiles();
            if (files.Count != stable.Count + 1 || stable.Any(p => files.GetValueOrDefault(p.Key) != p.Value)
                || !ConfirmMissing(missing, witness, stable[witness], inpxStamp)) return false;
        }
        return true;
    }

    private bool ConfirmMissing(HashSet<string> missing, string witness, string witnessStamp, string inpxStamp)
    {
        try
        {
            return VerifyFiles(missing, witness, witnessStamp, inpxStamp);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            logger.LogWarning(ex, "[Index] cannot confirm archive removal, keeping books");
            return false;
        }
    }

    private bool VerifyFiles(HashSet<string> missing, string witness, string witnessStamp, string inpxStamp)
    {
        // File.Exists also returns false for access errors. Only ENOENT counts as absence.
        foreach (var name in missing)
        {
            if (name.IndexOfAny(['/', '\\', ':', '\0']) >= 0 || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return false;
            try
            {
                File.GetAttributes(Path.Combine(_config.ArchiveDirectory!, name));
                return false;
            }
            catch (FileNotFoundException) { }
        }

        // Prove both the catalog and a previously indexed ZIP can still be opened on this mount.
        var archive = new FileInfo(Path.Combine(_config.ArchiveDirectory!, witness));
        if (archive.LinkTarget != null || Stamp(archive) != witnessStamp ||
            Stamp(new FileInfo(_config.InpxPath!)) != inpxStamp) return false;
        using var index = ZipFile.OpenRead(_config.InpxPath!);
        using var zip = ZipFile.OpenRead(archive.FullName);
        return index.Entries.Any(e => e.Name.EndsWith(".inp", StringComparison.OrdinalIgnoreCase))
            && zip.Entries.Count > 0;
    }

    private async Task<bool> RemoveMissingAsync(IndexStateDocument stored, Dictionary<string, string> files,
        Dictionary<string, string> stable, CancellationToken ct)
    {
        if (stored.LocalZips is not { Count: > 0 } known) return false;
        // A ZIP being copied may be absent from 'stable' but is still physically present.
        var missing = known.Keys.Where(name => !files.ContainsKey(name)).ToHashSet();
        var witness = stable.Keys.FirstOrDefault(name => known.GetValueOrDefault(name) == stable[name]);
        if (missing.Count == 0 || UnsafeDrop(known.Count, missing.Count) || witness == null
            || !ConfirmMissing(missing, witness, stable[witness], files[""]))
        {
            ResetMissing();
            return false;
        }
        if (!_missing.SetEquals(missing))
        {
            _missing = missing;
            _confirmations = 0;
        }
        if (++_confirmations < 3) return false;
        ResetMissing();

        // Meilisearch string filters are case-insensitive. Delete only exact archive matches.
        var ids = new List<string>();
        foreach (var name in missing)
        {
            var query = new MeiliSearchRequest
            {
                Filter = [$"archive = \"{name.Replace("\"", "\\\"")}\""],
                AttributesToRetrieve = ["uid", "archive"],
                HitsPerPage = 1000,
            };
            while (true)
            {
                var page = await meili.SearchAsync(meili.IndexUid, query, ct);
                if (page.TotalHits >= LibrarySearchService.MaxReachableHits)
                    throw new InvalidOperationException("Archive exceeds the search window.");
                ids.AddRange(page.Hits.Where(b => b.Archive == name).Select(b => b.Uid));
                if (query.Page >= page.TotalPages) break;
                query.Page++;
            }
        }
        if (ids.Count >= await meili.CountDocumentsAsync(meili.IndexUid, ct)) return false;

        // Invalidate both fingerprints before the write so a returned ZIP is reimported
        // even if the process stops between deleting books and saving the new total.
        foreach (var name in missing)
        {
            known[name] = Removing;
            stored.Archives.Remove(name);
        }
        stored.Signature = "pending";
        await meili.SaveIndexStateAsync(stored, ct);
        if (!ConfirmMissing(missing, witness, stable[witness], files[""])) return true;
        if (ids.Count > 0) await meili.DeleteBooksAsync(ids.ToArray(), ct);
        foreach (var name in missing) known.Remove(name);
        await PublishLocalAsync(stored, ct);
        logger.LogInformation("[Index] removed {Books} books from missing ZIPs: {Names}", ids.Count, missing);
        return true;
    }
}
