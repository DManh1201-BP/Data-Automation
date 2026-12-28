using Idp.Core.Model;
using Idp.Core.Text;

namespace Idp.Core.Extraction;

public sealed record Band(int From, int To);

public sealed class RawRow
{
    public Dictionary<string, List<Word>> Cells { get; } = new();
    public Dictionary<string, Band> Columns { get; init; } = new();
    public Band Y { get; init; } = new(0, 0);
}

public sealed record RawTable(List<RawRow> Rows, double Top, double Bottom);

/// <summary>
/// Locates the line-item table. With ruling lines the cells are known exactly;
/// without them the header row and the white space between columns are used.
/// </summary>
public static class TableExtractor
{
    public static RawTable? Find(PageLayout page, IReadOnlyList<TextLine> lines, DocProfile profile)
    {
        if (profile.Table is null) return null;
        if (page.Horizontal.Count >= 3 && page.Vertical.Count >= 3)
        {
            var ruled = FromRules(page, profile.Table.Columns);
            if (ruled is not null) return ruled;
        }
        return FromWhitespace(lines, profile);
    }

    private static RawTable? FromRules(PageLayout page, List<FieldDef> columns)
    {
        var xs = page.Vertical.Select(v => v.Middle).ToList();
        var ys = page.Horizontal.Select(h => h.Middle).ToList();
        List<Word> Cell(int r, int c) => page.Words
            .Where(w => w.CenterY > ys[r] && w.CenterY < ys[r + 1] && w.CenterX > xs[c] && w.CenterX < xs[c + 1]).ToList();

        var candidates = new List<(double Score, int Column, FieldDef Def)>();
        for (var c = 0; c < xs.Count - 1; c++)
        {
            var header = TextNorm.Compact(ReadingOrder(Cell(0, c)));
            foreach (var def in columns)
                candidates.Add((def.Aliases.Max(a => TextNorm.Similarity(header, TextNorm.Compact(a))), c, def));
        }
        var map = new Dictionary<int, FieldDef>();
        foreach (var (score, c, def) in candidates.OrderByDescending(x => x.Score))
            if (score >= 0.6 && !map.ContainsKey(c) && !map.Values.Contains(def)) map[c] = def;
        if (map.Count < 2) return null;

        var bands = map.ToDictionary(m => m.Value.Name, m => new Band(xs[m.Key], xs[m.Key + 1]));
        var rows = new List<RawRow>();
        for (var r = 1; r < ys.Count - 1; r++)
        {
            var row = new RawRow { Columns = bands, Y = new Band(ys[r], ys[r + 1]) };
            foreach (var (c, def) in map) row.Cells[def.Name] = Cell(r, c);
            rows.Add(row);
        }
        return new RawTable(rows, ys[0], ys[^1]);
    }

    private static RawTable? FromWhitespace(IReadOnlyList<TextLine> lines, DocProfile profile)
    {
        var columns = profile.Table!.Columns;
        var headerIndex = -1;
        var header = new Dictionary<string, (int From, int To)>();
        for (var i = 0; i < lines.Count; i++)
        {
            var found = MatchHeader(lines[i], columns);
            if (found.Count >= 3 && found.Count > header.Count) { header = found; headerIndex = i; }
        }
        if (headerIndex < 0) return null;

        var body = CollectBody(lines, headerIndex, profile);
        if (body.Count == 0) return null;
        var order = header.OrderBy(h => h.Value.From).Select(h => (Name: h.Key, h.Value.From, h.Value.To)).ToList();
        SplitUnnamedNumberColumn(body, columns, order);

        var edges = FindColumnEdges(lines[headerIndex], body, order);
        var bands = order.Select((o, c) => (o.Name, Band: new Band(edges[c], edges[c + 1]))).ToDictionary(o => o.Name, o => o.Band);
        var rows = new List<RawRow>();
        foreach (var line in body)
        {
            var row = new RawRow
            {
                Columns = bands,
                Y = new Band((int)(line.CenterY - line.Height * 0.9), (int)(line.CenterY + line.Height * 0.9))
            };
            foreach (var (name, band) in bands)
                row.Cells[name] = line.Words.Where(w => w.CenterX >= band.From && w.CenterX < band.To).ToList();
            var hasNumber = columns.Any(c => c.Type is "money" or "number" && row.Cells.TryGetValue(c.Name, out var ws)
                                             && ValueParser.Parse(ReadingOrder(ws), c.Type) is not null);
            if (!hasNumber && rows.Count > 0)
            {
                // A wrapped description: append it to the row above.
                foreach (var (name, ws) in row.Cells) rows[^1].Cells[name].AddRange(ws);
                continue;
            }
            rows.Add(row);
        }
        return new RawTable(rows, lines[headerIndex].CenterY - 1, body[^1].CenterY + 1);
    }

