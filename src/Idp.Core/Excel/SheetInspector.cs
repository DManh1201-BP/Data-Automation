using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Idp.Core.Model;
using Idp.Core.Text;

namespace Idp.Core.Excel;

/// <param name="Suggested">Field that best matches the heading, or null.</param>
/// <param name="HasFormula">The column is calculated in the workbook, so it is never overwritten.</param>
/// <param name="Prefilled">The free rows already carry a fixed value in this column, such as the unit "PCS".</param>
/// <param name="Sample">Value in the last filled row; the only clue when a column has no heading.</param>
public sealed record SheetColumn(int Number, string Letter, string Header, string? Suggested, bool HasFormula, bool Prefilled = false, string Sample = "");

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
    public SheetInfo Inspect(string sheet, IReadOnlyList<FieldDef> fields, int? headerRow = null, IReadOnlyDictionary<string, string>? hints = null)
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
        var width = rows.Count == 0 ? 0 : rows[bestRow].Keys.Max();
        for (var r = bestRow + 1; r < (totalRow ?? int.MaxValue) && rows.TryGetValue(r, out var cells); r++)
        {
            if (!cells.Any(c => columnNumbers.Contains(c.Key) && c.Value.Element(M + "f") is null && Text(c.Value).Length > 0)) break;
            last = r;
        }

        // Long registers often have rows prepared far ahead: formulas, a unit, nothing else. They all look the same and are still free.
        var prefilled = new HashSet<int>();
        string Constants(int r) => string.Join('\u0001', rows[r].Where(c => c.Key <= width && c.Value.Element(M + "f") is null && Text(c.Value).Trim().Length > 0).OrderBy(c => c.Key).Select(c => c.Key + "=" + Text(c.Value)));
        int Filled(int r) => rows[r].Count(c => c.Key <= width && c.Value.Element(M + "f") is null && Text(c.Value).Trim().Length > 0);
        if (last > bestRow + 2)
        {
            var pattern = Constants(last);
            var top = last;
            while (top > bestRow + 1 && Constants(top - 1) == pattern) top--;
            if (last - top >= 2 && Filled(last) * 2 < Filled(Math.Max(bestRow + 1, top - 1)))
            {
                prefilled = rows[last].Where(c => c.Value.Element(M + "f") is null && Text(c.Value).Trim().Length > 0).Select(c => c.Key).ToHashSet();
                last = top - 1;
            }
        }

        // Assign each field to at most one column, best matches first.
        var pairs = headers.SelectMany(h => fields.Select(f => (h.Column, f.Name, Score: MatchScore(h.Text, f)))).Where(p => p.Score >= 0.75).OrderByDescending(p => p.Score);
        var suggestion = new Dictionary<int, string>();
        foreach (var (column, name, _) in pairs)
            if (!suggestion.ContainsKey(column) && !suggestion.ContainsValue(name)) suggestion[column] = name;

        // The latest row shows how the register is filled today; the first row may be years old.
        var model = rows.GetValueOrDefault(last > bestRow ? last : bestRow + 1);
        var shared = SharedFormulas.Read(_package.Xml(PathOf(_package, sheet)).Root!);
        var unnamed = (model ?? new Dictionary<int, XElement>()).Where(c => c.Key <= width && !columnNumbers.Contains(c.Key) && (c.Value.Element(M + "f") is not null || Text(c.Value).Trim().Length > 0)).Select(c => (Column: c.Key, Text: ""));
        var columns = headers.Concat(unnamed).OrderBy(h => h.Column).Select(h =>
        {
            var cell = model?.GetValueOrDefault(h.Column);
            var formula = cell is not null && IsRealFormula(shared.TextOf(cell));
            var letter = CellRef.ColumnName(h.Column);
            var fixedValue = prefilled.Contains(h.Column);
            var field = formula || fixedValue ? null : hints is not null ? hints.GetValueOrDefault(letter) : suggestion.GetValueOrDefault(h.Column);
            return new SheetColumn(h.Column, letter, h.Text, field, formula, fixedValue, last > bestRow && cell is not null ? Text(cell).Trim() : "");
        }).ToList();

        var maxColumn = Math.Min(headers.Count == 0 ? 1 : headers[^1].Column, 30);
        var preview = Enumerable.Range(1, Math.Min(rows.Keys.DefaultIfEmpty(1).Max(), 60))
            .Select(r => Enumerable.Range(1, maxColumn).Select(c => rows.TryGetValue(r, out var cs) && cs.TryGetValue(c, out var cell) ? Text(cell) : "").ToList()).ToList();
        return new SheetInfo(sheet, bestRow, bestRow + 1, last, totalRow, columns, preview);
    }

    /// <summary>"=100+200" is only a number typed as a sum; a real formula refers to other cells.</summary>
    public static bool IsRealFormula(string? formula) => formula is not null && Regex.IsMatch(Regex.Replace(formula, "\"[^\"]*\"", ""), @"[A-Za-z]{1,3}\$?\d|[A-Za-z]:\$?[A-Za-z]|\[|!");

    /// <summary>Looks for a row that already holds all the given values, so one document is not entered twice.</summary>
    public int? FindRow(string sheet, SheetInfo info, IReadOnlyDictionary<int, string> expected)
    {
        if (expected.Count == 0) return null;
        var data = _package.Xml(PathOf(_package, sheet)).Root!.Element(M + "sheetData")!;
        foreach (var row in data.Elements(M + "row"))
        {
            var number = (int)row.Attribute("r")!;
            if (number <= info.HeaderRow || number > info.LastDataRow) continue;
            var cells = row.Elements(M + "c").ToDictionary(c => CellRef.Parse((string)c.Attribute("r")!).Column);
            if (expected.All(e => cells.TryGetValue(e.Key, out var c) && Same(Text(c), e.Value))) return number;
        }
        return null;
    }

    private static bool Same(string cell, string value)
    {
        if (TextNorm.Compact(cell) == TextNorm.Compact(value)) return true;
        // Dates are stored as day numbers.
        return DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
               && double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && (int)n == d.DayNumber - new DateOnly(1899, 12, 30).DayNumber;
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
