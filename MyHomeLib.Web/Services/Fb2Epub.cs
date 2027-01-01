using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using MyHomeLib.Web.Services.Search;

namespace MyHomeLib.Web.Services;

internal sealed class EpubException(string message, Exception? inner = null) : Exception(message, inner);

internal static class Fb2Epub
{
    internal const string ContentType = "application/epub+zip";
    // One conversion at a time, independently of the slots for original downloads.
    private static readonly SemaphoreSlim Slot = new(1, 1);
    private static readonly XNamespace Html = "http://www.w3.org/1999/xhtml";
    private static readonly XNamespace Opf = "http://www.idpf.org/2007/opf";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Epub = "http://www.idpf.org/2007/ops";

    internal static async Task<FileStream> CreateAsync(Stream input, long size, BookDocument book, CancellationToken ct)
    {
        if (!book.Ext.Equals("fb2", StringComparison.OrdinalIgnoreCase) || size > 64L * 1024 * 1024)
            throw new EpubException("Expected an FB2 file up to 64 MiB.");

        await Slot.WaitAsync(ct);
        try
        {
            var file = new FileStream(Path.GetTempFileName(), FileMode.Truncate, FileAccess.ReadWrite,
                FileShare.None, 65536, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
            try
            {
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                    Write(zip, input, book, ct);
                file.Position = 0;
                return file;
            }
            catch
            {
                await file.DisposeAsync();
                throw;
            }
        }
        catch (Exception ex) when (ex is XmlException or FormatException or ArgumentException or InvalidDataException)
        {
            throw new EpubException("Invalid FB2 document.", ex);
        }
        finally { Slot.Release(); }
    }

    private static void Write(ZipArchive zip, Stream input, BookDocument book, CancellationToken ct)
    {
        using (var mime = zip.CreateEntry("mimetype", CompressionLevel.NoCompression).Open())
            mime.Write(Encoding.ASCII.GetBytes(ContentType));
        void Xml(string name, XElement root)
        {
            using var stream = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
            root.Save(stream, SaveOptions.DisableFormatting);
        }

        XNamespace container = "urn:oasis:names:tc:opendocument:xmlns:container";
        Xml("META-INF/container.xml", new XElement(container + "container", new XAttribute("version", "1.0"),
            new XElement(container + "rootfiles", new XElement(container + "rootfile",
                new XAttribute("full-path", "book.opf"), new XAttribute("media-type", "application/oebps-package+xml")))));

        var manifest = new XElement(Opf + "manifest");
        XElement Item(string id, string path, string type)
        {
            var item = new XElement(Opf + "item", new XAttribute("id", id),
                new XAttribute("href", path), new XAttribute("media-type", type));
            manifest.Add(item);
            return item;
        }
        var body = new XElement(Html + "body");
        var toc = new XElement(Html + "ol");
        var anchors = new Dictionary<string, string>();
        var images = new Dictionary<string, XElement>();
        var links = new List<(XElement Node, string Target)>();
        var pictures = new List<(XElement Node, string Target)>();
        string? cover = null;
        int coverDepth = -1, bodyDepth = -1, serial = 0, headings = 0, nodes = 0, text = 0;
        var current = body;
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64L * 1024 * 1024,
            IgnoreComments = true, IgnoreProcessingInstructions = true
        });
        if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "FictionBook")
            throw new EpubException("Missing FictionBook root.");
        string Href() => reader.GetAttribute("href", "http://www.w3.org/1999/xlink") ?? reader.GetAttribute("href") ?? "";
        var buffer = new byte[65536];
        var chars = new char[16384];
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (++nodes > 500_000 || reader.Depth > 96) throw new EpubException("FB2 is too complex.");
            if (reader.NodeType == XmlNodeType.EndElement)
            {
                if (reader.Depth == coverDepth) coverDepth = -1;
                if (reader.Depth == bodyDepth) bodyDepth = -1;
                else if (bodyDepth >= 0)
                {
                    if (reader.LocalName == "title" && ++headings <= 2000)
                    {
                        var label = current.Value.Trim();
                        if (label.Length > 300) label = string.Concat(label.EnumerateRunes().Take(300));
                        if (label.Length > 0)
                            toc.Add(new XElement(Html + "li", new XElement(Html + "a",
                                new XAttribute("href", "text.xhtml#" + current.Attribute("id")!.Value), label)));
                    }
                    current = current.Parent!;
                }
                continue;
            }
            if (reader.NodeType != XmlNodeType.Element)
            {
                if (bodyDepth >= 0 && reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                {
                    int length;
                    while ((length = reader.ReadValueChunk(chars, 0, chars.Length)) != 0)
                    {
                        if ((text += length) > 12_000_000) throw new EpubException("FB2 text is too large.");
                        current.Add(new XText(new string(chars, 0, length)));
                    }
                }
                continue;
            }

            var name = reader.LocalName;
            if (bodyDepth < 0)
            {
                if (name == "body" && reader.Depth == 1 && !reader.IsEmptyElement) bodyDepth = reader.Depth;
                else if (name == "coverpage" && !reader.IsEmptyElement) coverDepth = reader.Depth;
                else if (name == "image" && coverDepth >= 0) cover ??= Href();
                else if (name == "binary" && reader.Depth == 1 && !reader.IsEmptyElement &&
                         reader.GetAttribute("id") is { Length: > 0 } key && !images.ContainsKey("#" + key))
                {
                    // Decode inline images directly to the ZIP. Never use an FB2 identifier as a file path.
                    if (images.Count >= 4096) throw new EpubException("Too many images.");
                    reader.Read();
                    int n = reader.ReadContentAsBase64(buffer, 0, buffer.Length);
                    string? ext = buffer.AsSpan(0, n) switch
                    {
                        [255, 216, 255, ..] => "jpeg",
                        [137, 80, 78, 71, 13, 10, 26, 10, ..] => "png",
                        [71, 73, 70, 56, ..] => "gif",
                        _ => null
                    };
                    if (ext == null) continue;
                    var id = "img" + images.Count;
                    var path = id + "." + ext;
                    images.Add("#" + key, Item(id, path, "image/" + ext));
                    using var dest = zip.CreateEntry(path, CompressionLevel.NoCompression).Open();
                    do
                    {
                        ct.ThrowIfCancellationRequested();
                        dest.Write(buffer, 0, n);
                    } while ((n = reader.ReadContentAsBase64(buffer, 0, buffer.Length)) > 0);
                }
                continue;
            }

            // Only emit known XHTML tags. Source markup, scripts and arbitrary attributes are never copied.
            string tag = name switch
            {
                "p" or "v" or "text-author" or "subtitle" => "p",
                "strong" or "sub" or "sup" or "code" or "table" or "tr" or "th" or "td" => name,
                "emphasis" => "em", "strikethrough" => "s", "cite" or "epigraph" => "blockquote",
                "empty-line" => "br", "image" => "img",
                "section" or "title" or "annotation" or "poem" or "stanza" => "div",
                _ => "span"
            };
            var node = new XElement(Html + tag);
            current.Add(node);
            if (reader.GetAttribute("id") is { Length: > 0 } target)
            {
                var anchor = "b" + ++serial;
                if (anchors.TryAdd("#" + target, anchor)) node.SetAttributeValue("id", anchor);
            }
            if (name == "title" && node.Attribute("id") == null) node.SetAttributeValue("id", "b" + ++serial);
            if (name is "section" or "title" or "subtitle" or "v" or "stanza" or "text-author")
                node.SetAttributeValue("class", name);
            if (name == "a") links.Add((node, Href()));
            if (name is "td" or "th")
                foreach (var span in new[] { "colspan", "rowspan" })
                    if (int.TryParse(reader.GetAttribute(span), out int count) && count is > 1 and <= 1000)
                        node.SetAttributeValue(span, count);
            if (name == "image")
            {
                node.SetAttributeValue("alt", reader.GetAttribute("alt") ?? "");
                pictures.Add((node, Href()));
            }
            if (!reader.IsEmptyElement) current = node;
        }
        foreach (var (node, target) in links)
        {
            string? href = anchors.TryGetValue(target, out var anchor) ? "#" + anchor :
                Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : null;
            if (href == null) continue;
            node.Name = Html + "a";
            node.SetAttributeValue("href", href);
        }
        foreach (var (node, target) in pictures)
        {
            if (images.TryGetValue(target, out var image)) node.SetAttributeValue("src", image.Attribute("href")!.Value);
            else node.Remove();
        }
        if (!body.DescendantNodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)) && !body.Descendants(Html + "img").Any())
            throw new EpubException("Missing book text.");
        var title = string.IsNullOrWhiteSpace(book.Title) ? book.File : book.Title;
        var lang = Regex.IsMatch(book.Lang, @"\A[a-zA-Z]{2,3}(-[a-zA-Z0-9]{2,8})*\z") ? book.Lang : "und";
        if (cover != null && images.TryGetValue(cover, out var front))
        {
            front.SetAttributeValue("properties", "cover-image");
            body.AddFirst(new XElement(Html + "div", new XAttribute("class", "cover"),
                new XElement(Html + "img", new XAttribute("src", front.Attribute("href")!.Value), new XAttribute("alt", title))));
        }
        if (!toc.HasElements) toc.Add(new XElement(Html + "li", new XElement(Html + "a", new XAttribute("href", "text.xhtml"), title)));
        const string css = "img{max-width:100%;height:auto}.cover{text-align:center;page-break-after:always}" +
            ".section+.section{page-break-before:always}.title,.subtitle{text-align:center;font-weight:bold}" +
            ".title{font-size:1.35em}.v{margin:0}.stanza{margin:1em}.text-author{text-align:right;font-style:italic}";
        XElement Page(XElement content) => new(Html + "html", new XAttribute(XNamespace.Xml + "lang", lang),
            new XElement(Html + "head", new XElement(Html + "title", title), new XElement(Html + "style", css)), content);
        Xml("text.xhtml", Page(body));
        Xml("nav.xhtml", Page(new XElement(Html + "body", new XElement(Html + "nav",
            new XAttribute(XNamespace.Xmlns + "epub", Epub), new XAttribute(Epub + "type", "toc"), toc))));
        Item("nav", "nav.xhtml", "application/xhtml+xml").SetAttributeValue("properties", "nav");
        Item("text", "text.xhtml", "application/xhtml+xml");
        Xml("book.opf", new XElement(Opf + "package", new XAttribute("version", "3.0"), new XAttribute("unique-identifier", "uid"),
            new XElement(Opf + "metadata", new XAttribute(XNamespace.Xmlns + "dc", Dc),
                new XElement(Dc + "identifier", new XAttribute("id", "uid"), "urn:uuid:" + Guid.NewGuid()),
                new XElement(Dc + "title", title), new XElement(Dc + "language", lang),
                book.AuthorList.Select(a => new XElement(Dc + "creator", a)),
                new XElement(Opf + "meta", new XAttribute("property", "dcterms:modified"), DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"))),
            manifest, new XElement(Opf + "spine", new XElement(Opf + "itemref", new XAttribute("idref", "text")))));
    }
}
