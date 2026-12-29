using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Idp.Core.Model;
using Idp.Core.Text;

namespace Idp.Core.Excel;

public sealed class AppendRequest
{
    public string Sheet { get; set; } = "";
    public int HeaderRow { get; set; }
    /// <summary>Column number to field name. The special name "#" continues the row numbering.</summary>
    public Dictionary<int, string> Mapping { get; set; } = new();
    public Dictionary<string, FieldDef> Fields { get; set; } = new();
    /// <summary>Canonical values by field name, one entry per new row.</summary>
    public List<Dictionary<string, string?>> Records { get; set; } = new();
}

public sealed record AppendReport(int RowsWritten, int FirstRow, int LastRow, int RowsInserted, int FormulasBefore, int FormulasAfter,
    List<string> ProtectedColumns, List<string> ChangedParts, int UnchangedParts, List<string>? NotCalculated = null);

/// <summary>
/// Adds records under the existing data of a worksheet. Blank prepared rows are used first; if there are not enough,
/// new rows are inserted above the total row and every reference in the workbook is moved with them.
/// </summary>
public sealed class XlsxAppender
{
    private static readonly XNamespace M = XlsxPackage.Main;
    private static readonly XNamespace Chart = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace Drawing = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";

    private static readonly XNamespace ExcelExt = "http://schemas.microsoft.com/office/excel/2006/main";

    private readonly XlsxPackage _package;
    private readonly SheetInspector _inspector;
    private readonly Dictionary<string, string> _dateStyles = new();

    public XlsxAppender(byte[] file)
    {
        _package = new XlsxPackage(file);
        _inspector = new SheetInspector(_package);
    }

    public (byte[] File, AppendReport Report) Append(AppendRequest request)
    {
        if (request.Records.Count == 0) throw new ArgumentException("Không có dòng dữ liệu nào để ghi.");
        if (request.Mapping.Count == 0) throw new ArgumentException("Chưa ghép cột nào.");
        var path = SheetInspector.PathOf(_package, request.Sheet);
        var info = _inspector.Inspect(request.Sheet, request.Fields.Values.ToList(), request.HeaderRow);
        var sheet = _package.Xml(path);
        var data = sheet.Root!.Element(M + "sheetData")!;
        var formulasBefore = CountFormulas();
        var prefilled = info.Columns.Where(c => c.Prefilled).Select(c => c.Number).ToHashSet();
        var blanks = CountUsableBlankRows(data, info, request.Mapping.Keys, prefilled);
        var lastUsable = info.LastDataRow + blanks;
        var needed = request.Records.Count - blanks;
        var contentBelow = data.Elements(M + "row").Any(r => RowNumber(r) > lastUsable && r.Elements(M + "c").Any(HasContent));
        var inserted = needed > 0 && contentBelow ? needed : 0;
        var firstNew = info.LastDataRow + 1;
        var lastNew = info.LastDataRow + request.Records.Count;

        var shift = new RowShift(request.Sheet, inserted > 0 ? lastUsable + 1 : int.MaxValue, inserted,
            new[] { info.LastDataRow, lastUsable }.Distinct().Where(r => r > info.HeaderRow).ToList(), Math.Max(lastNew, lastUsable), info.HeaderRow);
        // Enough prepared rows: nothing moves, so no reference or rule in the workbook needs to change.
        if (needed > 0)
        {
            foreach (var (_, sheetPath) in _package.Sheets) ExpandSharedFormulas(_package.Xml(sheetPath).Root!.Element(M + "sheetData"));
            MoveEverything(shift, path);
        }
        var shared = SharedFormulas.Read(sheet.Root!);

        // The template row supplies styles and formulas: the last data row, or the first prepared row of an empty table.
        var rows = data.Elements(M + "row").ToDictionary(RowNumber);
        var templateNumber = info.LastDataRow > info.HeaderRow ? info.LastDataRow : info.HeaderRow + 1;
        var template = rows.TryGetValue(templateNumber, out var t) && templateNumber <= Math.Max(lastUsable, info.LastDataRow) ? new XElement(t) : null;
        var protectedColumns = template is null
            ? new HashSet<int>()
            : template.Elements(M + "c").Where(c => SheetInspector.IsRealFormula(shared.TextOf(c))).Select(ColumnOf).ToHashSet();
        var written = new List<(string, int, int)>();

        var nextNumber = template is not null && info.LastDataRow > info.HeaderRow ? NextSequence(template, request.Mapping) : 1;
        for (var i = 0; i < request.Records.Count; i++)
        {
            var number = firstNew + i;
            var row = GetOrAddRow(data, rows, number);
            if (template is not null) ApplyTemplate(template, templateNumber, row, number, shared);
            foreach (var (column, field) in request.Mapping.OrderBy(m => m.Key))
            {
                if (protectedColumns.Contains(column)) continue;
                var cell = GetOrAddCell(row, column, number);
                if (cell.Element(M + "f") is not null) continue;
                if (field == "#") SetNumber(cell, nextNumber + i);
                else if (request.Fields.TryGetValue(field, out var def)) SetValue(cell, request.Records[i].GetValueOrDefault(field), def.Type);
            }
            written.AddRange(row.Elements(M + "c").Where(c => HasContent(c)).Select(c => (request.Sheet, ColumnOf(c), number)));
            var span = row.Elements(M + "c").Select(ColumnOf).ToList();
            if (row.Attribute("spans") is not null && span.Count > 0) row.SetAttributeValue("spans", $"{span.Min()}:{span.Max()}");
        }
        UpdateDimension(sheet);
        var failed = Recalculate(written, path);

        var bytes = _package.Save();
        var changed = _package.ChangedParts.Where(_package.Has).OrderBy(p => p, StringComparer.Ordinal).ToList();
        var protectedNames = info.Columns.Where(c => protectedColumns.Contains(c.Number)).Select(c => $"{c.Letter} ({c.Header})").ToList();
        return (bytes, new AppendReport(request.Records.Count, firstNew, lastNew, inserted, formulasBefore, CountFormulas(), protectedNames, changed, _package.PartNames.Count - changed.Count, failed));
    }

