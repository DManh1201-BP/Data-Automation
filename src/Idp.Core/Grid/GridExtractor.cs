using System.Text.RegularExpressions;
using Idp.Core.Excel;
using Idp.Core.Extraction;
using Idp.Core.Model;
using Idp.Core.Text;

namespace Idp.Core.Grid;

/// <summary>
/// Extracts a document from cells. The cells are exact, so nothing has to be guessed about columns;
/// the difficulty is finding the right sheet in a workbook that also holds old, hidden or helper sheets.
/// </summary>
public static class GridExtractor
{
    private sealed record Header(int Row, Dictionary<int, FieldDef> Columns);

    public static ExtractionResult Extract(IReadOnlyList<GridSheet> book, ProfileCatalog catalog, string? forcedType)
    {
        var filled = book.Where(s => s.Cells.Count > 0).ToList();
        if (filled.Count == 0) throw new InvalidDataException("File không có dữ liệu.");
        var candidates = filled.Any(s => !s.Hidden) ? filled.Where(s => !s.Hidden).ToList() : filled;
        var profiles = catalog.Find(forcedType) is { } forced ? new[] { forced } : catalog.All.ToArray();

        (GridSheet Sheet, DocProfile Profile, double Score)? best = null;
        foreach (var sheet in candidates)
        {
            var lines = ToLines(sheet, null, null);
            foreach (var profile in profiles)
            {
                var score = Score(sheet, lines, profile);
                if (best is null || score > best.Value.Score) best = (sheet, profile, score);
            }
        }
        return Read(best!.Value.Sheet, best.Value.Profile, book, forcedType is null ? Math.Min(1, Math.Round(best.Value.Score / 12, 2)) : 1);
    }

    private static double Score(GridSheet sheet, List<TextLine> lines, DocProfile profile)
    {
        var texts = lines.Select(l => TextNorm.Compact(l.Text)).ToList();
        double score = 0;
        foreach (var (phrase, weight) in profile.WeightedKeywords())
            if (texts.Any(t => t.Contains(TextNorm.Compact(phrase), StringComparison.Ordinal))) score += weight;
        if (FindHeader(sheet, profile) is { } header)
        {
            score += 2 * header.Columns.Count;
            if (Body(sheet, profile, header).Rows.Count == 0) score -= 6; // a heading without lines is an empty form
        }
        if (profile.Sheets.Any(s => string.Equals(s.Trim(), sheet.Name.Trim(), StringComparison.OrdinalIgnoreCase))) score += 20;
        return score;
    }

    private static ExtractionResult Read(GridSheet sheet, DocProfile profile, IReadOnlyList<GridSheet> book, double confidence)
    {
        var header = FindHeader(sheet, profile);
        var body = header is null ? default : Body(sheet, profile, header);
        // Unused numbered lines only push the useful part out of sight.
        var used = header is null ? null : body.Rows.Select(r => r.Values.First().Row).ToHashSet();
        var visible = header is null ? sheet : sheet with { Cells = sheet.Cells.Where(c => c.Row <= header.Row || c.Row > body.Last || used!.Contains(c.Row) || body.Total?.Values.First().Row == c.Row).ToList() };
        var picture = GridLayout.Arrange(visible, out var boxes);
        var page = new PageLayout { Number = 1, Width = picture.Width, Height = picture.Height, Grid = sheet };
        var result = new ExtractionResult { TypeId = profile.Id, TypeConfidence = confidence, Picture = picture, RawText = string.Join('\n', sheet.Cells.GroupBy(c => c.Row).Select(r => string.Join('\t', r.Select(c => c.Text)))) };

        var totals = new Dictionary<string, FieldValue>();
        var free = sheet;
        if (header is not null)
        {
            var (rows, total, last) = body;
            foreach (var cells in rows) result.Rows.Add(ToRow(cells, header, profile, boxes));
            if (total is not null) foreach (var (name, cell) in ToRow(total, header, profile, boxes).Cells) totals[name] = cell;
            free = sheet with { Cells = sheet.Cells.Where(c => c.Row < header.Row || c.Row > last).ToList() };
        }
        DocumentExtractor.ReadFields(profile, ToLines(free, boxes, page), new[] { page }, totals, result);
        // In a worksheet the total often stands under its column without a label of its own.
        foreach (var rule in profile.Rules.Where(r => r.Kind == "columnSum" && r.Column is not null))
        {
            var target = result.Fields.FirstOrDefault(f => f.Name == rule.Field);
            if (target is { Value: null } && totals.TryGetValue(rule.Column!, out var total)) (target.Value, target.Box) = (total.Value, total.Box);
        }
        foreach (var f in result.Fields.Where(f => f.Value is not null)) { f.Source = "sheet"; f.Confidence = 1; }
        Complete(result, profile, book);
        return result;
    }

