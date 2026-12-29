using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Idp.Core.Excel;

/// <summary>
/// Calculates only the formulas that depend on newly written cells. Asking Excel to recalculate a whole workbook is not safe
/// when it contains links to other files: those formulas would lose their stored values if the other file is not there.
/// Supports everyday functions; anything else is reported instead of guessed.
/// </summary>
public sealed class FormulaCalculator
{
    private static readonly XNamespace M = XlsxPackage.Main;
    private const int MaxRow = 1_048_576;
    private static readonly Regex Reference = new(@"(?<text>""(?:[^""]|"""")*"")|(?<![\p{L}\p{N}_.$\]])(?<sheet>'(?:[^']|'')+'!|[\p{L}_][\p{L}\p{N}_.]*!)?(?:\$?(?<c1>[A-Za-z]{1,3})\$?(?<r1>\d{1,7})(?::\$?(?<c2>[A-Za-z]{1,3})\$?(?<r2>\d{1,7}))?|\$?(?<f1>[A-Za-z]{1,3}):\$?(?<f2>[A-Za-z]{1,3}))(?![\p{L}\p{N}_(.!\[])", RegexOptions.Compiled);

    private readonly record struct Key(string Sheet, int Column, int Row);
    private readonly record struct Area(string Sheet, int C1, int R1, int C2, int R2)
    {
        public bool Contains(Key k) => k.Column >= C1 && k.Column <= C2 && k.Row >= R1 && k.Row <= R2 && string.Equals(k.Sheet, Sheet, StringComparison.OrdinalIgnoreCase);
    }
    private sealed class NotSupported : Exception { }
    private sealed record Error(string Code);
    private sealed record Range(Area Area);

    private readonly XlsxPackage _package;
    private readonly SheetInspector _inspector;
    private readonly Dictionary<Key, XElement> _cells = new();
    private readonly Dictionary<Key, (string Text, List<Area> Uses)> _formulas = new();
    private readonly Dictionary<string, HashSet<int>> _filteredRows = new();
    private readonly Dictionary<Key, object?> _results = new();
    private readonly HashSet<Key> _running = new();
    private HashSet<Key> _affected = new();

    /// <summary>True when some formula reads another workbook.</summary>
    public bool HasExternalLinks { get; }

    public FormulaCalculator(XlsxPackage package, SheetInspector inspector)
    {
        _package = package;
        _inspector = inspector;
        var names = package.Xml(package.WorkbookPath).Descendants(M + "definedName")
            .Where(n => n.Attribute("localSheetId") is null && Regex.IsMatch(n.Value, @"^('(?:[^']|'')+'|[\p{L}_][\p{L}\p{N}_.]*)!\$?[A-Za-z]{1,3}\$?\d+(:\$?[A-Za-z]{1,3}\$?\d+)?$"))
            .GroupBy(n => (string)n.Attribute("name")!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);
        foreach (var (sheet, path) in package.Sheets)
        {
            var root = package.Xml(path).Root!;
            var shared = SharedFormulas.Read(root);
            var filtered = root.Element(M + "autoFilter")?.Elements(M + "filterColumn").Any() == true;
            var hidden = _filteredRows[sheet] = new HashSet<int>();
            foreach (var row in root.Elements(M + "sheetData").Elements(M + "row"))
            {
                if (filtered && (string?)row.Attribute("hidden") is "1" or "true") hidden.Add((int)row.Attribute("r")!);
                foreach (var cell in row.Elements(M + "c"))
                {
                    var (column, number) = CellRef.Parse((string)cell.Attribute("r")!);
                    var key = new Key(sheet, column, number);
                    _cells[key] = cell;
                    if (cell.Element(M + "f") is null) continue;
                    var text = shared.TextOf(cell);
                    if (text is null) continue;
                    if (Regex.IsMatch(text, @"\[\d+\]")) HasExternalLinks = true;
                    if (names.Count > 0) text = Regex.Replace(text, @"""(?:[^""]|"""")*""|(?<![\p{L}\p{N}_.!'])[\p{L}_][\p{L}\p{N}_.]*(?![\p{L}\p{N}_.(!])", m => names.GetValueOrDefault(m.Value, m.Value));
                    _formulas[key] = (text, Areas(text, sheet));
                }
            }
        }
    }

    /// <returns>Cells whose result could not be calculated here.</returns>
    public List<string> Update(IEnumerable<(string Sheet, int Column, int Row)> written)
    {
        var pending = new Queue<Key>(written.Select(w => new Key(w.Sheet, w.Column, w.Row)));
        _affected = pending.Where(_formulas.ContainsKey).ToHashSet();
        // Index by sheet and column so that large registers stay fast.
        var users = new Dictionary<(string, int), List<(Area Area, Key Formula)>>();
        var wide = new List<(Area Area, Key Formula)>();
        foreach (var (key, formula) in _formulas)
            foreach (var area in formula.Uses)
                if (area.C2 - area.C1 > 50) wide.Add((area, key));
                else
                    for (var c = area.C1; c <= area.C2; c++)
                    {
                        var at = (area.Sheet.ToUpperInvariant(), c);
                        if (!users.TryGetValue(at, out var list)) users[at] = list = new List<(Area, Key)>();
                        list.Add((area, key));
                    }
        while (pending.Count > 0)
        {
            var changed = pending.Dequeue();
            var candidates = users.GetValueOrDefault((changed.Sheet.ToUpperInvariant(), changed.Column)) ?? new List<(Area, Key)>();
            foreach (var (area, formula) in candidates.Concat(wide))
                if (area.Contains(changed) && _affected.Add(formula)) pending.Enqueue(formula);
        }

        var failed = new List<string>();
        foreach (var key in _affected)
        {
            var cell = _cells[key];
            cell.Element(M + "v")?.Remove();
            cell.Attribute("t")?.Remove();
            _package.MarkChanged(_package.Sheets.First(s => s.Name == key.Sheet).Path);
            object? result;
            try { result = Evaluate(key); }
            catch (NotSupported)
            {
                failed.Add($"{key.Sheet}!{CellRef.Make(key.Column, key.Row)}");
                continue;
            }
            (string? type, string text) = result switch
            {
                null => (null, "0"),
                double d when double.IsNaN(d) || double.IsInfinity(d) => ("e", "#NUM!"),
                double d => (null, d.ToString("R", CultureInfo.InvariantCulture)),
                bool b => ("b", b ? "1" : "0"),
                Error e => ("e", e.Code),
                var other => ("str", (string)other)
            };
            if (type is not null) cell.SetAttributeValue("t", type);
            cell.Add(new XElement(M + "v", text));
        }
        return failed;
    }

    private static List<Area> Areas(string formula, string sheet)
    {
        var list = new List<Area>();
        if (Regex.IsMatch(formula, @"\[\d+\]")) return list; // values of other workbooks are kept as they are
        foreach (Match m in Reference.Matches(formula))
            if (!m.Groups["text"].Success) list.Add(ToArea(m, sheet));
        return list;
    }

    private static Area ToArea(Match m, string current)
    {
        var sheet = m.Groups["sheet"].Success ? m.Groups["sheet"].Value[..^1] : current;
        if (m.Groups["sheet"].Success && sheet.StartsWith('\'')) sheet = sheet[1..^1].Replace("''", "'");
        if (m.Groups["f1"].Success)
        {
            int a = CellRef.ColumnNumber(m.Groups["f1"].Value), b = CellRef.ColumnNumber(m.Groups["f2"].Value);
            return new Area(sheet, Math.Min(a, b), 1, Math.Max(a, b), MaxRow);
        }
        int c1 = CellRef.ColumnNumber(m.Groups["c1"].Value), r1 = int.Parse(m.Groups["r1"].Value, CultureInfo.InvariantCulture);
        if (!m.Groups["c2"].Success) return new Area(sheet, c1, r1, c1, r1);
        int c2 = CellRef.ColumnNumber(m.Groups["c2"].Value), r2 = int.Parse(m.Groups["r2"].Value, CultureInfo.InvariantCulture);
        return new Area(sheet, Math.Min(c1, c2), Math.Min(r1, r2), Math.Max(c1, c2), Math.Max(r1, r2));
    }

    // ------------------------------------------------------------- evaluation

    private object? Value(Key key)
    {
        if (_affected.Contains(key)) return Evaluate(key);
        if (!_cells.TryGetValue(key, out var cell)) return null;
        var text = _inspector.Text(cell);
        return (string?)cell.Attribute("t") switch
        {
            "s" or "str" or "inlineStr" => text,
            "b" => text == "1",
            "e" => new Error(text),
            _ => text.Length == 0 ? null : double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture)
        };
    }

    private object? Evaluate(Key key)
    {
        if (_results.TryGetValue(key, out var known)) return known;
        if (!_running.Add(key)) throw new NotSupported(); // circular
        try
        {
            var parser = new Parser(this, _formulas[key].Text, key.Sheet);
            return _results[key] = Single(parser.Run());
        }
        finally { _running.Remove(key); }
    }

    private object? Single(object? v) => v is Range r ? r.Area.C1 == r.Area.C2 && r.Area.R1 == r.Area.R2 ? Value(new Key(r.Area.Sheet, r.Area.C1, r.Area.R1)) : throw new NotSupported() : v;

    private IEnumerable<object?> Items(object? v, bool skipFiltered = false)
    {
        if (v is not Range r) { yield return v; yield break; }
        var name = _package.Sheets.FirstOrDefault(s => string.Equals(s.Name, r.Area.Sheet, StringComparison.OrdinalIgnoreCase)).Name ?? throw new NotSupported();
        var last = Math.Min(r.Area.R2, LastRow(name));
        for (var row = r.Area.R1; row <= last; row++)
        {
            if (skipFiltered && _filteredRows[name].Contains(row)) continue;
            for (var c = r.Area.C1; c <= r.Area.C2; c++)
                if (_cells.ContainsKey(new Key(name, c, row))) yield return Value(new Key(name, c, row));
        }
    }

    private readonly Dictionary<string, int> _lastRows = new();
    private int LastRow(string sheet) => _lastRows.TryGetValue(sheet, out var n) ? n : _lastRows[sheet] = _cells.Keys.Where(k => k.Sheet == sheet).Select(k => k.Row).DefaultIfEmpty(0).Max();

    private sealed class Stop : Exception { public Error Error { get; } public Stop(Error e) => Error = e; }

    private static double ToNumber(object? v) => v switch
    {
        null => 0, double d => d, bool b => b ? 1 : 0, Error e => throw new Stop(e),
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => throw new Stop(new Error("#VALUE!"))
    };
    private static string ToText(object? v) => v switch { null => "", string s => s, bool b => b ? "TRUE" : "FALSE", Error e => throw new Stop(e), double d => d.ToString("G15", CultureInfo.InvariantCulture), _ => throw new NotSupported() };
    private static bool ToBool(object? v) => v is bool b ? b : v is string s ? s.ToUpperInvariant() switch { "TRUE" => true, "FALSE" => false, _ => throw new Stop(new Error("#VALUE!")) } : ToNumber(v) != 0;

    private static int Compare(object? a, object? b)
    {
        if (a is Error x) throw new Stop(x);
        if (b is Error y) throw new Stop(y);
        static object Empty(object? other) => other switch { string => "", bool => false, _ => 0.0 };
        a ??= Empty(b);
        b ??= Empty(a);
        static int Rank(object v) => v is double ? 0 : v is string ? 1 : 2;
        if (Rank(a) != Rank(b)) return Rank(a).CompareTo(Rank(b));
        return a switch { double d => d.CompareTo((double)b), string s => string.Compare(s, (string)b, StringComparison.OrdinalIgnoreCase), _ => ((bool)a).CompareTo((bool)b) };
    }

    private sealed class Parser
    {
        private readonly FormulaCalculator _calc;
        private readonly string _s, _sheet;
        private int _i;

        public Parser(FormulaCalculator calc, string text, string sheet) => (_calc, _s, _sheet) = (calc, text, sheet);

        public object? Run()
        {
            try
            {
                var v = Comparison();
                Space();
                return _i == _s.Length ? v : throw new NotSupported();
            }
            catch (Stop e) { return e.Error; }
        }

        private void Space() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }
        private bool Take(string t) { Space(); if (string.CompareOrdinal(_s, _i, t, 0, t.Length) != 0) return false; _i += t.Length; return true; }

        private object? Comparison()
        {
            var left = Join();
            while (true)
            {
                string? op = null;
                foreach (var o in new[] { "<=", ">=", "<>", "=", "<", ">" }) if (Take(o)) { op = o; break; }
                if (op is null) return left;
                var c = Compare(_calc.Single(left), _calc.Single(Join()));
                left = op switch { "<=" => c <= 0, ">=" => c >= 0, "<>" => c != 0, "=" => c == 0, "<" => c < 0, _ => c > 0 };
            }
        }

        private object? Join()
        {
            var left = Sum();
            while (Take("&")) left = ToText(_calc.Single(left)) + ToText(_calc.Single(Sum()));
            return left;
        }

        private object? Sum()
        {
            var left = Product();
            while (true)
            {
                if (Take("+")) left = Clean(Num(left) + Num(Product()));
                else if (Take("-")) left = Clean(Num(left) - Num(Product()));
                else return left;
            }
        }

        /// <summary>Like Excel, treats a difference at the limit of precision as zero.</summary>
        private static double Clean(double d) => Math.Abs(d) < 1e-12 ? 0 : d;

        private object? Product()
        {
            var left = Power();
            while (true)
            {
                if (Take("*")) left = Num(left) * Num(Power());
                else if (Take("/"))
                {
                    var by = Num(Power());
                    left = by == 0 ? throw new Stop(new Error("#DIV/0!")) : Num(left) / by;
                }
                else return left;
            }
        }

        private object? Power()
        {
            var left = Unary();
            while (Take("^")) left = Math.Pow(Num(left), Num(Unary()));
            return left;
        }

        private object? Unary()
        {
            if (Take("-")) return -Num(Unary());
            if (Take("+")) return Unary();
            var v = Atom();
            while (Take("%")) v = Num(v) / 100;
            return v;
        }

        private double Num(object? v) => ToNumber(_calc.Single(v));

        private object? Atom()
        {
            Space();
            if (_i >= _s.Length) throw new NotSupported();
            if (Take("(")) { var v = Comparison(); return Take(")") ? v : throw new NotSupported(); }
            if (_s[_i] == '"')
            {
                var text = new StringBuilder();
                for (_i++; _i < _s.Length; _i++)
                {
                    if (_s[_i] != '"') { text.Append(_s[_i]); continue; }
                    if (_i + 1 < _s.Length && _s[_i + 1] == '"') { text.Append('"'); _i++; continue; }
                    _i++;
                    return text.ToString();
                }
                throw new NotSupported();
            }
            var r = Reference.Match(_s, _i);
            if (r.Success && r.Index == _i && !r.Groups["text"].Success) { _i += r.Length; return new Range(ToArea(r, _sheet)); }
            var number = Regex.Match(_s[_i..], @"^\d+(\.\d+)?([eE][+\-]?\d+)?|^\.\d+");
            if (number.Success) { _i += number.Length; return double.Parse(number.Value, NumberStyles.Float, CultureInfo.InvariantCulture); }
            var name = Regex.Match(_s[_i..], @"^[A-Za-z][A-Za-z0-9.]*");
            if (!name.Success) throw new NotSupported();
            _i += name.Length;
            var upper = name.Value.ToUpperInvariant();
            if (!Take("(")) return upper switch { "TRUE" => true, "FALSE" => false, _ => throw new NotSupported() };
            return Call(upper);
        }

        private List<Func<object?>> Arguments()
        {
            // Arguments are kept as text positions, so IF and IFERROR evaluate only what they need.
            var list = new List<Func<object?>>();
            if (Take(")")) return list;
            while (true)
            {
                int start = _i, depth = 0;
                var quote = '\0';
                for (; _i < _s.Length; _i++)
                {
                    var c = _s[_i];
                    if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                    if (c is '"' or '\'') quote = c;
                    else if (c == '(') depth++;
                    else if (c == ')' && depth-- == 0) break;
                    else if (c == ',' && depth == 0) break;
                }
                if (_i >= _s.Length) throw new NotSupported();
                var part = _s[start.._i];
                list.Add(() => part.Trim().Length == 0 ? null : new Parser(_calc, part, _sheet).Inner());
                if (_s[_i++] == ')') return list;
            }
        }

        private object? Inner()
        {
            var v = Comparison();
            Space();
            return _i == _s.Length ? v : throw new NotSupported();
        }

        private object? Call(string name)
        {
            var a = Arguments();
            object? V(int i) => _calc.Single(a[i]());
            double N(int i) => ToNumber(V(i));
            string S(int i) => ToText(V(i));
            void Need(int min, int max) { if (a.Count < min || a.Count > max) throw new NotSupported(); }
            // In ranges, SUM and its relatives count numbers only; typed arguments are converted.
            IEnumerable<double> Numbers(int from, bool visible = false) => a.Skip(from).Select(f => f()).SelectMany(v => v is Range
                ? _calc.Items(v, visible).Select(x => x is Error e ? throw new Stop(e) : x).OfType<double>() : new[] { ToNumber(v) });
            static double Average(List<double> n) => n.Count == 0 ? throw new Stop(new Error("#DIV/0!")) : n.Average();
            switch (name)
            {
                case "SUM": return Numbers(0).Sum();
                case "MAX": return Numbers(0).DefaultIfEmpty(0).Max();
                case "MIN": return Numbers(0).DefaultIfEmpty(0).Min();
                case "AVERAGE": return Average(Numbers(0).ToList());
                case "COUNT": return (double)a.SelectMany(f => _calc.Items(f())).Count(v => v is double);
                case "COUNTA": return (double)a.SelectMany(f => _calc.Items(f())).Count(v => v is not null);
                case "SUBTOTAL":
                    Need(2, 255);
                    var kind = (int)N(0);
                    // Codes above 100 also ignore rows hidden by hand, which this class does not track.
                    if (kind is < 1 or > 9) throw new NotSupported();
                    var visible = Numbers(1, true).ToList();
                    return kind switch
                    {
                        9 => visible.Sum(), 1 => Average(visible), 2 => (double)visible.Count, 4 => visible.DefaultIfEmpty(0).Max(), 5 => visible.DefaultIfEmpty(0).Min(),
                        3 => (double)a.Skip(1).SelectMany(f => _calc.Items(f(), true)).Count(v => v is not null), _ => throw new NotSupported()
                    };
                case "IF": Need(2, 3); return ToBool(V(0)) ? V(1) : a.Count == 3 ? V(2) : false;
                case "IFERROR":
                    Need(2, 2);
                    try { var v = V(0); return v is Error ? V(1) : v; } catch (Stop) { return V(1); }
                case "AND": return a.Select((_, i) => ToBool(V(i))).ToList().All(x => x);
                case "OR": return a.Select((_, i) => ToBool(V(i))).ToList().Any(x => x);
                case "NOT": Need(1, 1); return !ToBool(V(0));
                case "ROUND":
                    Need(2, 2);
                    var digits = (int)N(1);
                    if (digits is < 0 or > 15 || Math.Abs(N(0)) > 1e12) throw new NotSupported();
                    return (double)Math.Round((decimal)N(0), digits, MidpointRounding.AwayFromZero);
                case "ABS": Need(1, 1); return Math.Abs(N(0));
                case "INT": Need(1, 1); return Math.Floor(N(0));
                case "CONCATENATE" or "CONCAT" or "_XLFN.CONCAT": return string.Concat(a.SelectMany(f => _calc.Items(f())).Select(ToText));
                case "LEFT": Need(1, 2); { var s = S(0); return s[..Math.Min(s.Length, a.Count == 2 ? Math.Max(0, (int)N(1)) : 1)]; }
                case "RIGHT": Need(1, 2); { var s = S(0); return s[^Math.Min(s.Length, a.Count == 2 ? Math.Max(0, (int)N(1)) : 1)..]; }
                case "MID": Need(3, 3); { var s = S(0); var from = Math.Min(s.Length, Math.Max(0, (int)N(1) - 1)); return s.Substring(from, Math.Min(s.Length - from, Math.Max(0, (int)N(2)))); }
                case "LEN": Need(1, 1); return (double)S(0).Length;
                case "TRIM": Need(1, 1); return Regex.Replace(S(0).Trim(' '), " {2,}", " ");
                case "UPPER": Need(1, 1); return S(0).ToUpperInvariant();
                case "LOWER": Need(1, 1); return S(0).ToLowerInvariant();
                default: throw new NotSupported();
            }
        }
    }
}

/// <summary>Excel stores a formula used in many cells once; this gives the text for each of them.</summary>
public sealed class SharedFormulas
{
    private static readonly XNamespace M = XlsxPackage.Main;
    private readonly Dictionary<string, (string Text, int Column, int Row)> _masters = new();

    public static SharedFormulas Read(XElement root)
    {
        var result = new SharedFormulas();
        foreach (var f in root.Elements(M + "sheetData").Elements(M + "row").Elements(M + "c").Elements(M + "f"))
        {
            if ((string?)f.Attribute("t") != "shared" || f.Value.Length == 0) continue;
            var (column, row) = CellRef.Parse((string)f.Parent!.Attribute("r")!);
            result._masters[(string?)f.Attribute("si") ?? ""] = (f.Value, column, row);
        }
        return result;
    }

    public string? TextOf(XElement cell)
    {
        var f = cell.Element(M + "f");
        if (f is null) return null;
        if (f.Value.Length > 0) return f.Value;
        if (!_masters.TryGetValue((string?)f.Attribute("si") ?? "", out var m)) return null;
        var (column, row) = CellRef.Parse((string)cell.Attribute("r")!);
        return FormulaShifter.CopyTo(m.Text, row - m.Row, column - m.Column);
    }
}
