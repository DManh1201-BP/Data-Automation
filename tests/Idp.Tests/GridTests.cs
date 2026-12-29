using System.Text;
using System.Xml.Linq;
using Idp.Core.Excel;
using Idp.Core.Extraction;
using Idp.Core.Grid;
using Idp.Core.Model;
using Idp.Core.Ocr;
using Idp.Core.Text;
using Idp.Core.Validation;
using Idp.Imaging;
using Xunit;

namespace Idp.Tests;

public class GridTests
{
    private static readonly XNamespace M = XlsxPackage.Main;
    private static string Sample(string name) => Path.Combine(Repo.Root, "samples", "documents", name);
    private static byte[] Register => File.ReadAllBytes(Path.Combine(Repo.Root, "tests", "Idp.Tests", "fixtures", "register-xlsm.bin"));

    private static async Task<ExtractionResult> Read(string name, ProfileCatalog? catalog = null)
    {
        var reader = new DocumentReader(new ToolPaths(null, null, null, ""), new TesseractOcr(new ToolPaths(null, null, null, "")), new SkiaImageCodec(), new LegacyWorkbookReader());
        var pages = await reader.ReadAsync(Sample(name), CancellationToken.None);
        return await new DocumentExtractor(catalog ?? Repo.Catalog, null).ExtractAsync(pages, null, CancellationToken.None);
    }

    [Fact]
    public async Task Workbook_with_old_and_helper_sheets_gives_the_visible_invoice()
    {
        var r = await Read("commercial_invoice_01.xlsx");
        Assert.Equal("commercial_invoice", r.TypeId);
        Assert.Equal("SMP5-20261226-6", r.Get("invoiceNo"));
        Assert.Equal("2026-12-26", r.Get("issueDate"));
        Assert.Equal(3, r.Rows.Count); // 17 numbered but unused lines are ignored
        Assert.Equal(("900100002_05", "PO7-10000002-1", "10000", "4.384", "43840"), (r.Rows[1].Get("partNo"), r.Rows[1].Get("poNo"), r.Rows[1].Get("quantity"), r.Rows[1].Get("unitPrice"), r.Rows[1].Get("amount")));
        Assert.Equal("0.952", r.Rows[2].Get("unitPrice")); // not 952
        Assert.Equal("10235", r.Get("totalQuantity"));
        Assert.Empty(DocumentValidator.Validate(Repo.Catalog.Find(r.TypeId)!, r.Fields, r.Rows));
        Assert.NotEmpty(new SkiaImageCodec().DrawGrid(r.Picture!));
        Assert.NotNull(r.Rows[0].Cells["partNo"].Box);
    }

    [Fact]
    public async Task Old_excel_format_is_read()
    {
        var r = await Read("warehouse_slip_03.xls");
        Assert.Equal(("warehouse_slip", "PNK0321", "2026-11-03", "Nhập", "2010000"), (r.TypeId, r.Get("slipNumber"), r.Get("slipDate"), r.Get("slipType"), r.Get("totalAmount")));
        Assert.Equal(new[] { "1560000", "450000" }, r.Rows.Select(x => x.Get("amount")));
        Assert.Empty(DocumentValidator.Validate(Repo.Catalog.Find(r.TypeId)!, r.Fields, r.Rows));
    }

    [Fact]
    public async Task Word_form_is_read_from_paragraphs_and_tables()
    {
        var r = await Read("admin_form_03.docx");
        Assert.Equal(("admin_form", "Lê Thu Trang", "1995-02-14", "001195000321"), (r.TypeId, r.Get("fullName"), r.Get("birthDate"), r.Get("idNumber")));
        Assert.Equal(("Kế toán", "2027-01-05", "2027-01-07", "Khám sức khỏe định kỳ"), (r.Get("department"), r.Get("fromDate"), r.Get("toDate"), r.Get("reason")));
    }

    [Fact]
    public async Task Csv_with_quotes_and_vietnamese_numbers_is_read()
    {
        var r = await Read("data_table_03.csv");
        Assert.Equal(("data_table", "Tháng 11/2026", "420000000"), (r.TypeId, r.Get("period"), r.Get("totalPlanned")));
        Assert.Equal("Kinh doanh; tiếp thị", r.Rows[1].Get("department"));
        Assert.Equal("-1500000", r.Rows[0].Get("difference"));
    }