    // ------------------------------------------------------------------ table

    private static Header? FindHeader(GridSheet sheet, DocProfile profile)
    {
        if (profile.Table is null) return null;
        Header? best = null;
        var named = profile.Table.Columns.Where(c => c.Aliases.Count > 0).ToList();
        foreach (var row in sheet.Cells.Where(c => c.Row <= 200).GroupBy(c => c.Row).OrderBy(g => g.Key))
        {
            var matches = row.SelectMany(c => named.Select(d => (Cell: c, Def: d, Score: d.Aliases.Max(a => TextNorm.Similarity(TextNorm.Compact(c.Text), TextNorm.Compact(a))))))
                .Where(m => m.Score >= 0.8).OrderByDescending(m => m.Score);
            var columns = new Dictionary<int, FieldDef>();
            foreach (var m in matches)
                if (!columns.ContainsKey(m.Cell.Column) && !columns.Values.Contains(m.Def)) columns[m.Cell.Column] = m.Def;
            if (columns.Count >= Math.Min(3, named.Count) && (best is null || columns.Count > best.Columns.Count)) best = new Header(row.Key, columns);
        }
        return best;
    }

    private static (List<Dictionary<int, GridCell>> Rows, Dictionary<int, GridCell>? Total, int Last) Body(GridSheet sheet, DocProfile profile, Header header)
    {
        var rows = new List<Dictionary<int, GridCell>>();
        var last = header.Row;
        var keys = header.Columns.Where(c => c.Value.Required && c.Value.Type is "text" or "code").Select(c => c.Key).ToList();
        foreach (var group in sheet.Cells.Where(c => c.Row > header.Row).GroupBy(c => c.Row).OrderBy(g => g.Key))
        {
            var cells = group.ToDictionary(c => c.Column);
            var caption = group.Select(c => TextNorm.Compact(c.Text)).FirstOrDefault(t => t is "total" or "tong" or "cong" or "grandtotal" || t.StartsWith("tongcong") || t.StartsWith("tongtien"));
            if (caption is not null) return (rows, cells, group.Key);
            // Forms carry many numbered but unused lines; a line counts only when it names an item.
            var used = keys.Count > 0
                ? keys.Any(k => cells.TryGetValue(k, out var c) && c.Text is not ("0" or "-" or "") && c.Canonical != "0")
                : header.Columns.Keys.Count(k => cells.TryGetValue(k, out var c) && c.Canonical != "0") >= 2;
            var numbers = header.Columns.Where(c => c.Value.IsNumeric && c.Value.Type != "integer").Select(c => cells.GetValueOrDefault(c.Key)).ToList();
            if (!used || (numbers.Count > 0 && numbers.All(n => n is null || (n.Canonical is null && ValueParser.Number(n.Text) is null)))) continue;
            rows.Add(cells);
            last = group.Key;
        }
        return (rows, null, last);
    }

