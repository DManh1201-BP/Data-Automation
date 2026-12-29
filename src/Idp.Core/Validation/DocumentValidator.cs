using System.Globalization;
using Idp.Core.Model;
using Idp.Core.Text;

namespace Idp.Core.Validation;

/// <summary>Finds missing, malformed, inconsistent and duplicate data. Messages are shown to the user as they are.</summary>
public static class DocumentValidator
{
    public const double LowConfidence = 0.7;
    private static readonly CultureInfo Vi = MakeCulture();

    public static List<Issue> Validate(DocProfile profile, IReadOnlyList<FieldValue> fields, IReadOnlyList<RowValue> rows)
    {
        var issues = new List<Issue>();
        foreach (var def in profile.Fields)
            CheckValue(def, fields.FirstOrDefault(f => f.Name == def.Name), null, issues);

        if (profile.Table is not null)
        {
            if (rows.Count == 0)
                issues.Add(new Issue { Severity = "error", Code = "table.empty", Message = "Không đọc được dòng nào trong bảng." });
            for (var r = 0; r < rows.Count; r++)
                foreach (var def in profile.Table.Columns)
                    CheckValue(def, rows[r].Cells.GetValueOrDefault(def.Name), r, issues);
            CheckRepeatedRows(profile, rows, issues);
        }
        foreach (var rule in profile.Rules) CheckRule(rule, profile, fields, rows, issues);
        return issues;
    }

    /// <summary>Same business key means the same paper, e.g. seller tax code + series + number for an invoice.</summary>
    public static string? DuplicateKey(DocProfile profile, IReadOnlyList<FieldValue> fields)
    {
        var parts = profile.DuplicateKey.Select(k => TextNorm.Compact(fields.FirstOrDefault(f => f.Name == k)?.Value)).ToList();
        return parts.Count == 0 || parts.Any(p => p.Length == 0) ? null : profile.Id + "|" + string.Join('|', parts);
    }

    private static void CheckValue(FieldDef def, FieldValue? field, int? row, List<Issue> issues)
    {
        var place = row is null ? def.Label : $"Dòng {row + 1}, {def.Label}";
        void Add(string severity, string code, string message) =>
            issues.Add(new Issue { Severity = severity, Code = code, Message = message, Field = def.Name, Row = row });

        var value = field?.Value;
        if (string.IsNullOrWhiteSpace(value))
        {
            if (def.Required) Add("error", "required", $"{place}: thiếu dữ liệu.");
            return;
        }
        var problem = FormatProblem(def.Type, value);
        if (problem is not null) Add(problem.Value.Blocking ? "error" : "warning", "format", $"{place}: {problem.Value.Message}");
        else if (field!.Confidence < LowConfidence && field.Source != "user" && def.Type != "integer")
            Add("warning", "confidence", $"{place}: độ tin cậy thấp, hãy đối chiếu với tài liệu gốc.");
    }

    public static (bool Blocking, string Message)? FormatProblem(string type, string value)
    {
        switch (type)
        {
            case "money" or "number" or "percent" or "integer":
                if (ValueParser.ToDecimal(value) is not { } n) return (true, "không phải là số.");
                if (type == "percent" && n is < 0 or > 100) return (true, "phần trăm phải từ 0 đến 100.");
                return null;
            case "date":
                return DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? null : (true, "ngày không hợp lệ.");
            case "taxCode":
                if (value.Length is not (10 or 12 or 13) || !value.All(char.IsAsciiDigit)) return (true, "mã số thuế phải có 10, 12 hoặc 13 chữ số.");
                return value.Length == 12 || TaxCodeChecksumOk(value) ? null : (false, "mã số thuế sai số kiểm tra, có thể đã đọc nhầm một chữ số.");
            case "idNumber":
                return value.Length is 9 or 12 && value.All(char.IsAsciiDigit) ? null : (true, "số giấy tờ phải có 9 hoặc 12 chữ số.");
            case "phone":
                return value.Length is 10 or 11 && value.All(char.IsAsciiDigit) && value[0] is '0' or '8' ? null : (false, "số điện thoại không đúng định dạng.");
            default:
                return null;
        }
    }

    /// <summary>The tenth digit of a Vietnamese enterprise tax code is a weighted modulo-11 check digit.</summary>
    public static bool TaxCodeChecksumOk(string code)
    {
        int[] weights = { 31, 29, 23, 19, 17, 13, 7, 5, 3 };
        var sum = weights.Select((w, i) => w * (code[i] - '0')).Sum();
        return 10 - sum % 11 == code[9] - '0';
    }

