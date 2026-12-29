using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Idp.Core.Excel;
using Idp.Core.Text;

namespace Idp.Core.Grid;

public static class GridReaders
{
    public const int MaxRows = 3000;
    public const int MaxColumns = 60;

    /// <summary>Text shown to people: Vietnamese separators for numbers, day first for dates.</summary>
    public static string Display(decimal n)
    {
        var s = Math.Round(n, 10).ToString("#,##0.##########", CultureInfo.InvariantCulture);
        return s.Replace(',', '\u0001').Replace('.', ',').Replace('\u0001', '.');
    }

    public static GridCell Number(int row, int column, decimal n) => new(row, column, Display(n), ValueParser.Format(Math.Round(n, 10)));
    public static GridCell Date(int row, int column, DateTime d) => new(row, column, d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    /// <summary>.xlsx and .xlsm. Macros are never run; formulas contribute their last calculated value.</summary>
    public static List<GridSheet> Workbook(byte[] file)
    {
        var package = new XlsxPackage(file);
        var inspector = new SheetInspector(package);
        var styles = new CellStyles(package);
        var m = XlsxPackage.Main;
        var hidden = package.Xml(package.WorkbookPath).Descendants(m + "sheet")
            .Where(s => (string?)s.Attribute("state") is "hidden" or "veryHidden").Select(s => (string)s.Attribute("name")!).ToHashSet();
        return package.Sheets.Select(s =>
        {
            var cells = new List<GridCell>();
            var data = package.Xml(s.Path).Root!.Element(m + "sheetData");
            foreach (var c in (data?.Elements(m + "row") ?? Enumerable.Empty<XElement>()).Take(MaxRows).Elements(m + "c"))
            {
                var (column, row) = CellRef.Parse((string)c.Attribute("r")!);
                var type = (string?)c.Attribute("t");
                if (column > MaxColumns || type == "e") continue;
                var text = inspector.Text(c).Trim();
                if (text.Length == 0) continue;
                if (type is null or "n" && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && Math.Abs(n) < 1e15)
                    cells.Add(styles.IsDate((string?)c.Attribute("s")) && n is >= 1 and < 2958466 ? Date(row, column, DateTime.FromOADate(n)) : Number(row, column, (decimal)n));
                else cells.Add(new GridCell(row, column, text));
            }
            return new GridSheet(s.Name, hidden.Contains(s.Name), cells);
        }).ToList();
    }

    public static List<GridSheet> Csv(byte[] file)
    {
        var text = Decode(file);
        var first = text.Split('\n').FirstOrDefault(l => l.Trim().Length > 0) ?? "";
        var separator = new[] { ';', '\t', ',', '|' }.OrderByDescending(c => first.Count(x => x == c)).First();
        var cells = new List<GridCell>();
        int row = 1, column = 1;
        var value = new StringBuilder();
        var quoted = false;
        void Add()
        {
            var s = value.ToString().Trim();
            value.Clear();
            if (s.Length > 0 && column <= MaxColumns)
                // A file separated by commas or tabs uses a decimal point; one separated by semicolons follows Vietnamese settings.
                cells.Add(separator != ';' && System.Text.RegularExpressions.Regex.IsMatch(s, @"^-?(0|[1-9]\d{0,14})(\.\d+)?$") && ValueParser.ToDecimal(s) is { } n
                    ? Number(row, column, n) with { Text = s } : new GridCell(row, column, s));
            column++;
        }
        for (var i = 0; i < text.Length && row <= MaxRows; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') value.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { value.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"' && value.ToString().Trim().Length == 0) { quoted = true; value.Clear(); }
            else if (c == separator) Add();
            else if (c == '\n') { Add(); row++; column = 1; }
            else if (c != '\r') value.Append(c);
        }
        Add();
        return new List<GridSheet> { new("CSV", false, cells) };
    }

    private static string Decode(byte[] file)
    {
        if (file.Length > 1 && file[0] == 0xFF && file[1] == 0xFE) return Encoding.Unicode.GetString(file, 2, file.Length - 2);
        try { return new UTF8Encoding(false, true).GetString(file).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1258).GetString(file).Normalize();
        }
    }

    /// <summary>Paragraphs become rows with one cell; tables keep their cells.</summary>
    public static List<GridSheet> Word(byte[] file)
    {
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        XDocument document;
        using (var zip = new ZipArchive(new MemoryStream(file)))
        {
            var entry = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException("File Word không hợp lệ.");
            if (entry.Length > 50 * 1024 * 1024) throw new InvalidDataException("File Word quá lớn.");
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document = XDocument.Load(reader);
        }
        var cells = new List<GridCell>();
        var row = 0;
        IEnumerable<string> Lines(XElement paragraph)
        {
            var line = new StringBuilder();
            foreach (var e in paragraph.Descendants())
            {
                if (e.Name == w + "t") line.Append(e.Value);
                else if (e.Name == w + "tab") line.Append(' ');
                else if (e.Name == w + "br" || e.Name == w + "cr") line.Append('\n');
            }
            return line.ToString().Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);
        }
        void Read(IEnumerable<XElement> blocks)
        {
            foreach (var block in blocks)
            {
                if (row > MaxRows) return;
                if (block.Name == w + "p") foreach (var line in Lines(block)) cells.Add(new GridCell(++row, 1, line));
                else if (block.Name == w + "sdt") Read(block.Elements(w + "sdtContent").Elements());
                else if (block.Name == w + "tbl")
                    foreach (var tr in block.Elements(w + "tr"))
                    {
                        row++;
                        var column = 1;
                        foreach (var tc in tr.Elements(w + "tc"))
                        {
                            var text = string.Join(' ', tc.Descendants(w + "p").SelectMany(Lines));
                            if (text.Length > 0 && column <= MaxColumns) cells.Add(new GridCell(row, column, text));
                            column += (int?)tc.Element(w + "tcPr")?.Element(w + "gridSpan")?.Attribute(w + "val") ?? 1;
                        }
                    }
            }
        }
        Read(document.Root!.Element(w + "body")!.Elements());
        return new List<GridSheet> { new("Word", false, cells) };
    }
}

/// <summary>Reads the old binary formats .xls and .xlsb. Implemented outside the core because it needs a library.</summary>
public interface ILegacyWorkbookReader
{
    List<GridSheet> Read(byte[] file);
}
