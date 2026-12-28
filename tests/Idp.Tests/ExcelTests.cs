using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Idp.Core.Excel;
using Idp.Core.Model;
using Xunit;

namespace Idp.Tests;

public class ExcelTests
{
    private static readonly XNamespace M = XlsxPackage.Main;

    [Theory]
    [InlineData("SUM(G5:G9)", "SUM(G5:G12)")]
    [InlineData("G10+I10", "G13+I13")]
    [InlineData("ROUND(G5*H5/100,0)", "ROUND(G5*H5/100,0)")]
    [InlineData("LOG10(G10)&\"G10\"", "LOG10(G13)&\"G10\"")]
    [InlineData("SUM($J$5:$J$9)*Khac!J10", "SUM($J$5:$J$12)*Khac!J10")]
    [InlineData("'S 1'!B10+Table1[[#All],[J10]]", "'S 1'!B13+Table1[[#All],[J10]]")]
    [InlineData("SUM(10:10)", "SUM(13:13)")]
    public void Formulas_follow_inserted_rows(string before, string after)
    {
        var shift = new RowShift("S 1", 10, 3, new[] { 9 }, 12, 4);
        Assert.Equal(after, FormulaShifter.Shift(before, "S 1", shift));
    }

    [Theory]
    [InlineData("G5*$H$1+I$5+$J5", "G8*$H$1+I$5+$J8")]
    [InlineData("SUM(A1:B2)", "SUM(A4:B5)")]
    public void Copied_formulas_keep_absolute_rows(string before, string after) => Assert.Equal(after, FormulaShifter.CopyTo(before, 3));

    private static Dictionary<string, FieldDef> Fields(string profile)
    {
        var p = Repo.Catalog.Find(profile)!;
        return p.Fields.Concat(p.Table?.Columns ?? new List<FieldDef>()).DistinctBy(f => f.Name).ToDictionary(f => f.Name);
    }

    private static Dictionary<string, string?> Invoice(int n) => new()
    {
        ["invoiceNumber"] = $"{n:00000000}", ["invoiceSeries"] = "1C26TBB", ["issueDate"] = "2026-02-05", ["sellerName"] = "=1+1", ["sellerTaxCode"] = "0350412056",
        ["subtotal"] = "1000000", ["vatRate"] = "10", ["vatAmount"] = "999", ["totalAmount"] = "999"
    };

    private static (byte[] File, AppendReport Report) AppendInvoices(int count)
    {
        var file = Repo.Template("bang-ke-hoa-don.xlsx");
        var fields = Fields("invoice");
        var info = new SheetInspector(new XlsxPackage(file)).Inspect("Bảng kê", fields.Values.ToList());
        Assert.Equal((4, 6, 10), (info.HeaderRow, info.LastDataRow, info.TotalRow ?? 0));
        var mapping = info.Columns.Where(c => c.Suggested is not null).ToDictionary(c => c.Number, c => c.Suggested!);
        mapping[1] = "#";
        Assert.Equal("sellerTaxCode", mapping[6]);
        Assert.False(mapping.ContainsKey(9)); // calculated column
        return new XlsxAppender(file).Append(new AppendRequest { Sheet = "Bảng kê", HeaderRow = 4, Mapping = mapping, Fields = fields, Records = Enumerable.Range(1, count).Select(Invoice).ToList() });
    }

    private static XElement Cell(XlsxPackage p, int sheet, string reference) =>
        p.Xml(p.Sheets[sheet].Path).Descendants(M + "c").Single(c => (string?)c.Attribute("r") == reference);
    private static string Formula(XlsxPackage p, int sheet, string reference) => Cell(p, sheet, reference).Element(M + "f")!.Value;

    [Fact]
    public void Prepared_blank_rows_are_filled_first()
    {
        var (file, report) = AppendInvoices(3);
        Assert.Equal((7, 9, 0), (report.FirstRow, report.LastRow, report.RowsInserted));
        Assert.Equal(report.FormulasBefore, report.FormulasAfter);
        var p = new XlsxPackage(file);
        Assert.Equal("SUM(G5:G9)", Formula(p, 0, "G10"));
        Assert.Equal("3", Cell(p, 0, "A7").Element(M + "v")!.Value);
    }

