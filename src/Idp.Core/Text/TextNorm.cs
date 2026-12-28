using System.Globalization;
using System.Text;

namespace Idp.Core.Text;

/// <summary>Accent-insensitive text comparison. OCR often loses Vietnamese diacritics, so labels are matched without them.</summary>
public static class TextNorm
{
    public static string Compact(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.ToLowerInvariant().Replace('đ', 'd').Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>1 for identical strings, 0 for unrelated ones. Strings of three characters or fewer must match exactly.</summary>
    public static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 1;
        var max = Math.Max(a.Length, b.Length);
        return max <= 3 ? 0 : 1 - (double)Levenshtein(a, b) / max;
    }

    public static int Levenshtein(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    public static string[] SplitWords(string s) => s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}