    // ---------------------------------------------------------------- finding room

    private int CountUsableBlankRows(XElement data, SheetInfo info, IEnumerable<int> mapped, HashSet<int> prefilled)
    {
        var rows = data.Elements(M + "row").ToDictionary(RowNumber);
        var columns = mapped.ToHashSet();
        rows.TryGetValue(info.LastDataRow, out var reference);
        var count = 0;
        for (var r = info.LastDataRow + 1; info.TotalRow is null || r < info.TotalRow; r++)
        {
            if (!rows.TryGetValue(r, out var row))
            {
                // A row that does not exist in the file is free only when a total row still follows.
                if (info.TotalRow is null) break;
                count++;
                continue;
            }
            if (row.Elements(M + "c").Any(c => HasConstant(c) && !prefilled.Contains(ColumnOf(c)))) break;
            if (info.TotalRow is null && prefilled.Count == 0 && !LooksPrepared(row, reference, columns, info)) break;
            count++;
        }
        return count;
    }

    /// <summary>Without a total row, a blank row counts as part of the table only if it carries the same cell styles.</summary>
    private static bool LooksPrepared(XElement row, XElement? reference, HashSet<int> columns, SheetInfo info)
    {
        var cells = row.Elements(M + "c").Where(c => columns.Contains(ColumnOf(c))).ToList();
        if (cells.Any(c => c.Element(M + "f") is not null)) return true;
        if (reference is null || info.LastDataRow == info.HeaderRow) return cells.Count(c => c.Attribute("s") is not null) * 2 >= columns.Count;
        var styles = reference.Elements(M + "c").ToDictionary(ColumnOf, c => (string?)c.Attribute("s"));
        return cells.Count(c => c.Attribute("s") is not null && styles.GetValueOrDefault(ColumnOf(c)) == (string?)c.Attribute("s")) * 2 >= columns.Count;
    }

    private bool HasContent(XElement c) => c.Element(M + "f") is not null || HasConstant(c);
    private bool HasConstant(XElement c) => c.Element(M + "f") is null && _inspector.Text(c).Trim().Length > 0;

    // ---------------------------------------------------------------- moving references

