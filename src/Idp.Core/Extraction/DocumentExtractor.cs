using System.Text.RegularExpressions;
using Idp.Core.Grid;
using Idp.Core.Model;
using Idp.Core.Ocr;
using Idp.Core.Text;

namespace Idp.Core.Extraction;

/// <summary>Applies a document profile to recognised pages and produces named fields and table rows.</summary>
public sealed class DocumentExtractor
{
    private readonly ProfileCatalog _catalog;
    private readonly IOcrEngine? _ocr;

    public DocumentExtractor(ProfileCatalog catalog, IOcrEngine? ocr)
    {
        _catalog = catalog;
        _ocr = ocr;
    }

    public async Task<ExtractionResult> ExtractAsync(IReadOnlyList<PageLayout> pages, string? forcedType, CancellationToken ct)
    {
        if (pages.Any(p => p.Grid is not null))
        {
            var sheets = pages.Where(p => p.Grid is not null).Select(p => p.Grid!).ToList();
            return await Task.Run(() => GridExtractor.Extract(sheets, _catalog, forcedType), ct);
        }
        var pageLines = pages.Select(p => LineBuilder.Build(p.Words, p.Number)).ToList();
        var all = pageLines.SelectMany(l => l).ToList();
        if (all.Count == 0) throw new InvalidDataException("Không tìm thấy chữ nào trong tài liệu.");

        var kind = _catalog.Find(forcedType) is { } forced ? new Classification(forced, 1) : Classifier.Classify(all, _catalog);
        var profile = kind.Profile;
        var result = new ExtractionResult { TypeId = profile.Id, TypeConfidence = kind.Confidence, RawText = string.Join('\n', all.Select(l => l.Text)) };

        var free = new List<TextLine>();
        var totals = new Dictionary<string, FieldValue>();
        for (var i = 0; i < pages.Count; i++)
        {
            var table = TableExtractor.Find(pages[i], pageLines[i], profile);
            if (table is not null) await ReadRowsAsync(pages[i], table, profile, result, totals, ct);
            free.AddRange(table is null ? pageLines[i] : pageLines[i].Where(l => l.CenterY < table.Top || l.CenterY > table.Bottom));
        }
        RepairRowNumbers(profile, result.Rows);
        ReadFields(profile, free, pages, totals, result);
        return result;
    }

    private async Task ReadRowsAsync(PageLayout page, RawTable table, DocProfile profile, ExtractionResult result,
        Dictionary<string, FieldValue> totals, CancellationToken ct)
    {
        var defs = profile.Table!.Columns.ToDictionary(c => c.Name);
        foreach (var raw in table.Rows)
        {
            var row = new RowValue();
            foreach (var (name, words) in raw.Cells)
            {
                var cell = new FieldValue
                {
                    Name = name, Source = page.IsOcr ? "ocr" : "text", Box = CellBox(page, raw, name),
                    Value = ValueParser.Parse(TableExtractor.ReadingOrder(words), defs[name].Type),
                    Confidence = words.Count == 0 ? 0 : words.Average(w => w.Confidence)
                };
                if (cell.Value is null && page.IsOcr)
                {
                    var (text, confidence) = await RereadAsync(page, raw, name, ct);
                    cell.Value = ValueParser.Parse(text, defs[name].Type);
                    cell.Confidence = cell.Value is null ? 0 : Math.Min(confidence, 0.7);
                }
                row.Cells[name] = cell;
            }

            var caption = TextNorm.Compact(string.Concat(profile.Table.Columns.Where(c => c.Type == "text").Select(c => row.Get(c.Name))));
            if (caption.StartsWith("tongcong") || caption is "tong" or "cong")
            {
                foreach (var (name, cell) in row.Cells) totals[name] = cell;
                continue;
            }
            if (row.Cells.Values.Count(c => c.Value is not null) < 2) continue;
            if (page.IsOcr) await RepairByArithmeticAsync(page, raw, row, profile, ct);
            result.Rows.Add(row);
        }
    }

