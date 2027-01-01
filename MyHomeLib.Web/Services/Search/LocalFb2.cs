using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using MyHomeLib.Library;

namespace MyHomeLib.Web.Services.Search;

internal static class LocalFb2
{
    // Stop before the body and embedded images, which can be many megabytes per book.
    public static BookItem Read(ZipArchiveEntry entry, string archive)
    {
        using var source = entry.Open();
        using var reader = XmlReader.Create(source, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 2_000_000,
        });
        reader.MoveToContent();
        if (reader.LocalName != "FictionBook" || !reader.ReadToFollowing("title-info", reader.NamespaceURI))
            throw new XmlException("Missing FB2 title-info.");
        using var subtree = reader.ReadSubtree();
        var info = XElement.Load(subtree);
        var ns = info.Name.Namespace;
        var sequence = info.Element(ns + "sequence");
        var file = Path.GetFileNameWithoutExtension(entry.Name);
        var title = info.Element(ns + "book-title")?.Value.Trim();
        return new BookItem
        {
            ArchiveFile = archive,
            File = file,
            Ext = Path.GetExtension(entry.Name).TrimStart('.'),
            Id = int.TryParse(file, out var id) ? id : 0,
            Size = entry.Length,
            Date = DateOnly.FromDateTime(entry.LastWriteTime.Date),
            Title = string.IsNullOrEmpty(title) ? file : title,
            Authors = string.Join(':', info.Elements(ns + "author").Select(a =>
                a.Element(ns + "last-name") == null && a.Element(ns + "first-name") == null
                    ? a.Element(ns + "nickname")?.Value
                    : $"{a.Element(ns + "last-name")?.Value},{a.Element(ns + "first-name")?.Value},{a.Element(ns + "middle-name")?.Value}")),
            Genre = string.Join(':', info.Elements(ns + "genre").Select(g => g.Value.Trim())),
            Lang = info.Element(ns + "lang")?.Value.Trim(),
            Series = sequence?.Attribute("name")?.Value,
            SeriesNo = sequence?.Attribute("number")?.Value,
        };
    }
}