    [Fact]
    public void Rows_are_inserted_above_the_total_and_everything_follows()
    {
        var (file, report) = AppendInvoices(6);
        Assert.Equal((7, 12, 3), (report.FirstRow, report.LastRow, report.RowsInserted));
        var p = new XlsxPackage(file);
        Assert.Equal("SUM(G5:G12)", Formula(p, 0, "G13"));
        Assert.Equal("ROUND(G12*H12/100,0)", Formula(p, 0, "I12"));
        Assert.Equal("COUNTA('Bảng kê'!B5:B12)", Formula(p, 1, "B2"));
        Assert.Equal("IF('Bảng kê'!G13=0,0,'Bảng kê'!I13/'Bảng kê'!G13)", Formula(p, 1, "B4"));
        var sheet = p.Xml(p.Sheets[0].Path).Root!;
        Assert.Contains(sheet.Descendants(M + "mergeCell"), m => (string?)m.Attribute("ref") == "A13:F13");
        Assert.Equal("J5:J12", (string?)sheet.Element(M + "conditionalFormatting")!.Attribute("sqref"));
        Assert.Equal("$J$13*0.5", sheet.Descendants(M + "formula").First().Value);
        Assert.Equal("H5:H12", (string?)sheet.Descendants(M + "dataValidation").Single().Attribute("sqref"));
        Assert.Equal("'Bảng kê'!$J$13", p.Xml(p.WorkbookPath).Descendants(M + "definedName").First(n => (string?)n.Attribute("name") == "TongMuaVao").Value);
        Assert.Contains("$J$5:$J$12", Encoding.UTF8.GetString(p.Bytes("xl/charts/chart1.xml")));
        Assert.Equal((string?)Cell(p, 0, "G6").Attribute("s"), (string?)Cell(p, 0, "G12").Attribute("s"));
    }

    [Fact]
    public void Text_is_never_written_as_a_formula_and_codes_keep_zeros()
    {
        var p = new XlsxPackage(AppendInvoices(1).File);
        var seller = Cell(p, 0, "E7");
        Assert.Null(seller.Element(M + "f"));
        Assert.Equal("inlineStr", (string?)seller.Attribute("t"));
        Assert.Equal("0350412056", new SheetInspector(p).Text(Cell(p, 0, "F7")));
    }

    [Fact]
    public void Excel_table_without_total_grows()
    {
        var file = Repo.Template("nhap-xuat-kho.xlsx");
        var fields = Fields("warehouse_slip");
        var info = new SheetInspector(new XlsxPackage(file)).Inspect("Nhập xuất", fields.Values.ToList());
        var mapping = info.Columns.Where(c => c.Suggested is not null).ToDictionary(c => c.Number, c => c.Suggested!);
        mapping[1] = "#";
        var record = new Dictionary<string, string?> { ["slipNumber"] = "PNK0009", ["slipDate"] = "2026-03-01", ["slipType"] = "Nhập", ["itemCode"] = "VT200", ["itemName"] = "Bút", ["unit"] = "Cây", ["quantity"] = "7", ["unitPrice"] = "4500", ["amount"] = "31500" };
        var (output, report) = new XlsxAppender(file).Append(new AppendRequest { Sheet = "Nhập xuất", HeaderRow = info.HeaderRow, Mapping = mapping, Fields = fields, Records = { record, record } });
        Assert.Equal((4, 5, 0), (report.FirstRow, report.LastRow, report.RowsInserted));
        var p = new XlsxPackage(output);
        Assert.Contains("ref=\"A1:J5\"", Encoding.UTF8.GetString(p.Bytes(p.PartNames.Single(n => n.Contains("/tables/")))));
        Assert.Equal("H5*I5", Formula(p, 0, "J5"));
        Assert.Contains("D2:D5", Formula(p, 1, "B1"));
    }

    [Fact]
    public void Untouched_parts_are_identical()
    {
        var before = Read(Repo.Template("bang-ke-hoa-don.xlsx"));
        var (file, report) = AppendInvoices(2);
        var after = Read(file);
        foreach (var (name, bytes) in before)
            if (!report.ChangedParts.Contains(name)) Assert.Equal(bytes, after[name]);
        Assert.Contains("xl/theme/theme1.xml", after.Keys);
        Assert.DoesNotContain("xl/theme/theme1.xml", report.ChangedParts);
    }

    [Fact]
    public void Rejects_a_file_that_is_not_a_workbook() => Assert.ThrowsAny<Exception>(() => new XlsxPackage(Encoding.ASCII.GetBytes("hello")));

    /// <summary>Leaves the results on disk so they can be opened with another program.</summary>
    [Fact]
    public void Write_outputs_for_inspection()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Repo.Root, "artifacts", "excel")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "ledger-filled.xlsx"), AppendInvoices(3).File);
        File.WriteAllBytes(Path.Combine(folder, "ledger-inserted.xlsx"), AppendInvoices(6).File);
    }

    private static Dictionary<string, byte[]> Read(byte[] file)
    {
        using var zip = new ZipArchive(new MemoryStream(file));
        return zip.Entries.ToDictionary(e => e.FullName, e => { using var s = e.Open(); using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); });
    }
}
