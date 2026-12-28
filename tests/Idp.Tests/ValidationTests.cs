using Idp.Core.Ai;
using Idp.Core.Extraction;
using Idp.Core.Model;
using Idp.Core.Validation;
using Xunit;

namespace Idp.Tests;

public class ValidationTests
{
    private static readonly DocProfile Invoice = Repo.Catalog.Find("invoice")!;
    private static FieldValue V(string name, string? value, double confidence = 1) => new() { Name = name, Value = value, Confidence = confidence };

    private static List<FieldValue> GoodFields() => new()
    {
        V("invoiceNumber", "00000001"), V("invoiceSeries", "1C26TAA"), V("issueDate", "2026-01-05"), V("sellerName", "Công ty Mẫu A"), V("sellerTaxCode", "0350412056"),
        V("buyerName", "Công ty Mẫu B"), V("buyerTaxCode", "0304269997"), V("subtotal", "300000"), V("vatRate", "10"), V("vatAmount", "30000"), V("totalAmount", "330000")
    };

    private static RowValue Row(string name, string quantity, string price, string amount)
    {
        var r = new RowValue();
        foreach (var v in new[] { V("itemName", name), V("unit", "Cái"), V("quantity", quantity), V("unitPrice", price), V("amount", amount) }) r.Cells[v.Name] = v;
        return r;
    }

    private static List<RowValue> GoodRows() => new() { Row("Bút", "10", "10000", "100000"), Row("Sổ", "4", "50000", "200000") };

    [Fact]
    public void Clean_invoice_has_no_issues() => Assert.Empty(DocumentValidator.Validate(Invoice, GoodFields(), GoodRows()));

    [Fact]
    public void Missing_required_field_blocks_approval()
    {
        var f = GoodFields();
        f[0].Value = null;
        Assert.Contains(DocumentValidator.Validate(Invoice, f, GoodRows()), i => i is { Severity: "error", Code: "required", Field: "invoiceNumber" });
    }

    [Fact]
    public void Wrong_amount_is_reported_with_a_suggestion()
    {
        var rows = GoodRows();
        rows[0].Cells["amount"].Value = "110000";
        var issue = Assert.Single(DocumentValidator.Validate(Invoice, GoodFields(), rows), i => i.Code == "arithmetic.row");
        Assert.Equal("100000", issue.Suggestion);
        Assert.Equal(0, issue.Row);
    }

    [Fact]
    public void Wrong_total_is_reported()
    {
        var f = GoodFields();
        f[^1].Value = "333000";
        Assert.Contains(DocumentValidator.Validate(Invoice, f, GoodRows()), i => i is { Code: "arithmetic.total", Field: "totalAmount", Suggestion: "330000" });
    }

    [Fact]
    public void Repeated_row_and_low_confidence_are_warnings()
    {
        var rows = GoodRows();
        rows.Add(Row("Bút", "10", "10000", "100000"));
        var f = GoodFields();
        f[7].Value = "400000"; f[9].Value = "40000"; f[10].Value = "440000"; f[3].Confidence = 0.4;
        var issues = DocumentValidator.Validate(Invoice, f, rows);
        Assert.All(issues, i => Assert.Equal("warning", i.Severity));
        Assert.Contains(issues, i => i.Code == "duplicate.row");
        Assert.Contains(issues, i => i is { Code: "confidence", Field: "sellerName" });
    }

    [Theory]
    [InlineData("0350412056", true)]
    [InlineData("0350412057", false)]
    public void Tax_code_check_digit(string code, bool ok) => Assert.Equal(ok, DocumentValidator.TaxCodeChecksumOk(code));

    [Fact]
    public void Duplicate_key_ignores_case_and_needs_all_parts()
    {
        var f = GoodFields();
        Assert.Equal("invoice|0350412056|1c26taa|00000001", DocumentValidator.DuplicateKey(Invoice, f));
        f[1].Value = null;
        Assert.Null(DocumentValidator.DuplicateKey(Invoice, f));
    }

    [Fact]
    public void Row_numbers_are_completed_only_when_most_of_them_agree()
    {
        List<RowValue> Rows(params string?[] n) => n.Select(x => { var r = new RowValue(); r.Cells["stt"] = V("stt", x); return r; }).ToList();
        var good = Rows("1", null, "3", "9");
        DocumentExtractor.RepairRowNumbers(Invoice, good);
        Assert.Equal(new[] { "1", "2", "3", "4" }, good.Select(r => r.Get("stt")));
        var bad = Rows("7", null, "2", null);
        DocumentExtractor.RepairRowNumbers(Invoice, bad);
        Assert.Null(bad[1].Get("stt"));
    }

    [Fact]
    public void Ai_value_must_occur_in_the_document()
    {
        var result = new ExtractionResult { RawText = "Tổng thanh toán 330.000", Fields = { new FieldValue { Name = "totalAmount" }, new FieldValue { Name = "subtotal" } } };
        var missing = Invoice.Fields.Where(f => f.Name is "totalAmount" or "subtotal").ToList();
        var filled = AiExtractor.Apply("```json\n{\"totalAmount\":\"330.000\",\"subtotal\":\"999.999\"}\n```", missing, result);
        Assert.Equal(1, filled);
        Assert.Equal("330000", result.Get("totalAmount"));
        Assert.Null(result.Get("subtotal"));
    }
}