    [Fact]
    public void Comma_separated_numbers_keep_their_decimal_point()
    {
        var cells = GridReaders.Csv(Encoding.UTF8.GetBytes("a,b\n1.234,0012\n"))[0].Cells;
        Assert.Equal("1.234", cells[2].Canonical);
        Assert.Null(cells[3].Canonical); // a code, not the number 12
    }

    [Theory]
    [InlineData("DATE: 26 DEC 2026", "2026-12-26")]
    [InlineData("17 FEBRUARY 2024", "2024-02-17")]
    public void English_dates(string text, string expected) => Assert.Equal(expected, ValueParser.Date(text));

    [Fact]
    public void Files_are_recognised_by_content()
    {
        Assert.Equal(".xlsm", FileKind.Extension(Register, "a.xlsx"));
        Assert.Equal(".xls", FileKind.Extension(File.ReadAllBytes(Sample("warehouse_slip_03.xls")), "a.bin"));
        Assert.Equal(".docx", FileKind.Extension(File.ReadAllBytes(Sample("admin_form_03.docx")), "x"));
        Assert.Null(FileKind.Extension(Encoding.ASCII.GetBytes("MZ\0\0 program"), "invoice.csv"));
        Assert.Null(FileKind.Extension(Encoding.ASCII.GetBytes("hello"), "a.exe"));
    }

