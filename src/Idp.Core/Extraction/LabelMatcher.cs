using Idp.Core.Model;
using Idp.Core.Text;

namespace Idp.Core.Extraction;

public static class LabelMatcher
{
    public const double Threshold = 0.78;

    /// <summary>How well a line starts with a label, and the words that follow it.</summary>
    public static (double Score, string Value) Match(TextLine line, string alias)
    {
        var text = line.Text;
        var label = TextNorm.Compact(alias);
        var aliasWords = TextNorm.SplitWords(alias).Length;
        double best = 0;
        var value = "";
        var colon = text.IndexOf(':');
        if (colon >= 0)
        {
            var key = text[..colon];
            value = text[(colon + 1)..];
            best = TextNorm.Similarity(TextNorm.Compact(key), label);
            var keyWords = TextNorm.SplitWords(key);
            if (keyWords.Length > aliasWords)
            {
                var tail = TextNorm.Similarity(TextNorm.Compact(string.Join(' ', keyWords[^aliasWords..])), label) - 0.08;
                if (tail > best) best = tail;
            }
            return (best, value);
        }
        var words = TextNorm.SplitWords(text);
        foreach (var n in new[] { aliasWords, aliasWords - 1 })
        {
            if (n <= 0 || n >= words.Length) continue;
            var s = TextNorm.Similarity(TextNorm.Compact(string.Join(' ', words[..n])), label) - 0.05;
            if (s <= best) continue;
            best = s;
            value = string.Join(' ', words[n..]);
        }
        return (best, value);
    }
}