    private void MoveEverything(RowShift shift, string targetPath)
    {
        foreach (var (name, path) in _package.Sheets)
        {
            var doc = _package.Xml(path);
            var root = doc.Root!;
            var changed = false;
            foreach (var f in root.Descendants(M + "f").Concat(root.Descendants(M + "formula")).Concat(root.Descendants(M + "formula1")).Concat(root.Descendants(M + "formula2")))
            {
                var updated = FormulaShifter.Shift(f.Value, name, shift);
                if (updated == f.Value) continue;
                f.Value = updated;
                if (f.Name == M + "f") f.Parent!.Element(M + "v")?.Remove();
                changed = true;
            }
            if (path == targetPath)
            {
                MoveRows(root.Element(M + "sheetData")!, shift);
                MoveSheetFeatures(root, shift);
                changed = true;
            }
            if (changed) _package.MarkChanged(path);
        }

        var workbook = _package.Xml(_package.WorkbookPath);
        foreach (var n in workbook.Descendants(M + "definedName"))
        {
            var updated = FormulaShifter.Shift(n.Value, "", shift);
            if (updated == n.Value) continue;
            n.Value = updated;
            _package.MarkChanged(_package.WorkbookPath);
        }

        foreach (var relation in _package.Relations(targetPath))
        {
            if (!_package.Has(relation.Target)) continue;
            if (relation.Type.EndsWith("/table", StringComparison.Ordinal)) MoveTable(relation.Target, shift);
            else if (shift.Count == 0) continue;
            else if (relation.Type.EndsWith("/comments", StringComparison.Ordinal)) MoveComments(relation.Target, shift);
            else if (relation.Type.EndsWith("/drawing", StringComparison.Ordinal)) MoveDrawing(relation.Target, shift);
            else if (relation.Type.EndsWith("/vmlDrawing", StringComparison.Ordinal)) MoveVml(relation.Target, shift);
        }
        foreach (var path in _package.PartNames.Where(p => Regex.IsMatch(p, @"^xl/charts/chart[^/]*\.xml$", RegexOptions.IgnoreCase)).ToList())
        {
            var changed = false;
            foreach (var f in _package.Xml(path).Descendants(Chart + "f"))
            {
                var updated = FormulaShifter.Shift(f.Value, "", shift);
                if (updated == f.Value) continue;
                f.Value = updated;
                changed = true;
            }
            if (changed) _package.MarkChanged(path);
        }
    }

    private static void MoveRows(XElement data, RowShift shift)
    {
        if (shift.Count == 0) return;
        foreach (var row in data.Elements(M + "row"))
        {
            var number = RowNumber(row);
            if (number < shift.InsertAt) continue;
            row.SetAttributeValue("r", number + shift.Count);
            foreach (var c in row.Elements(M + "c")) c.SetAttributeValue("r", CellRef.Make(ColumnOf(c), number + shift.Count));
        }
    }

    private static void MoveSheetFeatures(XElement root, RowShift shift)
    {
        foreach (var a in root.Descendants().Where(e => e.Name == M + "mergeCell" || e.Name == M + "autoFilter" || e.Name == M + "hyperlink" || (e.Name == M + "f" && e.Attribute("ref") is not null))
                     .Select(e => e.Attribute("ref")).Where(a => a is not null))
            a!.Value = MoveReference(a.Value, shift);
        foreach (var a in root.Descendants().Where(e => e.Name == M + "conditionalFormatting" || e.Name == M + "dataValidation" || e.Name == M + "protectedRange").Select(e => e.Attribute("sqref")).Where(a => a is not null))
            a!.Value = MoveReference(a.Value, shift);
        // Newer conditional formats and sparklines live in an extension block with their own element names.
        foreach (var e in root.Descendants().Where(e => e.Name.Namespace == ExcelExt && (e.Name.LocalName is "sqref" or "f")).ToList())
            e.Value = e.Name.LocalName == "sqref" ? MoveReference(e.Value, shift) : FormulaShifter.Shift(e.Value, shift.Sheet, shift);
        if (shift.Count == 0) return;
        foreach (var b in root.Elements(M + "rowBreaks").Elements(M + "brk"))
            if ((int?)b.Attribute("id") is { } id && id >= shift.InsertAt) b.SetAttributeValue("id", id + shift.Count);
        foreach (var pane in root.Descendants(M + "selection").Concat(root.Descendants(M + "pane")))
            foreach (var name in new[] { "activeCell", "sqref", "topLeftCell" })
                if (pane.Attribute(name) is { } a) a.Value = MoveReference(a.Value, shift);
    }

