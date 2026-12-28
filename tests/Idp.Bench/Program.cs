// Measures extraction accuracy against tests/eval-data/ground-truth.json.
// Usage: dotnet run --project tests/Idp.Bench -- <data folder> <output folder>
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Idp.Core.Extraction;
using Idp.Core.Model;
using Idp.Core.Ocr;
using Idp.Core.Text;
using Idp.Core.Validation;
using Idp.Imaging;

Console.OutputEncoding = Encoding.UTF8;
var root = new DirectoryInfo(AppContext.BaseDirectory);
while (root is not null && !File.Exists(Path.Combine(root.FullName, "Directory.Build.props"))) root = root.Parent;
var data = args.Length > 0 ? args[0] : Path.Combine(root!.FullName, "tests", "eval-data");
var output = args.Length > 1 ? args[1] : Path.Combine(root!.FullName, "artifacts", "bench");
Directory.CreateDirectory(output);

var tools = ToolLocator.Locate(root!.FullName);
var catalog = ProfileCatalog.Load(Path.Combine(root.FullName, "config", "profiles"));
var ocr = new TesseractOcr(tools);
var reader = new DocumentReader(tools, ocr, new SkiaImageCodec());
var extractor = new DocumentExtractor(catalog, ocr);
using var truth = JsonDocument.Parse(File.ReadAllText(Path.Combine(data, "ground-truth.json")));

var scores = new SortedDictionary<string, (int Ok, int All)>(StringComparer.Ordinal);
void Score(string key, bool ok) { var s = scores.GetValueOrDefault(key); scores[key] = (s.Ok + (ok ? 1 : 0), s.All + 1); }
var errors = new StringBuilder();
var times = new Dictionary<string, List<double>>();
int flaggedWrong = 0, wrong = 0, clean = 0, cleanButWrong = 0;
var results = new Dictionary<string, object>();

foreach (var doc in truth.RootElement.EnumerateObject())
    foreach (var (condition, extension) in new[] { ("digital", "pdf"), ("scan", "jpg"), ("poor", "jpg") })
    {
        var file = $"{doc.Name}_{condition}.{extension}";
        var watch = Stopwatch.StartNew();
        var pages = await reader.ReadAsync(Path.Combine(data, file), CancellationToken.None);
        var result = await extractor.ExtractAsync(pages, null, CancellationToken.None);
        watch.Stop();
        if (!times.TryGetValue(condition, out var list)) times[condition] = list = new List<double>();
        list.Add(watch.Elapsed.TotalSeconds);

        var type = doc.Value.GetProperty("type").GetString()!;
        Score($"{condition}|type", result.TypeId == type);
        var issues = DocumentValidator.Validate(catalog.Find(result.TypeId)!, result.Fields, result.Rows);
        var mistakes = 0;
        void Check(string kind, string where, string? field, int? row, string? actual, JsonElement expected)
        {
            var ok = Same(actual, expected);
            Score($"{condition}|{kind}", ok);
            Score($"{condition}|{kind}|{type}", ok);
            if (expected.ValueKind == JsonValueKind.Number) Score($"{condition}|numbers", ok);
            if (ok) return;
            mistakes++;
            wrong++;
            var flagged = issues.Any(i => i.Row == row && (i.Field == field || i.Code == "arithmetic.row") || i.Code is "arithmetic.total" or "table.empty");
            if (flagged) flaggedWrong++;
            errors.AppendLine($"{file}\t{where}\t{actual ?? "(null)"}\t{expected}\t{(flagged ? "flagged" : "silent")}");
        }
        foreach (var f in doc.Value.GetProperty("fields").EnumerateObject())
            Check("field", f.Name, f.Name, null, result.Get(f.Name), f.Value);
        var rows = doc.Value.GetProperty("rows").EnumerateArray().ToList();
        if (rows.Count > 0) Score($"{condition}|rowcount", rows.Count == result.Rows.Count);
        for (var r = 0; r < rows.Count; r++)
            foreach (var c in rows[r].EnumerateObject())
                Check("cell", $"row{r + 1}.{c.Name}", c.Name, r, r < result.Rows.Count ? result.Rows[r].Get(c.Name) : null, c.Value);
        if (issues.Count == 0) { clean++; if (mistakes > 0) cleanButWrong++; }
        results[file] = new { result.TypeId, result.TypeConfidence, skew = pages[0].SkewDegrees, result.Fields, result.Rows, issues, words = pages.Sum(p => p.Words.Count) };
    }

var report = new StringBuilder();
foreach (var (key, s) in scores) report.AppendLine(CultureInfo.InvariantCulture, $"{key}\t{s.Ok}/{s.All}\t{100.0 * s.Ok / s.All:0.0}%");
foreach (var (key, t) in times) report.AppendLine(CultureInfo.InvariantCulture, $"time|{key}\tmean {t.Average():0.00}s\tmax {t.Max():0.00}s");
report.AppendLine($"wrong values\t{wrong}\tflagged for review {flaggedWrong}");
report.AppendLine($"documents without any issue\t{clean}\tof which contain a mistake {cleanButWrong}");
Console.WriteLine(report);
Console.WriteLine("Errors (file, place, read, expected):");
Console.WriteLine(errors);
File.WriteAllText(Path.Combine(output, "summary.txt"), report.ToString());
File.WriteAllText(Path.Combine(output, "errors.tsv"), errors.ToString());
File.WriteAllText(Path.Combine(output, "results.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
return 0;

static bool Same(string? actual, JsonElement expected)
{
    if (actual is null) return false;
    if (expected.ValueKind == JsonValueKind.Number) return ValueParser.ToDecimal(actual) is { } n && Math.Abs(n - expected.GetDecimal()) < 0.5m;
    return string.Join(' ', TextNorm.SplitWords(actual)) == expected.GetString();
}
