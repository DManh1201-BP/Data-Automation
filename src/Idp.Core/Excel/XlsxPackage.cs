using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Idp.Core.Excel;

/// <summary>
/// An .xlsx file as a set of parts. Only parts that are really changed are written again;
/// everything else (charts, images, themes, macros sheets, printer settings) is copied byte for byte.
/// </summary>
public sealed class XlsxPackage
{
    public static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    public static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    public static readonly XNamespace PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
    public static readonly XNamespace ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";
    private const long MaxUnpacked = 200L * 1024 * 1024;

    private readonly List<string> _order = new();
    private readonly Dictionary<string, byte[]> _parts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, XDocument> _xml = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _changed = new(StringComparer.OrdinalIgnoreCase);

    public string WorkbookPath { get; }
    public IReadOnlyList<(string Name, string Path)> Sheets { get; }
    public IReadOnlyCollection<string> ChangedParts => _changed;
    public IReadOnlyList<string> PartNames => _order;

    public XlsxPackage(byte[] file)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.EndsWith('/')) continue;
                total += entry.Length;
                if (total > MaxUnpacked) throw new InvalidDataException("File Excel quá lớn.");
                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                var name = entry.FullName.Replace('\\', '/').TrimStart('/');
                _parts[name] = buffer.ToArray();
                _order.Add(name);
            }
        }
        catch (InvalidDataException e) when (e.InnerException is null && _order.Count == 0)
        {
            throw new InvalidDataException("Đây không phải là file .xlsx hợp lệ.", e);
        }
        var root = Relations("").FirstOrDefault(r => r.Type.EndsWith("/officeDocument", StringComparison.Ordinal));
        WorkbookPath = root?.Target ?? throw new InvalidDataException("Đây không phải là file .xlsx hợp lệ.");
        var relations = Relations(WorkbookPath).ToDictionary(r => r.Id, r => r.Target);
        Sheets = Xml(WorkbookPath).Root!.Element(Main + "sheets")!.Elements(Main + "sheet")
            .Select(s => (Name: (string)s.Attribute("name")!, Id: (string?)s.Attribute(Rel + "id")))
            .Where(s => s.Id is not null && relations.ContainsKey(s.Id) && relations[s.Id].Contains("worksheets/", StringComparison.OrdinalIgnoreCase))
            .Select(s => (s.Name, relations[s.Id!])).ToList();
        if (Sheets.Count == 0) throw new InvalidDataException("File Excel không có trang tính nào.");
    }

    public sealed record Relation(string Id, string Type, string Target);

    public bool Has(string path) => _parts.ContainsKey(path);
    public byte[] Bytes(string path) => _parts[path];

    public XDocument Xml(string path)
    {
        if (_xml.TryGetValue(path, out var doc)) return doc;
        using var reader = XmlReader.Create(new MemoryStream(_parts[path]), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return _xml[path] = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    public void MarkChanged(string path) => _changed.Add(path);

    public void Remove(string path)
    {
        if (!_parts.Remove(path)) return;
        _xml.Remove(path);
        _order.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
    }

    public static string RelationsPath(string part)
    {
        var slash = part.LastIndexOf('/');
        return part.Length == 0 ? "_rels/.rels" : $"{part[..(slash + 1)]}_rels/{part[(slash + 1)..]}.rels";
    }

    public IReadOnlyList<Relation> Relations(string part)
    {
        var path = RelationsPath(part);
        if (!Has(path)) return Array.Empty<Relation>();
        var folder = part.Contains('/') ? part[..part.LastIndexOf('/')] : "";
        return Xml(path).Root!.Elements(PackageRel + "Relationship")
            .Where(r => (string?)r.Attribute("TargetMode") != "External")
            .Select(r => new Relation((string)r.Attribute("Id")!, (string)r.Attribute("Type")!, Resolve(folder, (string)r.Attribute("Target")!))).ToList();
    }

    private static string Resolve(string folder, string target)
    {
        if (target.StartsWith('/')) return target.TrimStart('/');
        var parts = folder.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var p in target.Split('/'))
        {
            if (p == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else if (p is not ("." or "")) parts.Add(p);
        }
        return string.Join('/', parts);
    }

    public byte[] Save()
    {
        foreach (var path in _changed)
        {
            if (!_xml.TryGetValue(path, out var doc)) continue;
            using var buffer = new MemoryStream();
            using (var writer = XmlWriter.Create(buffer, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false, NewLineHandling = NewLineHandling.None }))
                doc.Save(writer);
            _parts[path] = buffer.ToArray();
        }
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var name in _order)
            {
                using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                stream.Write(_parts[name]);
            }
        return output.ToArray();
    }
}