    private static string MoveReference(string references, RowShift shift) =>
        string.Join(' ', references.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(r => FormulaShifter.Shift(r, shift.Sheet, shift)));

    private void MoveTable(string path, RowShift shift)
    {
        var table = _package.Xml(path).Root!;
        var reference = (string)table.Attribute("ref")!;
        var ends = reference.Split(':').Select(CellRef.Parse).ToList();
        if (ends.Count != 2) return;
        var hasTotals = ((int?)table.Attribute("totalsRowCount") ?? 0) > 0;
        var (first, last) = (ends[0], ends[1]);
        var end = shift.Move(last.Row);
        // A structured table without its own total row simply grows over the new rows.
        if (!hasTotals && first.Row == shift.FirstExtendableRow) end = Math.Max(end, shift.ExtendTo);
        var updated = $"{CellRef.Make(first.Column, shift.Move(first.Row))}:{CellRef.Make(last.Column, end)}";
        if (updated == reference) return;
        table.SetAttributeValue("ref", updated);
        if (table.Element(M + "autoFilter") is { } filter)
            filter.SetAttributeValue("ref", $"{CellRef.Make(first.Column, shift.Move(first.Row))}:{CellRef.Make(last.Column, hasTotals ? end - 1 : end)}");
        _package.MarkChanged(path);
    }

    private void MoveComments(string path, RowShift shift)
    {
        foreach (var c in _package.Xml(path).Descendants(M + "comment"))
            c.SetAttributeValue("ref", MoveReference((string)c.Attribute("ref")!, shift));
        _package.MarkChanged(path);
    }

    private void MoveDrawing(string path, RowShift shift)
    {
        // Anchors count rows from zero.
        foreach (var row in _package.Xml(path).Descendants(Drawing + "row"))
            row.Value = (shift.Move(int.Parse(row.Value, CultureInfo.InvariantCulture) + 1) - 1).ToString(CultureInfo.InvariantCulture);
        _package.MarkChanged(path);
    }

    private void MoveVml(string path, RowShift shift)
    {
        XDocument doc;
        try { doc = _package.Xml(path); }
        catch (System.Xml.XmlException) { return; } // Old VML is not always well-formed; the comment text itself is still moved.
        foreach (var e in doc.Descendants())
        {
            if (e.Name.LocalName == "Row" && int.TryParse(e.Value, out var r)) e.Value = (shift.Move(r + 1) - 1).ToString(CultureInfo.InvariantCulture);
            if (e.Name.LocalName != "Anchor") continue;
            var p = e.Value.Split(',').Select(x => x.Trim()).ToArray();
            if (p.Length != 8) continue;
            foreach (var i in new[] { 2, 6 })
                if (int.TryParse(p[i], out var n)) p[i] = (shift.Move(n + 1) - 1).ToString(CultureInfo.InvariantCulture);
            e.Value = string.Join(", ", p);
        }
        _package.MarkChanged(path);
    }

    // ---------------------------------------------------------------- writing cells

    private static void ApplyTemplate(XElement template, int templateNumber, XElement row, int number, SharedFormulas shared)
    {
        foreach (var a in template.Attributes().Where(a => a.Name.LocalName is "ht" or "customHeight" or "s" or "customFormat"))
            if (row.Attribute(a.Name) is null) row.SetAttributeValue(a.Name, a.Value);
        foreach (var source in template.Elements(M + "c"))
        {
            var column = ColumnOf(source);
            var cell = GetOrAddCell(row, column, number);
            if (cell.Attribute("s") is null && source.Attribute("s") is { } style) cell.SetAttributeValue("s", style.Value);
            if (shared.TextOf(source) is { } formula && (string?)source.Element(M + "f")!.Attribute("t") is null or "shared" && SheetInspector.IsRealFormula(formula) && cell.Element(M + "f") is null && number != templateNumber)
            {
                cell.Attribute("t")?.Remove();
                cell.RemoveNodes();
                cell.Add(new XElement(M + "f", FormulaShifter.CopyTo(formula, number - templateNumber)));
            }
        }
    }

