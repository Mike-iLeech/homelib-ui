namespace MyHomeLib.Web.Models;

/// <summary>
/// Which library this instance serves. Operator-controlled only — the magnet URI is never
/// accepted from a request on this branch, which is what keeps the instance from being
/// turned into an open torrent relay.
/// </summary>
public class LibraryConfig
{
    /// <summary>Magnet URI of the library torrent. Required unless <see cref="InpxPath"/> is set.</summary>
    public string? MagnetUri { get; set; }

    /// <summary>
    /// Optional path to a local .inpx file. When set, indexing reads it directly and
    /// TorrServe is not contacted at startup.
    /// </summary>
    public string? InpxPath { get; set; }

    /// <summary>Read indexed books from ZIPs in this directory instead of TorrServe.</summary>
    public string? ArchiveDirectory { get; set; }

    /// <summary>Poll local ZIPs and INPX in serve mode. Zero disables automatic additions.</summary>
    public int LocalScanSeconds { get; set; }

    /// <summary>Remove books only after confirming a local ZIP is missing on a healthy share.</summary>
    public bool RemoveMissingArchives { get; set; }

    /// <summary>Human-readable collection name, shown in OPDS and the thin UI.</summary>
    public string Title { get; set; } = "MyHomeLib";

    /// <summary>Re-index on startup even when the stored signature matches.</summary>
    public bool ForceReindex { get; set; }

    /// <summary>
    /// Whether to index books the INPX flags as deleted. True by default, because in a local
    /// collection the flag means "withdrawn from the website", not "absent from the torrent":
    /// sampling 1,044 such rows across four archives found the file present every time.
    /// Excluding them hid 113,350 downloadable books out of 702,461.
    /// </summary>
    public bool IncludeDeleted { get; set; } = true;

    /// <summary>
    /// Genre codes to keep out of the reader-facing surfaces: the /m pages and the OPDS
    /// catalog. Intended for a device a child uses — the codes in this collection are
    /// love_erotica, love_hard and home_sex.
    /// </summary>
    /// <remarks>
    /// This is a filter, not a lock. The JSON API under /api is deliberately left alone so
    /// the SPA still works, which means anyone who can type a URL can still reach a blocked
    /// book. It removes the material from browsing, not from the server.
    /// </remarks>
    public string[] BlockedGenres { get; set; } = [];

    /// <summary>Documents pushed to Meilisearch per request.</summary>
    public int IndexBatchSize { get; set; } = 10_000;
}