    /// <summary>
    /// When quantity x price does not give the amount, reads those cells again one by one.
    /// A second reading is accepted only if it makes the arithmetic come out right.
    /// </summary>
    private async Task RepairByArithmeticAsync(PageLayout page, RawRow raw, RowValue row, DocProfile profile, CancellationToken ct)
    {
        foreach (var rule in profile.Rules.Where(r => r.Kind is "rowProduct" or "rowDifference"))
        {
            var names = new[] { rule.A!, rule.B!, rule.Result! };
            if (names.Any(n => !row.Cells.ContainsKey(n))) continue;
            var first = names.Select(n => ValueParser.ToDecimal(row.Get(n))).ToArray();
            if (Holds(rule.Kind, first)) continue;

            var second = new decimal?[3];
            for (var i = 0; i < 3; i++) second[i] = ValueParser.Number((await RereadAsync(page, raw, names[i], ct)).Text);
            // Try replacing as few cells as possible.
            foreach (var mask in Enumerable.Range(1, 7).OrderBy(m => System.Numerics.BitOperations.PopCount((uint)m)))
            {
                var mixed = Enumerable.Range(0, 3).Select(i => (mask >> i & 1) == 1 ? second[i] : first[i]).ToArray();
                if (!Holds(rule.Kind, mixed)) continue;
                for (var i = 0; i < 3; i++)
                {
                    if ((mask >> i & 1) == 0) continue;
                    var cell = row.Cells[names[i]];
                    cell.Value = ValueParser.Format(mixed[i]!.Value);
                    cell.Source = "reread";
                    cell.Confidence = 0.9;
                }
                break;
            }
        }
    }

    /// <summary>Single digits are the hardest thing for OCR. If most row numbers follow 1, 2, 3..., the rest are filled in.</summary>
    public static void RepairRowNumbers(DocProfile profile, List<RowValue> rows)
    {
        var column = profile.Table?.Columns.FirstOrDefault(c => c.Type == "integer")?.Name;
        if (column is null || rows.Count < 2) return;
        var offsets = rows.Select((r, i) => ValueParser.ToDecimal(r.Get(column)) - i).ToList();
        var common = offsets.Where(o => o is not null).GroupBy(o => o!.Value).OrderByDescending(g => g.Count()).FirstOrDefault();
        if (common is null || common.Count() * 2 < rows.Count) return;
        for (var i = 0; i < rows.Count; i++)
        {
            if (offsets[i] == common.Key || !rows[i].Cells.TryGetValue(column, out var cell)) continue;
            cell.Value = ValueParser.Format(common.Key + i);
            cell.Source = "sequence";
            cell.Confidence = 0.9;
        }
    }

    private static bool Holds(string kind, decimal?[] v) =>
        v[0] is { } a && v[1] is { } b && v[2] is { } c && Math.Abs((kind == "rowProduct" ? a * b : a - b) - c) <= 1;

    private async Task<(string Text, double Confidence)> RereadAsync(PageLayout page, RawRow raw, string column, CancellationToken ct)
    {
        if (_ocr is null || page.Clean is null) return ("", 0);
        var x = raw.Columns[column];
        var cell = page.Clean.Crop(x.From + 4, raw.Y.From + 3, x.To - 3, raw.Y.To - 2, 12);
        if (cell is null) return ("", 0);
        var words = await _ocr.ReadAsync(cell, singleLine: true, ct);
        return (string.Join(' ', words.Select(w => w.Text)), words.Count == 0 ? 0 : words.Average(w => w.Confidence));
    }

