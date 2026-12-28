using System.Globalization;
using System.Text.RegularExpressions;

namespace Idp.Core.Excel;

/// <summary>
/// Describes how rows of one sheet move: rows from InsertAt down move by Count, and
/// ranges that ended at one of ExtendFrom now end at ExtendTo.
/// </summary>
public sealed record RowShift(string Sheet, int InsertAt, int Count, IReadOnlyCollection<int> ExtendFrom, int ExtendTo, int FirstExtendableRow)
{
    public int Move(int row) => row >= InsertAt ? row + Count : row;

    public (int Start, int End) MoveRange(int start, int end)
    {
        if (end > start && start >= FirstExtendableRow && ExtendFrom.Contains(end)) return (Move(start), Math.Max(ExtendTo, Move(end)));
        return (Move(start), Move(end));
    }
}

/// <summary>Rewrites cell references inside Excel formulas without touching strings, functions or structured references.</summary>
public static class FormulaShifter
{
    private const string Cell = @"\$?[A-Za-z]{1,3}\$?\d{1,7}";
    private static readonly Regex Token = new(
        @"(?<skip>""(?:[^""]|"""")*""|(?:'\[[^\]]+\](?:[^']|'')*'|\[\d+\][\p{L}\p{N}_.]*)!" + Cell + "(?::" + Cell + @")?|\[(?:[^\[\]]|\[[^\[\]]*\])*\])"
        + @"|(?<![\p{L}\p{N}_.$])(?<sheet>'(?:[^']|'')+'!|[\p{L}_][\p{L}\p{N}_.]*!)?(?:(?<a>" + Cell + ")(?::(?<b>" + Cell + @"))?|(?<ra>\$?\d{1,7}):(?<rb>\$?\d{1,7}))(?![\p{L}\p{N}_(.!\[])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string Shift(string formula, string formulaSheet, RowShift shift) =>
        Token.Replace(formula, m =>
        {
            if (m.Groups["skip"].Success) return m.Value;
            var sheet = m.Groups["sheet"].Success ? Unquote(m.Groups["sheet"].Value) : formulaSheet;
            if (!string.Equals(sheet, shift.Sheet, StringComparison.OrdinalIgnoreCase)) return m.Value;
            var prefix = m.Groups["sheet"].Value;
            if (m.Groups["ra"].Success)
            {
                var (s, e) = shift.MoveRange(RowOf(m.Groups["ra"].Value), RowOf(m.Groups["rb"].Value));
                return prefix + WithRow(m.Groups["ra"].Value, s) + ":" + WithRow(m.Groups["rb"].Value, e);
            }
            var a = m.Groups["a"].Value;
            if (!m.Groups["b"].Success) return prefix + WithRow(a, shift.Move(RowOf(a)));
            var b = m.Groups["b"].Value;
            var (start, end) = shift.MoveRange(RowOf(a), RowOf(b));
            return prefix + WithRow(a, start) + ":" + WithRow(b, end);
        });

    /// <summary>What Excel does when a formula is copied down: relative rows move, $-rows stay.</summary>
    public static string CopyTo(string formula, int rowOffset, int columnOffset = 0) =>
        Token.Replace(formula, m =>
        {
            if (m.Groups["skip"].Success) return m.Value;
            var prefix = m.Groups["sheet"].Value;
            if (m.Groups["ra"].Success)
                return prefix + Relative(m.Groups["ra"].Value, rowOffset, 0) + ":" + Relative(m.Groups["rb"].Value, rowOffset, 0);
            var text = prefix + Relative(m.Groups["a"].Value, rowOffset, columnOffset);
            return m.Groups["b"].Success ? text + ":" + Relative(m.Groups["b"].Value, rowOffset, columnOffset) : text;
        });

    private static string Relative(string reference, int rowOffset, int columnOffset)
    {
        var m = Regex.Match(reference, @"^(\$?)([A-Za-z]*)(\$?)(\d+)$");
        string dollarColumn = m.Groups[1].Value, letters = m.Groups[2].Value, dollarRow = m.Groups[3].Value;
        // For whole-row references such as $3 the only dollar sign lands in the first group.
        if (letters.Length == 0) { dollarRow = dollarColumn; dollarColumn = ""; }
        var row = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
        if (dollarRow.Length == 0) row = Math.Max(1, row + rowOffset);
        if (letters.Length > 0 && dollarColumn.Length == 0 && columnOffset != 0) letters = CellRef.ColumnName(Math.Max(1, CellRef.ColumnNumber(letters) + columnOffset));
        return dollarColumn + letters + dollarRow + row.ToString(CultureInfo.InvariantCulture);
    }

    private static int RowOf(string reference) => int.Parse(Regex.Match(reference, @"\d+$").Value, CultureInfo.InvariantCulture);
    private static string WithRow(string reference, int row) => Regex.Replace(reference, @"\d+$", row.ToString(CultureInfo.InvariantCulture));

    private static string Unquote(string sheet)
    {
        sheet = sheet[..^1];
        return sheet.StartsWith('\'') ? sheet[1..^1].Replace("''", "'") : sheet;
    }
}

public static class CellRef
{
    public static int ColumnNumber(string letters)
    {
        var n = 0;
        foreach (var c in letters.ToUpperInvariant()) n = n * 26 + (c - 'A' + 1);
        return n;
    }

    public static string ColumnName(int number)
    {
        var s = "";
        while (number > 0) { number--; s = (char)('A' + number % 26) + s; number /= 26; }
        return s;
    }

    public static (int Column, int Row) Parse(string reference)
    {
        var letters = reference.TakeWhile(char.IsLetter).Count();
        return (ColumnNumber(reference[..letters]), int.Parse(reference[letters..], CultureInfo.InvariantCulture));
    }

    public static string Make(int column, int row) => ColumnName(column) + row.ToString(CultureInfo.InvariantCulture);
}
