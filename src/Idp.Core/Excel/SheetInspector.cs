using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Idp.Core.Model;
using Idp.Core.Text;

namespace Idp.Core.Excel;

/// <param name="Suggested">Field that best matches the heading, or null.</param>
/// <param name="HasFormula">The column is calculated in the workbook, so it is never overwritten.</param>
public sealed record SheetColumn(int Number, string Letter, string Header, string? Suggested, bool HasFormula);

public sealed record SheetInfo(string Sheet, int HeaderRow, int FirstDataRow, int LastDataRow, int? TotalRow, List<SheetColumn> Columns, List<List<string>> Preview);

/// <summary>Reads a worksheet: cell texts, the heading row, the data block below it and the total row.</summary>
public sealed class SheetInspector
{
    private static readonly XNamespace M = XlsxPackage.Main;
    private readonly XlsxPackage _package;
    private readonly List<string> _strings;

    public SheetInspector(XlsxPackage package)
    {
        _package = package;
        var path = package.Relations(package.WorkbookPath).FirstOrDefault(r => r.Type.EndsWith("/sharedStrings", StringComparison.Ordinal))?.Target;
        _strings = path is null || !package.Has(path)
            ? new List<string>()
            : package.Xml(path).Root!.Elements(M + "si").Select(RichText).ToList();
    }

    private static string RichText(XElement e) =>
        string.Concat(e.Descendants(M + "t").Where(t => t.Parent!.Name != M + "rPh").Select(t => t.Value));

    public string Text(XElement cell)
    {
        var value = cell.Element(M + "v")?.Value ?? "";
        return (string?)cell.Attribute("t") switch
        {
            "s" => int.TryParse(value, out var i) && i >= 0 && i < _strings.Count ? _strings[i] : "",
            "inlineStr" => cell.Element(M + "is") is { } s ? RichText(s) : "",
            _ => value
        };
    }

    public static string PathOf(XlsxPackage package, string sheet) =>
        package.Sheets.FirstOrDefault(s => s.Name == sheet).Path ?? throw new ArgumentException($"Không có trang tính \"{sheet}\".");

    /// <param name="fields">Fields that may be written, used to recognise the heading row and suggest a mapping.</param>
    public SheetInfo Inspect(string sheet, IReadOnlyList<FieldDef> fields, int? headerRow = null)
    {
        var data = _package.Xml(PathOf(_package, sheet)).Root!.Element(M + "sheetData")!;
        var rows = data.Elements(M + "row").ToDictionary(r => (int)r.Attribute("r")!, r => r.Elements(M + "c").ToDictionary(c => CellRef.Parse((string)c.Attribute("r")!).Column));

        int bestRow = headerRow ?? 0;
        if (headerRow is null)
        {
            double best = 0;
            foreach (var (number, cells) in rows.Where(r => r.Key <= 40))
            {
                var texts = cells.Values.Select(Text).Where(t => t.Length > 0 && !double.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out _)).ToList();
                var matched = texts.Count(t => BestMatch(t, fields).Score >= 0.75);
                var score = matched * 10 + Math.Min(texts.Count, 9);
                if (texts.Count >= 2 && score > best) { best = score; bestRow = number; }
            }
            if (bestRow == 0) throw new InvalidDataException("Không tìm thấy dòng tiêu đề trong trang tính này.");
        }
        if (!rows.TryGetValue(bestRow, out var headerCells)) throw new InvalidDataException($"Dòng {bestRow} đang trống nên không thể làm dòng tiêu đề.");

        var headers = headerCells.Select(c => (Column: c.Key, Text: Text(c.Value).Trim())).Where(h => h.Text.Length > 0).OrderBy(h => h.Column).ToList();
        var columnNumbers = headers.Select(h => h.Column).ToHashSet();
        var totalRow = FindTotalRow(rows, bestRow, columnNumbers);
        var last = bestRow;
        for (var r = bestRow + 1; r < (totalRow ?? int.MaxValue) && rows.TryGetValue(r, out var cells); r++)
        {
            if (!cells.Any(c => columnNumbers.Contains(c.Key) && c.Value.Element(M + "f") is null && Text(c.Value).Length > 0)) break;
            last = r;
        }

        // Assign each field to at most one column, best matches first.
        var pairs = headers.SelectMany(h => fields.Select(f => (h.Column, f.Name, Score: MatchScore(h.Text, f)))).Where(p => p.Score >= 0.75).OrderByDescending(p => p.Score);
        var suggestion = new Dictionary<int, string>();
        foreach (var (column, name, _) in pairs)
            if (!suggestion.ContainsKey(column) && !suggestion.ContainsValue(name)) suggestion[column] = name;

        var firstBody = rows.GetValueOrDefault(bestRow + 1);
        var columns = headers.Select(h =>
        {
            var formula = firstBody is not null && firstBody.TryGetValue(h.Column, out var c) && c.Element(M + "f") is not null;
            return new SheetColumn(h.Column, CellRef.ColumnName(h.Column), h.Text, formula ? null : suggestion.GetValueOrDefault(h.Column), formula);
        }).ToList();

        var maxColumn = Math.Min(headers.Count == 0 ? 1 : headers[^1].Column, 30);
        var preview = Enumerable.Range(1, Math.Min(rows.Keys.DefaultIfEmpty(1).Max(), 60))
            .Select(r => Enumerable.Range(1, maxColumn).Select(c => rows.TryGetValue(r, out var cs) && cs.TryGetValue(c, out var cell) ? Text(cell) : "").ToList()).ToList();
        return new SheetInfo(sheet, bestRow, bestRow + 1, last, totalRow, columns, preview);
    }

    /// <summary>The first row under the heading that sums the rows above it, or starts with "Tổng" / "Cộng".</summary>
    private int? FindTotalRow(Dictionary<int, Dictionary<int, XElement>> rows, int header, HashSet<int> columns)
    {
        foreach (var (number, cells) in rows.Where(r => r.Key > header).OrderBy(r => r.Key))
        {
            foreach (var (column, cell) in cells)
            {
                var formula = cell.Element(M + "f")?.Value ?? "";
                if (columns.Contains(column) && Regex.IsMatch(formula, @"\b(SUM|SUBTOTAL|AVERAGE)\(", RegexOptions.IgnoreCase)
                    && Regex.Matches(formula, @"\$?" + CellRef.ColumnName(column) + @"\$?(\d+)", RegexOptions.IgnoreCase).Any(m => int.Parse(m.Groups[1].Value) < number && int.Parse(m.Groups[1].Value) > header))
                    return number;
                var text = TextNorm.Compact(Text(cell));
                if (text is "tong" or "cong" || text.StartsWith("tongcong") || text.StartsWith("tongtien") || text == "total") return number;
            }
        }
        return null;
    }

    private static double MatchScore(string header, FieldDef field)
    {
        var h = TextNorm.Compact(header);
        return field.Aliases.Append(field.Label).Max(a => TextNorm.Similarity(h, TextNorm.Compact(a)));
    }

    private static (string? Name, double Score) BestMatch(string header, IReadOnlyList<FieldDef> fields) =>
        fields.Select(f => ((string?)f.Name, MatchScore(header, f))).OrderByDescending(x => x.Item2).FirstOrDefault();
}