    private static void CheckRepeatedRows(DocProfile profile, IReadOnlyList<RowValue> rows, List<Issue> issues)
    {
        var columns = profile.Table!.Columns.Where(c => c.Type != "integer").Select(c => c.Name).ToList();
        var seen = new Dictionary<string, int>();
        for (var r = 0; r < rows.Count; r++)
        {
            var key = string.Join('|', columns.Select(c => TextNorm.Compact(rows[r].Get(c))));
            if (key.Trim('|').Length == 0) continue;
            if (seen.TryGetValue(key, out var first))
                issues.Add(new Issue { Code = "duplicate.row", Row = r, Message = $"Dòng {r + 1} giống hệt dòng {first + 1}." });
            else seen[key] = r;
        }
    }

    private static void CheckRule(RuleDef rule, DocProfile profile, IReadOnlyList<FieldValue> fields, IReadOnlyList<RowValue> rows, List<Issue> issues)
    {
        decimal? F(string? name) => ValueParser.ToDecimal(fields.FirstOrDefault(f => f.Name == name)?.Value);
        string FieldLabel(string? name) => profile.Fields.FirstOrDefault(f => f.Name == name)?.Label ?? name ?? "";
        string ColumnLabel(string? name) => profile.Table?.Columns.FirstOrDefault(c => c.Name == name)?.Label ?? name ?? "";

        switch (rule.Kind)
        {
            case "rowProduct":
            case "rowDifference":
                for (var r = 0; r < rows.Count; r++)
                {
                    decimal? a = ValueParser.ToDecimal(rows[r].Get(rule.A!)), b = ValueParser.ToDecimal(rows[r].Get(rule.B!)), actual = ValueParser.ToDecimal(rows[r].Get(rule.Result!));
                    if (a is null || b is null || actual is null) continue;
                    var expected = rule.Kind == "rowProduct" ? a.Value * b.Value : a.Value - b.Value;
                    if (Math.Abs(expected - actual.Value) <= (rule.Tolerance ?? 1)) continue;
                    var sign = rule.Kind == "rowProduct" ? "×" : "−";
                    issues.Add(new Issue
                    {
                        Severity = "error", Code = "arithmetic.row", Row = r, Field = rule.Result, Suggestion = ValueParser.Format(expected),
                        Message = $"Dòng {r + 1}: {ColumnLabel(rule.A)} {sign} {ColumnLabel(rule.B)} = {Show(expected)}, nhưng {ColumnLabel(rule.Result)} là {Show(actual.Value)}."
                    });
                }
                break;
            case "columnSum":
                var cells = rows.Select(r => ValueParser.ToDecimal(r.Get(rule.Column!))).ToList();
                if (F(rule.Field) is { } total && cells.Count > 0 && cells.All(c => c is not null))
                    Compare(cells.Sum(c => c!.Value), total, rule.Field!, $"Tổng cột {ColumnLabel(rule.Column)}", rule.Tolerance ?? 1);
                break;
            case "fieldSum":
                if (F(rule.A) is { } x && F(rule.B) is { } y && F(rule.Result) is { } z)
                    Compare(x + y, z, rule.Result!, $"{FieldLabel(rule.A)} + {FieldLabel(rule.B)}", rule.Tolerance ?? 1);
                break;
            case "percentOf":
                if (F(rule.A) is { } whole && F(rule.Percent) is { } percent && F(rule.Result) is { } part)
                    Compare(Math.Round(whole * percent / 100), part, rule.Result!, $"{FieldLabel(rule.A)} × {Show(percent)}%", rule.Tolerance ?? 5);
                break;
            case "dateOrder":
                var from = fields.FirstOrDefault(f => f.Name == rule.A)?.Value;
                var to = fields.FirstOrDefault(f => f.Name == rule.B)?.Value;
                if (from is not null && to is not null && string.CompareOrdinal(from, to) > 0)
                    issues.Add(new Issue { Severity = "error", Code = "date.order", Field = rule.B, Message = $"{FieldLabel(rule.B)} sớm hơn {FieldLabel(rule.A)}." });
                break;
        }

        void Compare(decimal expected, decimal actual, string field, string what, decimal tolerance)
        {
            if (Math.Abs(expected - actual) <= tolerance) return;
            issues.Add(new Issue
            {
                Severity = "error", Code = "arithmetic.total", Field = field, Suggestion = ValueParser.Format(expected),
                Message = $"{what} = {Show(expected)}, nhưng {FieldLabel(field)} là {Show(actual)}."
            });
        }
    }

    private static string Show(decimal d) => d.ToString("#,##0.######", Vi);

    private static CultureInfo MakeCulture()
    {
        var c = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        c.NumberFormat.NumberGroupSeparator = ".";
        c.NumberFormat.NumberDecimalSeparator = ",";
        return c;
    }
}