    private void SetValue(XElement cell, string? value, string type)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        if (type == "date" && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            cell.SetAttributeValue("s", DateStyle((string?)cell.Attribute("s") ?? "0"));
            SetNumber(cell, date.DayNumber - new DateOnly(1899, 12, 30).DayNumber);
        }
        else if (type is "money" or "number" or "integer" or "percent" && ValueParser.ToDecimal(value) is { } n) SetNumber(cell, n);
        else SetText(cell, value);
    }

    private static void SetNumber(XElement cell, decimal value)
    {
        cell.Attribute("t")?.Remove();
        cell.RemoveNodes();
        cell.Add(new XElement(M + "v", ValueParser.Format(value)));
    }

    /// <summary>Stored as an inline string, so codes keep leading zeros and text such as "=1+1" can never run as a formula.</summary>
    private static void SetText(XElement cell, string value)
    {
        var clean = new string(value.Where(c => c >= ' ' || c is '\t' or '\n').ToArray());
        cell.SetAttributeValue("t", "inlineStr");
        cell.RemoveNodes();
        cell.Add(new XElement(M + "is", new XElement(M + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), clean)));
    }

    /// <summary>Keeps the cell's own style and only adds a date format when it does not have one yet.</summary>
    private string DateStyle(string style)
    {
        if (_dateStyles.TryGetValue(style, out var known)) return known;
        var path = _package.Relations(_package.WorkbookPath).FirstOrDefault(r => r.Type.EndsWith("/styles", StringComparison.Ordinal))?.Target;
        if (path is null || !_package.Has(path)) return style;
        var root = _package.Xml(path).Root!;
        var formats = root.Element(M + "cellXfs");
        var all = formats?.Elements(M + "xf").ToList();
        var index = int.Parse(style, CultureInfo.InvariantCulture);
        if (all is null || index >= all.Count) return style;
        var id = (int?)all[index].Attribute("numFmtId") ?? 0;
        var code = root.Element(M + "numFmts")?.Elements(M + "numFmt").FirstOrDefault(f => (int?)f.Attribute("numFmtId") == id)?.Attribute("formatCode")?.Value;
        if (id is >= 14 and <= 22 || (code is not null && Regex.IsMatch(Regex.Replace(code, "\"[^\"]*\"|\\[[^\\]]*\\]", ""), "[dy]", RegexOptions.IgnoreCase))) return _dateStyles[style] = style;
        var copy = new XElement(all[index]);
        copy.SetAttributeValue("numFmtId", 14);
        copy.SetAttributeValue("applyNumberFormat", 1);
        formats!.Add(copy);
        formats.SetAttributeValue("count", all.Count + 1);
        _package.MarkChanged(path);
        return _dateStyles[style] = all.Count.ToString(CultureInfo.InvariantCulture);
    }

    private decimal NextSequence(XElement template, Dictionary<int, string> mapping)
    {
        var column = mapping.FirstOrDefault(m => m.Value == "#").Key;
        var cell = template.Elements(M + "c").FirstOrDefault(c => ColumnOf(c) == column);
        return cell is not null && ValueParser.ToDecimal(_inspector.Text(cell)) is { } n ? n + 1 : 1;
    }

    // ---------------------------------------------------------------- sheet plumbing

    /// <summary>Shared formulas store the text once; giving each cell its own copy makes moving rows safe.</summary>
    private static void ExpandSharedFormulas(XElement? data)
    {
        if (data is null) return;
        var masters = new Dictionary<string, (string Text, int Column, int Row)>();
        foreach (var cell in data.Descendants(M + "c").Where(c => (string?)c.Element(M + "f")?.Attribute("t") == "shared"))
        {
            var f = cell.Element(M + "f")!;
            var id = (string?)f.Attribute("si") ?? "";
            var (column, row) = CellRef.Parse((string)cell.Attribute("r")!);
            if (f.Value.Length > 0) masters[id] = (f.Value, column, row);
            else if (masters.TryGetValue(id, out var m)) f.Value = FormulaShifter.CopyTo(m.Text, row - m.Row, column - m.Column);
            else continue;
            f.RemoveAttributes();
        }
    }

    private static int RowNumber(XElement row) => (int)row.Attribute("r")!;
    private static int ColumnOf(XElement cell) => CellRef.Parse((string)cell.Attribute("r")!).Column;

    private static XElement GetOrAddRow(XElement data, Dictionary<int, XElement> rows, int number)
    {
        if (rows.TryGetValue(number, out var row)) return row;
        row = new XElement(M + "row", new XAttribute("r", number));
        var next = data.Elements(M + "row").FirstOrDefault(r => RowNumber(r) > number);
        if (next is null) data.Add(row); else next.AddBeforeSelf(row);
        return rows[number] = row;
    }

    private static XElement GetOrAddCell(XElement row, int column, int number)
    {
        XElement? next = null;
        foreach (var c in row.Elements(M + "c"))
        {
            var n = ColumnOf(c);
            if (n == column) return c;
            if (n > column) { next = c; break; }
        }
        var cell = new XElement(M + "c", new XAttribute("r", CellRef.Make(column, number)));
        if (next is null) row.Add(cell); else next.AddBeforeSelf(cell);
        return cell;
    }

    private static void UpdateDimension(XDocument sheet)
    {
        if (sheet.Root!.Element(M + "dimension") is not { } dimension) return;
        var cells = sheet.Root.Element(M + "sheetData")!.Descendants(M + "c").Select(c => CellRef.Parse((string)c.Attribute("r")!)).ToList();
        if (cells.Count == 0) return;
        dimension.SetAttributeValue("ref", $"{CellRef.Make(cells.Min(c => c.Column), cells.Min(c => c.Row))}:{CellRef.Make(cells.Max(c => c.Column), cells.Max(c => c.Row))}");
    }

    /// <summary>
    /// Calculates what depends on the new rows and stores the results. Excel is asked to recalculate everything only
    /// when that is safe, i.e. when no formula reads another workbook.
    /// </summary>
    private List<string> Recalculate(List<(string, int, int)> written, string sheetPath)
    {
        _package.MarkChanged(sheetPath);
        var calculator = new FormulaCalculator(_package, _inspector);
        var failed = calculator.Update(written);
        RemoveCalculationOrder();
        if (calculator.HasExternalLinks) return failed;

        var workbook = _package.Xml(_package.WorkbookPath).Root!;
        var calc = workbook.Element(M + "calcPr");
        if (calc is null)
        {
            calc = new XElement(M + "calcPr");
            var before = workbook.Elements().LastOrDefault(e => e.Name.LocalName is "definedNames" or "externalReferences" or "functionGroups" or "sheets");
            before!.AddAfterSelf(calc);
        }
        calc.SetAttributeValue("fullCalcOnLoad", 1);
        _package.MarkChanged(_package.WorkbookPath);
        return new List<string>();
    }

    /// <summary>The list does not know the new formulas; Excel builds it again without recalculating values.</summary>
    private void RemoveCalculationOrder()
    {
        var chain = _package.Relations(_package.WorkbookPath).FirstOrDefault(r => r.Type.EndsWith("/calcChain", StringComparison.Ordinal));
        if (chain is null) return;
        var relations = XlsxPackage.RelationsPath(_package.WorkbookPath);
        _package.Xml(relations).Root!.Elements().Where(e => (string?)e.Attribute("Id") == chain.Id).Remove();
        _package.MarkChanged(relations);
        _package.Xml("[Content_Types].xml").Root!.Elements(XlsxPackage.ContentTypes + "Override")
            .Where(e => string.Equals(((string?)e.Attribute("PartName"))?.TrimStart('/'), chain.Target, StringComparison.OrdinalIgnoreCase)).Remove();
        _package.MarkChanged("[Content_Types].xml");
        _package.Remove(chain.Target);
    }

    private int CountFormulas() => _package.Sheets.Sum(s => _package.Xml(s.Path).Descendants(M + "f").Count());
}