    private static RowValue ToRow(Dictionary<int, GridCell> cells, Header header, DocProfile profile, Dictionary<(int, int), SourceBox> boxes)
    {
        var row = new RowValue();
        foreach (var (column, def) in header.Columns)
        {
            var cell = cells.GetValueOrDefault(column);
            var value = cell is null ? null : Exact(cell.Canonical, def.Type) ?? ValueParser.Parse(cell.Text, def.Type);
            row.Cells[def.Name] = new FieldValue
            {
                Name = def.Name, Value = value, Source = "sheet", Confidence = value is null ? 0 : 1,
                Box = cell is not null && boxes.TryGetValue((cell.Row, cell.Column), out var b) ? b : null
            };
        }
        return row;
    }

    /// <summary>A stored number or date is used as it is when the field expects one.</summary>
    public static string? Exact(string? canonical, string type)
    {
        if (canonical is null) return null;
        var isDate = canonical.Length == 10 && canonical[4] == '-' && canonical[7] == '-';
        return type == "date" ? (isDate ? canonical : null)
            : !isDate && type is "money" or "number" or "percent" ? canonical
            : !isDate && type == "integer" && !canonical.Contains('.') ? canonical : null;
    }

    // ---------------------------------------------------------- other columns

    private static void Complete(ExtractionResult result, DocProfile profile, IReadOnlyList<GridSheet> book)
    {
        foreach (var def in (profile.Table?.Columns ?? new List<FieldDef>()).Where(c => c.Lookup is not null || c.Derive is not null))
        {
            var table = def.Lookup is { } l ? LoadLookup(l, book) : null;
            foreach (var row in result.Rows)
            {
                string? value = null;
                if (def.Lookup is { } lookup && row.Get(lookup.Key) is { } key) value = table!.GetValueOrDefault(Shorten(key, lookup.KeyLength));
                else if (def.Derive is { } derive && row.Get(derive.From) is { } source) value = Regex.Replace(source, derive.Pattern, derive.Replace);
                row.Cells[def.Name] = new FieldValue { Name = def.Name, Value = string.IsNullOrWhiteSpace(value) ? null : value, Source = "lookup", Confidence = value is null ? 0 : 1 };
            }
        }
    }

    private static Dictionary<string, string> LoadLookup(LookupDef lookup, IReadOnlyList<GridSheet> book)
    {
        var map = new Dictionary<string, string>();
        var sheet = book.FirstOrDefault(s => string.Equals(s.Name.Trim(), lookup.Sheet.Trim(), StringComparison.OrdinalIgnoreCase));
        if (sheet is null) return map;
        int keyColumn = CellRef.ColumnNumber(lookup.KeyColumn), valueColumn = CellRef.ColumnNumber(lookup.ValueColumn);
        foreach (var row in sheet.Cells.GroupBy(c => c.Row))
        {
            var key = row.FirstOrDefault(c => c.Column == keyColumn);
            var value = row.FirstOrDefault(c => c.Column == valueColumn);
            if (key is not null && value is not null) map.TryAdd(Shorten(key.Canonical ?? key.Text, lookup.KeyLength), value.Text);
        }
        return map;
    }

    private static string Shorten(string s, int length) => length > 0 && s.Length > length ? s[..length] : s;

    // ------------------------------------------------------------------ labels

