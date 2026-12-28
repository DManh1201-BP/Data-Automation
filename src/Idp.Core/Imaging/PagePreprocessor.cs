using Idp.Core.Model;

namespace Idp.Core.Imaging;

public sealed record PreparedPage(GrayImage Straight, GrayImage Clean, double SkewDegrees, List<RuleLine> Horizontal, List<RuleLine> Vertical);

/// <summary>
/// Straightens a scanned page, finds the ruling lines of tables and erases them.
/// Tesseract reads bordered tables badly, and the erased lines are also what tells us where the cells are.
/// </summary>
public static class PagePreprocessor
{
    public static PreparedPage Prepare(GrayImage page)
    {
        // The rest of the pipeline is tuned for A4 at roughly 200 dpi.
        if (page.Width > 2400) page = page.Scale(1900.0 / page.Width);
        else if (page.Width < 1000) page = page.Scale(1600.0 / page.Width);

        var ink = Binarize(page);
        var angle = FindSkew(ink, page.Width, page.Height);
        if (Math.Abs(angle) >= 0.1)
        {
            page = Rotate(page, angle);
            ink = Binarize(page);
        }
        var (h, v) = FindRules(ink, page.Width, page.Height);
        return new PreparedPage(page, Erase(page, h, v), angle, h, v);
    }

    /// <summary>Local mean threshold on an integral image, so shadows do not turn into ink.</summary>
    public static bool[] Binarize(GrayImage g, double ratio = 0.82)
    {
        int w = g.Width, h = g.Height, r = (Math.Max(15, w / 40) | 1) / 2;
        var integral = new long[(w + 1) * (h + 1)];
        for (var y = 0; y < h; y++)
        {
            long row = 0;
            for (var x = 0; x < w; x++)
            {
                row += g.Pixels[y * w + x];
                integral[(y + 1) * (w + 1) + x + 1] = integral[y * (w + 1) + x + 1] + row;
            }
        }
        var ink = new bool[w * h];
        for (var y = 0; y < h; y++)
        {
            int y0 = Math.Max(0, y - r), y1 = Math.Min(h, y + r + 1);
            for (var x = 0; x < w; x++)
            {
                int x0 = Math.Max(0, x - r), x1 = Math.Min(w, x + r + 1);
                var sum = integral[y1 * (w + 1) + x1] - integral[y0 * (w + 1) + x1] - integral[y1 * (w + 1) + x0] + integral[y0 * (w + 1) + x0];
                ink[y * w + x] = (double)g.Pixels[y * w + x] * ((y1 - y0) * (x1 - x0)) < sum * ratio;
            }
        }
        return ink;
    }

    /// <summary>Tries small angles and keeps the one whose horizontal projection has the sharpest text lines.</summary>
    public static double FindSkew(bool[] ink, int w, int h)
    {
        var xs = new List<int>();
        var ys = new List<int>();
        for (var y = 0; y < h; y += 2)
            for (var x = 0; x < w; x += 2)
                if (ink[y * w + x]) { xs.Add(x / 2); ys.Add(y / 2); }
        if (xs.Count < 200) return 0;
        var step = xs.Count > 60000 ? xs.Count / 60000 + 1 : 1;

        double Score(double degrees)
        {
            var tan = Math.Tan(degrees * Math.PI / 180);
            var offset = (int)Math.Ceiling(Math.Abs(tan) * w) + 2;
            var bins = new int[h + 2 * offset];
            for (var i = 0; i < xs.Count; i += step) bins[(int)Math.Floor(ys[i] - xs[i] * tan) + offset]++;
            double s = 0;
            for (var i = 1; i < bins.Length; i++) { double d = bins[i] - bins[i - 1]; s += d * d; }
            return s;
        }

        double Best(double from, double to, double by)
        {
            double best = 0, bestScore = -1;
            for (var i = 0; from + i * by <= to + 1e-9; i++)
            {
                var a = from + i * by;
                var s = Score(a);
                if (s > bestScore) { bestScore = s; best = a; }
            }
            return best;
        }
        var coarse = Best(-4, 4, 0.25);
        return Best(coarse - 0.25, coarse + 0.25, 0.05);
    }

    public static GrayImage Rotate(GrayImage g, double degrees)
    {
        double a = degrees * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a), cx = g.Width / 2.0, cy = g.Height / 2.0;
        var background = g.Percentile(0.9);
        var res = new GrayImage(g.Width, g.Height);
        for (var y = 0; y < g.Height; y++)
            for (var x = 0; x < g.Width; x++)
                res[x, y] = g.Sample(cos * (x - cx) - sin * (y - cy) + cx, sin * (x - cx) + cos * (y - cy) + cy, background);
        return res;
    }

    public static (List<RuleLine> Horizontal, List<RuleLine> Vertical) FindRules(bool[] ink, int w, int h)
    {
        var horizontal = Lines(h, w, (line, pos) => ink[line * w + pos], w / 4, 3);
        var vertical = new List<RuleLine>();
        if (horizontal.Count >= 2)
        {
            int top = horizontal[0].Start, bottom = horizontal[^1].End, height = bottom - top + 1;
            vertical = Lines(w, height, (line, pos) => ink[(top + pos) * w + line], (int)((bottom - top) * 0.5), 4)
                .Select(l => l with { From = l.From + top, To = l.To + top }).ToList();
        }
        return (horizontal, vertical);
    }

    /// <summary>Finds long straight runs of ink; small gaps are tolerated because scans break thin lines.</summary>
    private static List<RuleLine> Lines(int lineCount, int length, Func<int, int, bool> ink, int minLength, int join)
    {
        const int maxGap = 4;
        var result = new List<RuleLine>();
        if (minLength < 20) return result;
        for (var line = 0; line < lineCount; line++)
        {
            int start = -1, last = -1, count = 0, from = int.MaxValue, to = -1;
            for (var pos = 0; pos <= length; pos++)
            {
                var isInk = pos < length && ink(line, pos);
                if (start >= 0 && (pos == length || (isInk && pos - last > maxGap)))
                {
                    var span = last - start + 1;
                    if (span >= minLength && count >= 0.7 * span) { from = Math.Min(from, start); to = Math.Max(to, last); }
                    start = -1;
                }
                if (!isInk) continue;
                if (start < 0) { start = pos; count = 0; }
                last = pos;
                count++;
            }
            if (to < 0) continue;
            if (result.Count > 0 && line - result[^1].End <= join)
            {
                var p = result[^1];
                result[^1] = new RuleLine(p.Start, line, Math.Min(p.From, from), Math.Max(p.To, to));
            }
            else result.Add(new RuleLine(line, line, from, to));
        }
        return result;
    }

    private static GrayImage Erase(GrayImage g, List<RuleLine> horizontal, List<RuleLine> vertical)
    {
        var res = new GrayImage(g.Width, g.Height, (byte[])g.Pixels.Clone());
        var background = g.Percentile(0.85);
        void Fill(int x0, int y0, int x1, int y1)
        {
            for (var y = Math.Max(0, y0); y <= Math.Min(g.Height - 1, y1); y++)
                for (var x = Math.Max(0, x0); x <= Math.Min(g.Width - 1, x1); x++) res[x, y] = background;
        }
        foreach (var l in horizontal) Fill(l.From - 3, l.Start - 2, l.To + 3, l.End + 2);
        foreach (var l in vertical) Fill(l.Start - 2, l.From - 3, l.End + 2, l.To + 3);
        return res;
    }
}
