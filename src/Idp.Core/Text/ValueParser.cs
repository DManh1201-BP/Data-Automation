using System.Globalization;
using System.Text.RegularExpressions;

namespace Idp.Core.Text;

/// <summary>Turns text as printed on a Vietnamese document into a canonical value, or null when it cannot be read.</summary>
public static class ValueParser
{
    private static readonly string[] Months = { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" };
    private static readonly char[] Edge = { ' ', ':', ';', '|', '_' };

    public static string? Parse(string? raw, string type)
    {
        if (raw is null) return null;
        var s = raw.Trim(Edge);
        if (s.Length == 0) return null;
        switch (type)
        {
            case "money":
            case "number":
            case "percent":
                return Number(s) is { } n ? Format(n) : null;
            case "integer":
                return Number(s) is { } i && i == Math.Truncate(i) ? Format(i) : null;
            case "date":
                return Date(s);
            case "taxCode":
            case "idNumber":
            case "phone":
                var digits = Regex.Replace(s.Replace('O', '0').Replace('o', '0').Replace('l', '1').Replace('I', '1'), @"\D", "");
                return digits.Length == 0 ? null : digits;
            case "code":
                var first = TextNorm.SplitWords(s).FirstOrDefault() ?? "";
                first = Regex.Replace(first, @"^[^0-9A-Za-zĐđ]+|[^0-9A-Za-zĐđ]+$", "");
                return first.Length == 0 ? null : first;
            default:
                return s;
        }
    }

    public static string Format(decimal d) => d.ToString("0.############", CultureInfo.InvariantCulture);

    /// <summary>For values sent by the user interface, which are already canonical unless the user typed something unreadable.</summary>
    public static string ParseInput(string text, string type)
    {
        if (type is "text" or "keyword" or "code") return text;
        if (type is "money" or "number" or "integer" or "percent" && Regex.IsMatch(text, @"^-?\d+(\.\d+)?$") && ToDecimal(text) is { } n) return Format(n);
        return Parse(text, type) ?? text;
    }

    /// <summary>Reads a canonical value produced by <see cref="Parse"/>.</summary>
    public static decimal? ToDecimal(string? canonical) =>
        decimal.TryParse(canonical, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    /// <summary>Handles 1.250.000 / 1,250,000 / 1.250,5 / (500) / ~500 and the usual O-0, l-1 confusions next to digits.</summary>
    public static decimal? Number(string s)
    {
        s = Regex.Replace(s, @"(?<=[\d.,])[oO]|[oO](?=[\d.,])", "0");
        s = Regex.Replace(s, @"(?<=[\d.,])[lI|]|[lI|](?=[\d.,])", "1");
        var negative = Regex.IsMatch(s, @"^[^\d]*[-–—−~(]\s*\d");
        var m = Regex.Match(s, @"\d[\d.,\s]*");
        if (!m.Success) return null;
        var d = Regex.Replace(m.Value, @"\s", "").Trim('.', ',');
        if (d.Contains('.') && d.Contains(','))
        {
            var cut = Math.Max(d.LastIndexOf('.'), d.LastIndexOf(','));
            var whole = d[..cut].Replace(".", "").Replace(",", "");
            var tail = d[(cut + 1)..];
            d = tail.Length == 3 ? whole + tail : whole + "." + tail;
        }
        else
        {
            var parts = d.Split('.', ',');
            if (parts.Length > 1)
            {
                if (parts[0] != "0" && parts.Skip(1).All(p => p.Length == 3)) d = string.Concat(parts);
                else d = parts.Length == 2 ? parts[0] + "." + parts[1] : string.Concat(parts);
            }
        }
        if (!decimal.TryParse(d, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v)) return null;
        return negative ? -v : v;
    }

    public static string? Date(string s)
    {
        var iso = Regex.Match(s, @"^\s*(\d{4})-(\d{2})-(\d{2})\s*$");
        if (iso.Success) return Iso(iso.Groups[3].Value, iso.Groups[2].Value, iso.Groups[1].Value);
        var m = Regex.Match(s, @"(\d{1,2})\s*[/.\-]\s*(\d{1,2})\s*[/.\-]\s*(\d{4})");
        if (!m.Success)
        {
            // "26 DEC 2026", "17 FEBRUARY 2024"
            var e = Regex.Match(s, @"(\d{1,2})[\s\-]+([A-Za-z]{3,9})\.?[\s\-,]+(\d{4})");
            var month = e.Success ? Array.IndexOf(Months, e.Groups[2].Value[..3].ToLowerInvariant()) + 1 : 0;
            if (month > 0) return Iso(e.Groups[1].Value, month.ToString(CultureInfo.InvariantCulture), e.Groups[3].Value);
        }
        // "Ngày 13 tháng 10 năm 2026" with accents and spaces removed
        if (!m.Success) m = Regex.Match(TextNorm.Compact(s), @"(\d{1,2})thang(\d{1,2})n[a-z]{1,3}(\d{4})");
        return m.Success ? Iso(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value) : null;
    }

    private static string? Iso(string day, string month, string year)
    {
        int d = int.Parse(day), m = int.Parse(month), y = int.Parse(year);
        if (y is < 1900 or > 2100 || m is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(y, m)) return null;
        return $"{y:0000}-{m:00}-{d:00}";
    }
}
