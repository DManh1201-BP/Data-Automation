using Idp.Api.Data;
using Idp.Core.Excel;
using Idp.Core.Model;
using Idp.Core.Ocr;
using Microsoft.EntityFrameworkCore;

namespace Idp.Api.Services;

/// <param name="Mode">"documents": one row per document; "rows": one row per table line, with the document's fields repeated.</param>
public sealed record ExportRequest(Guid WorkbookId, string Sheet, int HeaderRow, string TypeId, string Mode, Dictionary<int, string> Mapping, List<Guid> DocumentIds);

public sealed class ExportService
{
    private readonly AppDb _db;
    private readonly FileStore _files;
    private readonly ProfileCatalog _catalog;

    public ExportService(AppDb db, FileStore files, ProfileCatalog catalog) => (_db, _files, _catalog) = (db, files, catalog);

    public async Task<Workbook> UploadAsync(string fileName, byte[] content, CancellationToken ct)
    {
        var name = Path.GetFileName(fileName);
        var extension = FileKind.Extension(content, name);
        if (extension is not (".xlsx" or ".xlsm")) throw new UserException("Sổ Excel phải là file .xlsx hoặc .xlsm.");
        Open(content);
        var workbook = new Workbook { FileName = name, SizeBytes = content.Length };
        workbook.StoredName = workbook.Id.ToString("N") + extension;
        await File.WriteAllBytesAsync(_files.Workbook(workbook.StoredName), content, ct);
        _db.Workbooks.Add(workbook);
        await _db.SaveChangesAsync(ct);
        return workbook;
    }

    public async Task<Workbook> FindAsync(Guid id, CancellationToken ct) =>
        await _db.Workbooks.FindAsync(new object[] { id }, ct) ?? throw new UserException("Không tìm thấy file Excel.", 404);

    public async Task<IReadOnlyList<string>> SheetsAsync(Guid id, CancellationToken ct) => Open(await BytesAsync(id, ct)).Sheets.Select(s => s.Name).ToList();

    public async Task<SheetInfo> InspectAsync(Guid id, string sheet, string typeId, int? headerRow, CancellationToken ct)
    {
        var package = Open(await BytesAsync(id, ct));
        return Inspect(package, sheet, typeId, headerRow);
    }

    public SheetInfo Inspect(XlsxPackage package, string sheet, string typeId, int? headerRow)
    {
        var fields = FieldsOf(Profile(typeId)).Values.ToList();
        // Any register can have a numbering column, even when the document type has no table.
        if (fields.All(f => f.Name != "stt")) fields.Add(new FieldDef { Name = "stt", Label = "STT", Type = "integer", Aliases = { "stt", "tt", "số thứ tự" } });
        var hints = Profile(typeId).RegisterHints.GetValueOrDefault(sheet);
        return Guard(() => new SheetInspector(package).Inspect(sheet, fields, headerRow, hints));
    }

    /// <summary>The rows exactly as they would be written, for the preview and for the real export.</summary>
    public async Task<List<Dictionary<string, string?>>> RecordsAsync(string typeId, string mode, List<Guid> ids, CancellationToken ct)
    {
        var profile = Profile(typeId);
        if (mode is not ("documents" or "rows")) throw new UserException("Kiểu xuất không hợp lệ.");
        if (mode == "rows" && profile.Table is null) throw new UserException("Loại tài liệu này không có bảng.");
        var documents = await _db.Documents.AsNoTracking().Include(d => d.Fields).Include(d => d.Rows).AsSplitQuery()
            .Where(d => ids.Contains(d.Id)).OrderBy(d => d.CreatedAt).ToListAsync(ct);
        if (documents.Count == 0 || documents.Count != ids.Distinct().Count()) throw new UserException("Có tài liệu không còn tồn tại, hãy tải lại trang.");
        if (documents.Any(d => d.TypeId != typeId)) throw new UserException("Các tài liệu phải cùng một loại.");
        if (documents.FirstOrDefault(d => d.Status is not (DocumentStatus.Approved or DocumentStatus.Exported)) is { } open) throw new UserException($"\"{open.FileName}\" chưa được duyệt.", 409);

        var twins = documents.Where(d => d.DuplicateKey is not null).GroupBy(d => d.DuplicateKey).FirstOrDefault(g => g.Count() > 1)?.Take(2).ToList();
        if (twins is not null) throw new UserException($"\"{twins[0].FileName}\" và \"{twins[1].FileName}\" là cùng một chứng từ. Hãy chỉ chọn một bản.", 409);

        var records = new List<Dictionary<string, string?>>();
        foreach (var d in documents)
        {
            var common = d.Fields.ToDictionary(f => f.Name, f => f.Value);
            if (mode == "documents") { records.Add(common); continue; }
            foreach (var row in d.Rows.OrderBy(r => r.Position).Select(r => Json.Read<RowValue>(r.CellsJson)))
            {
                var record = new Dictionary<string, string?>(common);
                foreach (var (name, cell) in row.Cells) record[name] = cell.Value;
                records.Add(record);
            }
        }
        return records;
    }