    private static Dictionary<string, (int From, int To)> MatchHeader(TextLine line, List<FieldDef> columns)
    {
        var words = line.Words;
        var candidates = new List<(double Score, int Start, int Count, string Name)>();
        for (var i = 0; i < words.Count; i++)
            for (var n = 1; n <= 5 && i + n <= words.Count; n++)
            {
                var text = TextNorm.Compact(string.Concat(words.Skip(i).Take(n).Select(w => w.Text)));
                foreach (var def in columns)
                    foreach (var alias in def.Aliases)
                    {
                        var s = TextNorm.Similarity(text, TextNorm.Compact(alias));
                        if (s >= 0.7) candidates.Add((s + text.Length * 0.001, i, n, def.Name));
                    }
            }
        var used = new HashSet<int>();
        var found = new Dictionary<string, (int, int)>();
        foreach (var (_, start, count, name) in candidates.OrderByDescending(c => c.Score))
        {
            var span = Enumerable.Range(start, count).ToList();
            if (found.ContainsKey(name) || span.Any(used.Contains)) continue;
            used.UnionWith(span);
            found[name] = (words[start].X, words[start + count - 1].Right);
        }
        return found;
    }

    private static List<TextLine> CollectBody(IReadOnlyList<TextLine> lines, int headerIndex, DocProfile profile)
    {
        var body = new List<TextLine>();
        var previous = lines[headerIndex];
        double? pitch = null;
        foreach (var line in lines.Skip(headerIndex + 1))
        {
            var gap = line.CenterY - previous.CenterY;
            if (gap > (pitch is { } p ? 1.7 * p : 5 * previous.Height)) break;
            if (line.Text.Contains(':') && profile.Fields.SelectMany(f => f.Aliases).Any(a => LabelMatcher.Match(line, a).Score >= LabelMatcher.Threshold)) break;
            body.Add(line);
            if (body.Count >= 2 && (pitch is null || gap < 1.3 * pitch)) pitch = Math.Max(pitch ?? 0, gap);
            previous = line;
        }
        return body;
    }

    /// <summary>
    /// When the "STT" heading was not readable, row numbers would end up in the description.
    /// If most rows start with a short token followed by a wide gap, treat it as the number column.
    /// </summary>
    private static void SplitUnnamedNumberColumn(List<TextLine> body, List<FieldDef> columns, List<(string Name, int From, int To)> order)
    {
        var number = columns.FirstOrDefault(c => c.Type == "integer");
        if (number is null || order.Any(o => o.Name == number.Name)) return;
        var starts = body.Where(l => l.Words.Count > 2 && l.Words[0].Text.Length <= 2
                                     && l.Words[1].X - l.Words[0].Right > 1.2 * l.Height).ToList();
        if (starts.Count * 2 < body.Count) return;
        var from = starts.Min(l => l.Words[0].X);
        var to = starts.Max(l => l.Words[0].Right);
        if (to < order[0].To) order.Insert(0, (number.Name, from, to));
    }

    /// <summary>Between two neighbouring headings, cuts at the middle of the widest strip crossed by the fewest words.</summary>
    private static List<int> FindColumnEdges(TextLine header, List<TextLine> body, List<(string Name, int From, int To)> order)
    {
        var words = body.Append(header).SelectMany(l => l.Words).ToList();
        var width = words.Max(w => w.Right) + 5;
        var coverage = new int[width + 1];
        foreach (var w in words)
            for (var x = Math.Max(0, w.X); x < Math.Min(width, w.Right); x++) coverage[x]++;

        var edges = new List<int> { 0 };
        for (var i = 0; i < order.Count - 1; i++)
        {
            int low = (order[i].From + order[i].To) / 2, high = Math.Max(low + 1, (order[i + 1].From + order[i + 1].To) / 2);
            high = Math.Min(high, width);
            low = Math.Min(low, high - 1);
            var minimum = coverage[low..(high + 1)].Min();
            int bestLength = 0, bestMiddle = low;
            for (var x = low; x <= high; x++)
            {
                if (coverage[x] != minimum) continue;
                var start = x;
                while (x <= high && coverage[x] == minimum) x++;
                if (x - start > bestLength) { bestLength = x - start; bestMiddle = (start + x) / 2; }
            }
            edges.Add(bestMiddle);
        }
        edges.Add(width);
        return edges;
    }

    public static string ReadingOrder(IEnumerable<Word> words) => string.Join(' ', LineBuilder.Build(words).Select(l => l.Text));
}
