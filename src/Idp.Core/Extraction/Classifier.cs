using Idp.Core.Model;
using Idp.Core.Text;

namespace Idp.Core.Extraction;

public sealed record Classification(DocProfile Profile, double Confidence);

/// <summary>Weighted keyword classifier. Easy to explain and needs no training data.</summary>
public static class Classifier
{
    public static Classification Classify(IReadOnlyList<TextLine> lines, ProfileCatalog catalog)
    {
        var texts = lines.Select(l => TextNorm.Compact(l.Text)).ToList();
        var scores = catalog.All.Select(p =>
        {
            double score = 0;
            foreach (var (phrase, weight) in p.WeightedKeywords())
            {
                var key = TextNorm.Compact(phrase);
                if (texts.Any(t => t.Contains(key, StringComparison.Ordinal))
                    || (key.Length >= 8 && texts.Any(t => TextNorm.Similarity(t[..Math.Min(t.Length, key.Length + 1)], key) >= 0.8)))
                    score += weight;
            }
            return (Profile: p, Score: score);
        }).OrderByDescending(s => s.Score).ToList();

        var best = scores[0];
        var second = scores.Count > 1 ? scores[1].Score : 0;
        // Confidence combines how much evidence there is with how clearly it beats the runner-up.
        var evidence = Math.Min(1, best.Score / 4);
        var margin = best.Score <= 0 ? 0 : (best.Score - second) / best.Score;
        return new Classification(best.Profile, Math.Round(evidence * (0.5 + 0.5 * margin), 2));
    }
}