    public async Task<(Export Export, Workbook Result, AppendReport Report)> ExportAsync(ExportRequest r, CancellationToken ct)
    {
        var source = await FindAsync(r.WorkbookId, ct);
        var fields = FieldsOf(Profile(r.TypeId));
        if (r.Mapping.Values.FirstOrDefault(v => v != "#" && !fields.ContainsKey(v)) is { } unknown) throw new UserException($"Không có trường \"{unknown}\".");
        var records = await RecordsAsync(r.TypeId, r.Mode, r.DocumentIds, ct);
        var bytes = await File.ReadAllBytesAsync(_files.Workbook(source.StoredName), ct);
        var (output, report) = Guard(() => new XlsxAppender(bytes).Append(new AppendRequest { Sheet = r.Sheet, HeaderRow = r.HeaderRow, Mapping = r.Mapping, Fields = fields, Records = records }));

        // The uploaded file is never changed: every export creates a new version.
        var result = new Workbook { FileName = source.FileName, SizeBytes = output.Length, ParentId = source.Id };
        result.StoredName = result.Id.ToString("N") + Path.GetExtension(source.StoredName);
        await File.WriteAllBytesAsync(_files.Workbook(result.StoredName), output, ct);
        var export = new Export
        {
            SourceWorkbookId = source.Id, ResultWorkbookId = result.Id, Sheet = r.Sheet, TypeId = r.TypeId, MappingJson = Json.Write(r.Mapping), ReportJson = Json.Write(report),
            Items = r.DocumentIds.Distinct().Select(id => new ExportItem { DocumentId = id }).ToList()
        };
        _db.Workbooks.Add(result);
        _db.Exports.Add(export);
        foreach (var d in await _db.Documents.Where(d => r.DocumentIds.Contains(d.Id)).ToListAsync(ct))
        {
            d.Status = DocumentStatus.Exported;
            d.UpdatedAt = DateTime.UtcNow;
            _db.AuditLogs.Add(new AuditLog { DocumentId = d.Id, Action = "export", Detail = $"{source.FileName} / {r.Sheet}" });
        }
        await _db.SaveChangesAsync(ct);
        return (export, result, report);
    }

    private async Task<byte[]> BytesAsync(Guid id, CancellationToken ct) => await File.ReadAllBytesAsync(_files.Workbook((await FindAsync(id, ct)).StoredName), ct);
    public DocProfile Profile(string id) => _catalog.Find(id) ?? throw new UserException("Loại tài liệu không hợp lệ.");
    public static XlsxPackage Open(byte[] bytes) => Guard(() => new XlsxPackage(bytes));

    public static Dictionary<string, FieldDef> FieldsOf(DocProfile p) =>
        p.Fields.Concat(p.Table?.Columns ?? new List<FieldDef>()).DistinctBy(f => f.Name).ToDictionary(f => f.Name);

    public static T Guard<T>(Func<T> action)
    {
        try { return action(); }
        catch (Exception e) when (e is InvalidDataException or ArgumentException) { throw new UserException(e.Message); }
        catch (System.Xml.XmlException) { throw new UserException("File Excel bị hỏng, không đọc được."); }
    }
}
