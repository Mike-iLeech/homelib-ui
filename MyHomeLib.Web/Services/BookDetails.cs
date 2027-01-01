using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using MyHomeLib.Web.Models;
using MyHomeLib.Web.Services.Search;

namespace MyHomeLib.Web.Services;

public record Description(string Annotation, string Publisher, string Translator, string Year, string Isbn, string? CoverId = null);

public sealed class BookDetails(IOptions<LibraryConfig> options, ShelfStore store) : IDisposable
{
    private readonly MemoryCache _covers = new(new MemoryCacheOptions { SizeLimit = 48_000_000 });
    private readonly SemaphoreSlim _slots = new(3);

    public static string ArchivePath(string? root, string archive, string entry)
    {
        if (string.IsNullOrWhiteSpace(root) || !archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            || archive.IndexOfAny(['/', '\\', ':', '\0']) >= 0 || entry.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
            throw new FileNotFoundException("Invalid library entry.");
        var file = new FileInfo(Path.Combine(root, archive));
        if (file.LinkTarget != null) throw new FileNotFoundException("Invalid library archive.");
        return file.FullName;
    }

    public string PathFor(string archive, string entry) => ArchivePath(options.Value.ArchiveDirectory, archive, entry);

    private static XmlReader Reader(Stream stream, long max) => XmlReader.Create(stream, new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = max
    });

    internal static Description Read(XmlReader reader)
    {
        reader.MoveToContent();
        if (reader.LocalName != "FictionBook" || !reader.ReadToFollowing("description", reader.NamespaceURI))
            throw new XmlException("Missing description.");
        using var subtree = reader.ReadSubtree();
        var doc = XElement.Load(subtree);
        var ns = doc.Name.Namespace;
        var title = doc.Element(ns + "title-info") ?? throw new XmlException("Missing title.");
        var pub = doc.Element(ns + "publish-info");
        var cover = title.Element(ns + "coverpage")?.Element(ns + "image")?
            .Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value.TrimStart('#');
        var annotation = title.Element(ns + "annotation");
        string Limit(string? s, int n = 512)
        {
            var value = (s ?? "").Trim();
            return value.Length > n ? value[..n] : value;
        }
        var text = annotation?.HasElements == true
            ? string.Join("\n", annotation.Elements().Select(p => p.Value.Trim())) : annotation?.Value;
        var translators = title.Elements(ns + "translator").Select(t => string.Join(" ",
            t.Elements().Where(e => e.Name.LocalName is "first-name" or "middle-name" or "last-name" or "nickname")
                .Select(e => e.Value.Trim())));
        return new(Limit(text, 16000), Limit(pub?.Element(ns + "publisher")?.Value),
            Limit(string.Join(", ", translators)), Limit(pub?.Element(ns + "year")?.Value),
            Limit(pub?.Element(ns + "isbn")?.Value), cover);
    }

    internal static Description Header(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = Reader(stream, 2_000_000);
        return Read(reader);
    }

    public async Task<Description> InfoAsync(BookDocument book, CancellationToken ct)
    {
        if (!store.Switching)
        {
            using var db = store.Open();
            using var cmd = db.Sql("SELECT annotation,publisher,translator,year,isbn FROM details WHERE uid=@p0 AND failed=0", book.Uid);
            var cached = cmd.Rows(r => new Description(r.GetString(0), r.GetString(1), r.GetString(2),
                r.GetString(3), r.GetString(4))).FirstOrDefault();
            if (cached != null) return cached;
        }
        await _slots.WaitAsync(ct);
        try
        {
            var file = $"{book.File}.{book.Ext}";
            using var zip = ZipFile.OpenRead(PathFor(book.Archive, file));
            var info = Header(zip.GetEntry(file) ?? throw new FileNotFoundException());
            if (store.Switching) return info;
            // Make an opened book searchable even while the initial background pass is running.
            using var db = store.Open();
            using var save = db.Sql("""
                INSERT OR IGNORE INTO details SELECT uid,@p1,@p2,@p3,@p4,@p5,0 FROM books WHERE uid=@p0
                """, book.Uid, info.Annotation, info.Publisher, info.Translator, info.Year, info.Isbn);
            if (save.ExecuteNonQuery() == 1) Interlocked.Increment(ref store.Checked);
            return info;
        }
        finally { _slots.Release(); }
    }

    public async Task<byte[]?> CoverAsync(BookDocument book, CancellationToken ct)
    {
        var file = $"{book.File}.{book.Ext}";
        var path = PathFor(book.Archive, file);
        var key = (book.Uid, File.GetLastWriteTimeUtc(path));
        if (_covers.TryGetValue(key, out byte[]? cached)) return cached;
        await _slots.WaitAsync(ct);
        try
        {
            using var zip = ZipFile.OpenRead(path);
            using var stream = (zip.GetEntry(file) ?? throw new FileNotFoundException()).Open();
            using var reader = Reader(stream, 48_000_000);
            var id = Read(reader).CoverId;
            byte[]? image = null;
            while (!string.IsNullOrEmpty(id) && reader.ReadToFollowing("binary", reader.NamespaceURI))
            {
                ct.ThrowIfCancellationRequested();
                if (reader.GetAttribute("id") != id) continue;
                using var buffer = new MemoryStream();
                var bytes = new byte[16384];
                int n;
                while ((n = reader.ReadElementContentAsBase64(bytes, 0, bytes.Length)) > 0)
                {
                    if (buffer.Length + n > 4_000_000) throw new InvalidDataException();
                    buffer.Write(bytes, 0, n);
                }
                image = buffer.ToArray();
                break;
            }
            _covers.Set(key, image, new MemoryCacheEntryOptions().SetSize(1024 + (image?.Length ?? 0))
                .SetSlidingExpiration(TimeSpan.FromMinutes(30)));
            return image;
        }
        finally { _slots.Release(); }
    }

    public void Dispose()
    {
        _slots.Dispose();
        _covers.Dispose();
    }
}
