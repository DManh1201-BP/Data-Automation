using Idp.Core.Text;
using Xunit;

namespace Idp.Tests;

public class TextTests
{
    [Theory]
    [InlineData("1.250.000", "1250000")]
    [InlineData("1,250,000 đ", "1250000")]
    [InlineData("1.250,5", "1250.5")]
    [InlineData("12,5", "12.5")]
    [InlineData("-110.000.000", "-110000000")]
    [InlineData("~14.000.000", "-14000000")]
    [InlineData("1.25O.000", "1250000")]
    [InlineData("không có", null)]
    public void Reads_vietnamese_numbers(string raw, string? expected) => Assert.Equal(expected, ValueParser.Parse(raw, "money"));

    [Theory]
    [InlineData("Ngày 13 tháng 10 năm 2026", "2026-10-13")]
    [InlineData("Ngay 13 thang 10 nim 2026", "2026-10-13")]
    [InlineData("05/02/2026", "2026-02-05")]
    [InlineData("2026-02-05", "2026-02-05")]
    [InlineData("31/02/2026", null)]
    public void Reads_dates(string raw, string? expected) => Assert.Equal(expected, ValueParser.Parse(raw, "date"));

    [Theory]
    [InlineData("1250.125", "number", "1250.125")]
    [InlineData("0.125", "number", "0.125")]
    [InlineData("abc", "money", "abc")]
    [InlineData("05/02/2026", "date", "2026-02-05")]
    public void User_input_is_not_reinterpreted(string raw, string type, string expected) => Assert.Equal(expected, ValueParser.ParseInput(raw, type));

    [Fact]
    public void Labels_match_without_accents()
    {
        Assert.Equal("donvitinh", TextNorm.Compact("Đơn vị  tính"));
        Assert.True(TextNorm.Similarity(TextNorm.Compact("Mã sô thuê"), TextNorm.Compact("Mã số thuế")) == 1);
        Assert.Equal(0, TextNorm.Similarity("sl", "stt"));
    }
}
