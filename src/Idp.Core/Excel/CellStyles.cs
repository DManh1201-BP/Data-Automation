using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Idp.Core.Excel;

/// <summary>Tells which cell styles show a date.</summary>
public sealed class CellStyles
{
    private readonly List<bool> _dates = new();

    public CellStyles(XlsxPackage package)
    {
        var m = XlsxPackage.Main;
        var path = package.Relations(package.WorkbookPath).FirstOrDefault(r => r.Type.EndsWith("/styles", StringComparison.Ordinal))?.Target;
        if (path is null || !package.Has(path)) return;
        var root = package.Xml(path).Root!;
        var codes = new Dictionary<int, string>();
        foreach (var f in root.Elements(m + "numFmts").Elements(m + "numFmt")) codes[(int?)f.Attribute("numFmtId") ?? 0] = (string?)f.Attribute("formatCode") ?? "";
        foreach (var xf in root.Elements(m + "cellXfs").Elements(m + "xf"))
        {
            var id = (int?)xf.Attribute("numFmtId") ?? 0;
            _dates.Add(IsDateFormat(id, codes.GetValueOrDefault(id)));
        }
    }

    public bool IsDate(string? style) => int.TryParse(style, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i < _dates.Count && _dates[i];

    public static bool IsDateFormat(int id, string? code) =>
        id is >= 14 and <= 17 or 22 or >= 27 and <= 31 or 36 or >= 50 and <= 58
        || (code is not null && Regex.IsMatch(Regex.Replace(code, "\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.", ""), "[dy]", RegexOptions.IgnoreCase));
}
