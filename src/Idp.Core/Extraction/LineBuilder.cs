using Idp.Core.Model;

namespace Idp.Core.Extraction;

public static class LineBuilder
{
    /// <summary>Groups words into text lines by vertical position, tolerating slightly uneven baselines.</summary>
    public static List<TextLine> Build(IEnumerable<Word> words, int page = 1)
    {
        var lines = new List<TextLine>();
        foreach (var w in words.OrderBy(w => w.CenterY))
        {
            TextLine? target = null;
            for (var i = lines.Count - 1; i >= Math.Max(0, lines.Count - 4); i--)
                if (Math.Abs(w.CenterY - lines[i].CenterY) < 0.6 * lines[i].Height) { target = lines[i]; break; }
            if (target is null)
            {
                target = new TextLine { CenterY = w.CenterY, Height = Math.Max(w.H, 10), Page = page };
                target.Words.Add(w);
                lines.Add(target);
                continue;
            }
            target.Words.Add(w);
            var heights = target.Words.Select(x => x.H).OrderBy(x => x).ToList();
            target.Height = Math.Max(10, heights[heights.Count / 2]);
            target.CenterY = target.Words.Average(x => x.CenterY);
        }
        foreach (var l in lines) l.Words.Sort((a, b) => a.X.CompareTo(b.X));
        return lines.OrderBy(l => l.CenterY).ToList();
    }
}