    [Fact]
    public async Task Values_can_come_from_another_sheet()
    {
        var p = System.Text.Json.JsonSerializer.Deserialize<DocProfile>(File.ReadAllText(Path.Combine(Repo.Root, "config", "profiles", "commercial_invoice.json")), new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        p.Table!.Columns.Add(new FieldDef { Name = "code", Lookup = new LookupDef { Sheet = "Invoice", Key = "partNo", KeyLength = 9, KeyColumn = "K", ValueColumn = "D" } });
        p.Table.Columns.Add(new FieldDef { Name = "short", Derive = new DeriveDef { From = "code", Pattern = "^MD", Replace = "" } });
        var r = await Read("commercial_invoice_01.xlsx", new ProfileCatalog(new[] { p }));
        Assert.Equal(("MD200B", "200B"), (r.Rows[1].Get("code"), r.Rows[1].Get("short")));
    }

    // ------------------------------------------------------------------ register with macros

    private static readonly Dictionary<string, string> Hints = new() { ["A"] = "invoiceNo", ["E"] = "partNo", ["J"] = "poNo", ["P"] = "quantity", ["Q"] = "unitPrice" };
    private static Dictionary<string, FieldDef> Fields()
    {
        var p = Repo.Catalog.Find("commercial_invoice")!;
        return p.Fields.Concat(p.Table!.Columns).DistinctBy(f => f.Name).ToDictionary(f => f.Name);
    }

    private static (byte[] File, AppendReport Report) Append(int count)
    {
        var fields = Fields();
        var info = new SheetInspector(new XlsxPackage(Register)).Inspect("Giao hang", fields.Values.ToList(), null, Hints);
        var records = Enumerable.Range(1, count).Select(i => new Dictionary<string, string?> { ["invoiceNo"] = "SMP5-20261226-6", ["partNo"] = $"900100{i:000}_02", ["poNo"] = $"PO7-{i}", ["quantity"] = "200", ["unitPrice"] = "4.8989" }).ToList();
        return new XlsxAppender(Register).Append(new AppendRequest
        {
            Sheet = "Giao hang", HeaderRow = info.HeaderRow, Fields = fields, Records = records,
            Mapping = info.Columns.Where(c => c.Suggested is not null).ToDictionary(c => c.Number, c => c.Suggested!)
        });
    }

    private static XElement Cell(XlsxPackage p, string reference) => p.Xml(p.Sheets[0].Path).Descendants(M + "c").Single(c => (string?)c.Attribute("r") == reference);
    private static string Text(XlsxPackage p, string reference) => new SheetInspector(p).Text(Cell(p, reference));

    [Fact]
    public void Rows_prepared_far_ahead_count_as_free()
    {
        var info = new SheetInspector(new XlsxPackage(Register)).Inspect("Giao hang", Fields().Values.ToList(), null, Hints);
        Assert.Equal((2, 62), (info.HeaderRow, info.LastDataRow));
        Assert.True(info.Columns.Single(c => c.Letter == "O").Prefilled);
        Assert.Equal("900000059_01", info.Columns.Single(c => c.Letter == "E").Sample); // no heading, but visible to the user
        Assert.True(info.Columns.Single(c => c.Letter == "B").HasFormula);
        Assert.False(info.Columns.Single(c => c.Letter == "M").HasFormula); // "=60+40" is a typed number
    }

    [Fact]
    public void Macro_workbook_is_filled_and_calculated_without_touching_the_rest()
    {
        var (file, report) = Append(2);
        Assert.Equal((63, 64, 0), (report.FirstRow, report.LastRow, report.RowsInserted));
        // Only the lookup into the missing workbook cannot be known; it is named instead of guessed.
        Assert.Equal(new[] { "Giao hang!W63", "Giao hang!W64" }, report.NotCalculated!.OrderBy(x => x));
        var before = new XlsxPackage(Register);
        var after = new XlsxPackage(file);
        Assert.Equal(before.Bytes("xl/vbaProject.bin"), after.Bytes("xl/vbaProject.bin"));
        Assert.Equal(before.Bytes("xl/externalLinks/externalLink1.xml"), after.Bytes("xl/externalLinks/externalLink1.xml"));
        Assert.Contains("macroEnabled", Encoding.UTF8.GetString(after.Bytes("[Content_Types].xml")));

        Assert.Equal(("SMP5-20261226-6", "900100001_02", "PCS"), (Text(after, "A63"), Text(after, "K63"), Text(after, "O63")));
        Assert.Equal("200", Text(after, "N63"));
        Assert.Equal(979.78, double.Parse(Text(after, "U63"), System.Globalization.CultureInfo.InvariantCulture), 9);
        Assert.Equal("CONCATENATE(D63,C63)", Cell(after, "B63").Element(M + "f")!.Value);
        Assert.Equal("8170", Text(after, "P1")); // 7770 + 2 x 200
        Assert.Equal(12184.6 + 2 * 979.78, double.Parse(Text(after, "U1"), System.Globalization.CultureInfo.InvariantCulture), 6);
        Assert.Null(Cell(after, "M63").Element(M + "f"));
    }

    [Fact]
    public void Values_from_a_missing_workbook_survive()
    {
        var after = new XlsxPackage(Append(2).File);
        for (var i = 0; i < 60; i++) Assert.Equal($"KEEP{i}", Text(after, $"W{3 + i}"));
        Assert.Null(after.Xml(after.WorkbookPath).Root!.Element(M + "calcPr")!.Attribute("fullCalcOnLoad"));
    }

    [Fact]
    public void Untouched_rows_stay_as_they_were()
    {
        var before = new XlsxPackage(Register);
        var after = new XlsxPackage(Append(2).File);
        string Row(XlsxPackage p, int n) => p.Xml(p.Sheets[0].Path).Descendants(M + "row").Single(r => (int)r.Attribute("r")! == n).ToString(SaveOptions.DisableFormatting);
        foreach (var n in Enumerable.Range(2, 61).Concat(Enumerable.Range(65, 38))) Assert.Equal(Row(before, n), Row(after, n));
    }

    [Fact]
    public void More_records_than_prepared_rows_continue_below()
    {
        var (file, report) = Append(45);
        Assert.Equal((63, 107), (report.FirstRow, report.LastRow));
        var after = new XlsxPackage(file);
        Assert.Equal("P107*Q107", Cell(after, "U107").Element(M + "f")!.Value);
        Assert.Equal((7770 + 45 * 200).ToString(), Text(after, "P1"));
        Assert.Equal("KEEP59", Text(after, "W62"));
    }

    [Fact]
    public void An_entry_that_is_already_there_is_found()
    {
        var package = new XlsxPackage(Append(1).File);
        var inspector = new SheetInspector(package);
        var info = inspector.Inspect("Giao hang", Fields().Values.ToList(), null, Hints);
        Assert.Equal(63, inspector.FindRow("Giao hang", info, new Dictionary<int, string> { [1] = "SMP5-20261226-6" }));
        Assert.Equal(5, inspector.FindRow("Giao hang", info, new Dictionary<int, string> { [22] = "2026-11-03" }));
        Assert.Null(inspector.FindRow("Giao hang", info, new Dictionary<int, string> { [1] = "SMP5-20261231-1" }));
    }
}