    public static void ReadFields(DocProfile profile, List<TextLine> lines, IReadOnlyList<PageLayout> pages,
        Dictionary<string, FieldValue> totals, ExtractionResult result)
    {
        var candidates = new List<(double Score, int Line, FieldDef Def, string Value)>();
        foreach (var def in profile.Fields)
            foreach (var alias in def.Aliases)
                for (var i = 0; i < lines.Count; i++)
                {
                    var (score, value) = LabelMatcher.Match(lines[i], alias);
                    // The tiny bonus prefers the more specific of two equally good labels.
                    if (score >= LabelMatcher.Threshold) candidates.Add((score + TextNorm.Compact(alias).Length * 0.0005, i, def, value));
                }
        candidates = candidates.OrderByDescending(c => c.Score).ThenBy(c => c.Line).ToList();

        var found = new Dictionary<string, FieldValue>();
        var lineOf = new Dictionary<string, int>();
        foreach (var anchored in new[] { false, true })
            foreach (var (score, i, def, text) in candidates)
            {
                if ((def.After is not null) != anchored || found.ContainsKey(def.Name)) continue;
                if (!anchored && lineOf.ContainsValue(i)) continue;
                if (anchored)
                {
                    var from = lineOf.GetValueOrDefault(def.After!, -1);
                    var to = def.Before is not null && lineOf.TryGetValue(def.Before, out var b) ? b : int.MaxValue;
                    if (i <= from || i >= to) continue;
                }
                var value = GridExtractor.Exact(lines[i].Words[^1].Canonical, def.Type) ?? ValueParser.Parse(text, def.Type);
                if (value is null || !Fits(def, value)) continue;
                found[def.Name] = Make(def, value, lines[i], Math.Min(1, score), pages);
                lineOf[def.Name] = i;
            }

        foreach (var def in profile.Fields.Where(d => !found.ContainsKey(d.Name)))
        {
            var direct = def.Pattern is null ? null : lines.Select(l => (Line: l, Match: Regex.Match(l.Text, def.Pattern))).FirstOrDefault(x => x.Match.Success).Match;
            if (direct is not null)
            {
                var line = lines.First(l => Regex.IsMatch(l.Text, def.Pattern!));
                found[def.Name] = Make(def, direct.Value, line, 1, pages);
            }
            else if (def.FreeDate)
            {
                var line = lines.FirstOrDefault(l => ValueParser.Date(l.Text) is not null);
                if (line is not null) found[def.Name] = Make(def, ValueParser.Date(line.Text)!, line, 1, pages);
            }
            else if (def.Type == "keyword" && def.Keywords is { Count: > 0 })
            {
                var best = lines.SelectMany(l => def.Keywords.Select(k => (Line: l, k.Value, Score: TextNorm.Similarity(TextNorm.Compact(l.Text), TextNorm.Compact(k.Key)))))
                    .OrderByDescending(x => x.Score).FirstOrDefault();
                if (best.Score >= 0.8) found[def.Name] = Make(def, best.Value, best.Line, best.Score, pages);
            }
            else if (def.TotalOf is not null && totals.TryGetValue(def.TotalOf, out var total))
            {
                found[def.Name] = new FieldValue { Name = def.Name, Value = total.Value, Confidence = total.Confidence, Source = total.Source, Box = total.Box };
            }
        }
        foreach (var def in profile.Fields)
            result.Fields.Add(found.GetValueOrDefault(def.Name) ?? new FieldValue { Name = def.Name, Confidence = 0 });
    }

    private static bool Fits(FieldDef def, string value) => def.Pattern is null || Regex.IsMatch(value, def.Pattern);

    private static FieldValue Make(FieldDef def, string value, TextLine line, double labelScore, IReadOnlyList<PageLayout> pages)
    {
        var page = pages.First(p => p.Number == line.Page);
        int x0 = line.Words.Min(w => w.X), y0 = line.Words.Min(w => w.Y), x1 = line.Words.Max(w => w.Right), y1 = line.Words.Max(w => w.Y + w.H);
        return new FieldValue
        {
            Name = def.Name, Value = value, Source = page.IsOcr ? "ocr" : "text",
            Confidence = Math.Round(line.Words.Average(w => w.Confidence) * labelScore, 2),
            Box = Relative(page, x0, y0, x1, y1)
        };
    }

    private static SourceBox CellBox(PageLayout page, RawRow raw, string column) =>
        Relative(page, raw.Columns[column].From, raw.Y.From, raw.Columns[column].To, raw.Y.To);

    private static SourceBox Relative(PageLayout page, double x0, double y0, double x1, double y1) =>
        new(page.Number, Math.Round(x0 / page.Width, 4), Math.Round(y0 / page.Height, 4), Math.Round((x1 - x0) / page.Width, 4), Math.Round((y1 - y0) / page.Height, 4));
}