    /// <summary>Every cell is a line of its own; a label alone in its cell is joined with the next filled cell on its right.</summary>
    private static List<TextLine> ToLines(GridSheet sheet, Dictionary<(int, int), SourceBox>? boxes, PageLayout? page)
    {
        var lines = new List<TextLine>();
        foreach (var row in sheet.Cells.Where(c => c.Row <= 400).GroupBy(c => c.Row).OrderBy(g => g.Key))
        {
            var cells = row.OrderBy(c => c.Column).ToList();
            for (var i = 0; i < cells.Count; i++)
            {
                foreach (var part in cells[i].Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    lines.Add(Line(ToWord(cells[i], part, boxes, page)));
                var text = cells[i].Text.Trim();
                if (i + 1 >= cells.Count || cells[i].Canonical is not null || text.Length > 60 || (text.Contains(':') && !text.EndsWith(':'))) continue;
                var joined = Line(ToWord(cells[i], text.TrimEnd(':', ' ') + ":", boxes, page));
                joined.Words.Add(ToWord(cells[i + 1], cells[i + 1].Text.Replace('\n', ' '), boxes, page));
                lines.Add(joined);
            }
        }
        for (var i = 0; i < lines.Count; i++) lines[i].CenterY = i;
        return lines;
    }

    private static TextLine Line(Word word)
    {
        var line = new TextLine { Page = 1, Height = word.H };
        line.Words.Add(word);
        return line;
    }

    private static Word ToWord(GridCell cell, string text, Dictionary<(int, int), SourceBox>? boxes, PageLayout? page)
    {
        var b = boxes?.GetValueOrDefault((cell.Row, cell.Column));
        return b is null || page is null
            ? new Word(0, 0, 1, 1, 1, text) { Canonical = cell.Canonical }
            : new Word((int)(b.X * page.Width), (int)(b.Y * page.Height), Math.Max(1, (int)(b.W * page.Width)), Math.Max(1, (int)(b.H * page.Height)), 1, text) { Canonical = cell.Canonical };
    }
}

/// <summary>Places cells on a page for the preview. Empty rows and columns are left out so the useful part stays readable.</summary>
public static class GridLayout
{
    private const int RowHeight = 30, CharWidth = 9, Margin = 24, MaxDrawnRows = 150;

    public static GridPicture Arrange(GridSheet sheet, out Dictionary<(int, int), SourceBox> boxes)
    {
        var rows = sheet.Cells.GroupBy(c => c.Row).Where(g => g.Count(c => c.Text is not ("0" or "")) > 0).OrderBy(g => g.Key).Take(MaxDrawnRows).ToList();
        var shown = rows.SelectMany(r => r).ToList();
        var columns = shown.Select(c => c.Column).Distinct().OrderBy(c => c).ToList();
        var left = new Dictionary<int, int>();
        var widths = new Dictionary<int, int>();
        var x = Margin;
        foreach (var column in columns)
        {
            // Long texts are cut; most cells of the column should fit.
            var lengths = shown.Where(c => c.Column == column).Select(c => Math.Min(42, c.Text.Length)).OrderBy(l => l).ToList();
            widths[column] = Math.Clamp(lengths[(int)(lengths.Count * 0.85)] * CharWidth + 16, 44, 400);
            left[column] = x;
            x += widths[column];
        }
        int width = Math.Max(600, x + Margin), height = Math.Max(200, rows.Count * RowHeight + 2 * Margin);
        var cells = new List<DrawnCell>();
        boxes = new Dictionary<(int, int), SourceBox>();
        for (var r = 0; r < rows.Count; r++)
        {
            var line = rows[r].OrderBy(c => c.Column).ToList();
            for (var i = 0; i < line.Count; i++)
            {
                var c = line[i];
                int y = Margin + r * RowHeight, w = widths[c.Column];
                // A title or address runs over the empty cells on its right, as in Excel.
                if (c.Canonical is null)
                {
                    var limit = i + 1 < line.Count ? left[line[i + 1].Column] : x;
                    w = Math.Max(w, Math.Min(limit - left[c.Column], c.Text.Length * CharWidth + 16));
                }
                cells.Add(new DrawnCell(left[c.Column], y, w, RowHeight, c.Text.Replace('\n', ' '), c.Canonical is not null));
                boxes[(c.Row, c.Column)] = new SourceBox(1, Math.Round((double)left[c.Column] / width, 4), Math.Round((double)y / height, 4), Math.Round((double)w / width, 4), Math.Round((double)RowHeight / height, 4));
            }
        }
        return new GridPicture(width, height, cells);
    }
}
