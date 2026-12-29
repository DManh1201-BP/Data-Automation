using System.Text;
using ExcelDataReader;
using ExcelDataReader.Exceptions;
using Idp.Core.Grid;

namespace Idp.Imaging;

/// <summary>Reads .xls and .xlsb. These formats are supported as input only; registers must be .xlsx or .xlsm.</summary>
public sealed class LegacyWorkbookReader : ILegacyWorkbookReader
{
    public List<GridSheet> Read(byte[] file)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try
        {
            using var reader = ExcelReaderFactory.CreateReader(new MemoryStream(file));
            var sheets = new List<GridSheet>();
            do
            {
                var cells = new List<GridCell>();
                for (var row = 1; reader.Read() && row <= GridReaders.MaxRows; row++)
                    for (var c = 0; c < Math.Min(reader.FieldCount, GridReaders.MaxColumns); c++)
                    {
                        var cell = reader.GetValue(c) switch
                        {
                            null => null,
                            double d when Math.Abs(d) < 1e15 => GridReaders.Number(row, c + 1, (decimal)d),
                            int i => GridReaders.Number(row, c + 1, i),
                            DateTime t => GridReaders.Date(row, c + 1, t),
                            var other => new GridCell(row, c + 1, other.ToString()!.Trim())
                        };
                        if (cell is not null && cell.Text.Length > 0) cells.Add(cell);
                    }
                sheets.Add(new GridSheet(reader.Name ?? "", !string.Equals(reader.VisibleState ?? "visible", "visible", StringComparison.OrdinalIgnoreCase), cells));
            } while (reader.NextResult());
            return sheets;
        }
        catch (InvalidPasswordException) { throw new InvalidDataException("File Excel đang đặt mật khẩu. Hãy bỏ mật khẩu rồi tải lại."); }
        catch (ExcelReaderException) { throw new InvalidDataException("Không đọc được file Excel này."); }
    }
}
