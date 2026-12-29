using Idp.Api.Data;
using Idp.Core.Excel;
using Idp.Core.Ocr;
using Microsoft.EntityFrameworkCore;

namespace Idp.Api.Services;

public sealed record RegisterProbe(string Path, string TypeId, string? Sheet, int? HeaderRow);
public sealed record RegisterProbeResult(string Path, IReadOnlyList<string> Sheets, SheetInfo Info);
public sealed record RegisterRequest(string Name, string Path, string Sheet, int HeaderRow, string TypeId, string Mode, Dictionary<int, string> Mapping);
public sealed record RegisterWrite(List<Guid> DocumentIds);

/// <summary>Adds approved documents to one Excel file that stays in its own folder on this computer.</summary>
public sealed class RegisterService
{
    private readonly AppDb _db;
    private readonly FileStore _files;
    private readonly ExportService _exports;

    public RegisterService(AppDb db, FileStore files, ExportService exports) => (_db, _files, _exports) = (db, files, exports);

    public async Task<object> ListAsync(CancellationToken ct)
    {
        var list = await _db.Registers.AsNoTracking().OrderBy(r => r.Name).ToListAsync(ct);
        return list.Select(r => new { r.Id, r.Name, r.FilePath, r.Sheet, r.TypeId, r.Mode, r.LastWrittenAt, exists = File.Exists(r.FilePath) });
    }

    public async Task<RegisterProbeResult> InspectAsync(RegisterProbe probe, CancellationToken ct)
    {
        var path = CleanPath(probe.Path);
        await using var file = OpenFile(path, write: false);
        var package = ExportService.Open(await ReadAsync(file, ct));
        var sheets = package.Sheets.Select(s => s.Name).ToList();
        return new RegisterProbeResult(path, sheets, _exports.Inspect(package, probe.Sheet ?? sheets[0], probe.TypeId, probe.HeaderRow));
    }

    public async Task<object> AddAsync(RegisterRequest r, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.Name)) throw new UserException("Hãy đặt tên cho sổ.");
        if (r.Mapping.Count == 0) throw new UserException("Chưa ghép cột nào.");
        if (r.Mode is not ("documents" or "rows")) throw new UserException("Kiểu ghi không hợp lệ.");
        var profile = _exports.Profile(r.TypeId);
        if (r.Mode == "rows" && profile.Table is null) throw new UserException("Loại tài liệu này không có bảng.");
        var fields = ExportService.FieldsOf(profile);
        if (r.Mapping.Values.FirstOrDefault(v => v != "#" && !fields.ContainsKey(v)) is { } unknown) throw new UserException($"Không có trường \"{unknown}\".");
        var probe = await InspectAsync(new RegisterProbe(r.Path, r.TypeId, r.Sheet, r.HeaderRow), ct);
        if (await _db.Registers.AnyAsync(x => x.FilePath == probe.Path && x.Sheet == r.Sheet && x.TypeId == r.TypeId, ct)) throw new UserException("Sổ này đã được liên kết.", 409);

        var register = new Register
        {
            Name = r.Name.Trim(), FilePath = probe.Path, Sheet = r.Sheet, HeaderRow = r.HeaderRow, TypeId = r.TypeId, Mode = r.Mode, MappingJson = Json.Write(r.Mapping),
            HeadersJson = Json.Write(probe.Info.Columns.Where(c => r.Mapping.ContainsKey(c.Number)).ToDictionary(c => c.Number, c => c.Header))
        };
        _db.Registers.Add(register);
        await _db.SaveChangesAsync(ct);
        return new { register.Id };
    }

    public async Task RemoveAsync(Guid id, CancellationToken ct)
    {
        _db.Registers.Remove(await FindAsync(id, ct)); // only the link; the Excel file stays where it is
        await _db.SaveChangesAsync(ct);
    }

    public async Task<object> WriteAsync(Guid id, List<Guid> documentIds, CancellationToken ct)
    {
        var register = await FindAsync(id, ct);
        var documents = await _db.Documents.Where(d => documentIds.Contains(d.Id)).ToListAsync(ct);
        if (documents.FirstOrDefault(d => d.Status == DocumentStatus.Exported) is { } done) throw new UserException($"\"{done.FileName}\" đã được ghi trước đó.", 409);
        var keys = documents.Where(d => d.DuplicateKey is not null).Select(d => d.DuplicateKey).ToList();
        var twin = await _db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Status == DocumentStatus.Exported && keys.Contains(d.DuplicateKey), ct);
        if (twin is not null) throw new UserException($"Tài liệu này trùng với \"{twin.FileName}\" đã được ghi trước đó.", 409);
        var records = await _exports.RecordsAsync(register.TypeId, register.Mode, documentIds, ct);
        var mapping = Json.Read<Dictionary<int, string>>(register.MappingJson);

        // Held exclusively from reading to writing, so nobody's changes in between can be lost.
        await using var file = OpenFile(register.FilePath, write: true);
        var before = await ReadAsync(file, ct);
        var package = ExportService.Open(before);
        var info = _exports.Inspect(package, register.Sheet, register.TypeId, register.HeaderRow);
        CheckHeadings(register, info);
        CheckNotEntered(register, package, info, mapping, records);
        var (after, report) = ExportService.Guard(() => new XlsxAppender(before).Append(new AppendRequest
        {
            Sheet = register.Sheet, HeaderRow = register.HeaderRow, Mapping = mapping, Records = records, Fields = ExportService.FieldsOf(_exports.Profile(register.TypeId))
        }));

        var name = Path.GetFileName(register.FilePath);
        var backup = await KeepAsync(name, before, null, ct);
        var result = await KeepAsync(name, after, backup.Id, ct);
        _db.Exports.Add(new Export
        {
            SourceWorkbookId = backup.Id, ResultWorkbookId = result.Id, Sheet = register.Sheet, TypeId = register.TypeId, MappingJson = register.MappingJson, ReportJson = Json.Write(report),
            Items = documents.Select(d => new ExportItem { DocumentId = d.Id }).ToList()
        });
        foreach (var d in documents)
        {
            d.Status = DocumentStatus.Exported;
            d.UpdatedAt = DateTime.UtcNow;
            _db.AuditLogs.Add(new AuditLog { DocumentId = d.Id, Action = "export", Detail = $"{register.Name}, dòng {report.FirstRow}{(report.LastRow > report.FirstRow ? $" đến {report.LastRow}" : "")}" });
        }
        register.LastWrittenAt = DateTime.UtcNow;

        // The database is confirmed only after the file has been written.
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        await _db.SaveChangesAsync(ct);
        try
        {
            file.Position = 0;
            await file.WriteAsync(after, CancellationToken.None);
            file.SetLength(after.Length);
            await file.FlushAsync(CancellationToken.None);
        }
        catch (IOException)
        {
            throw new UserException($"Không ghi được vào sổ. Bản trước khi ghi nằm ở {_files.Workbook(backup.StoredName)}.", 500);
        }
        await transaction.CommitAsync(CancellationToken.None);
        return new { register.Name, register.FilePath, backupId = backup.Id, report };
    }

    private async Task<Register> FindAsync(Guid id, CancellationToken ct) =>
        await _db.Registers.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new UserException("Không tìm thấy sổ này.", 404);

    private async Task<Workbook> KeepAsync(string name, byte[] content, Guid? parent, CancellationToken ct)
    {
        var w = new Workbook { FileName = name, SizeBytes = content.Length, ParentId = parent };
        w.StoredName = w.Id.ToString("N") + Path.GetExtension(name).ToLowerInvariant();
        await File.WriteAllBytesAsync(_files.Workbook(w.StoredName), content, ct);
        _db.Workbooks.Add(w);
        return w;
    }

    private static void CheckHeadings(Register register, SheetInfo info)
    {
        foreach (var (column, header) in Json.Read<Dictionary<int, string>>(register.HeadersJson))
            if (info.Columns.FirstOrDefault(c => c.Number == column)?.Header != header)
                throw new UserException($"Cột {CellRef.ColumnName(column)} trong sổ không còn là \"{header}\". Hãy bỏ liên kết rồi ghép cột lại.", 409);
    }

    /// <summary>The register may already contain the document because somebody typed it in by hand.</summary>
    private void CheckNotEntered(Register register, XlsxPackage package, SheetInfo info, Dictionary<int, string> mapping, List<Dictionary<string, string?>> records)
    {
        var key = _exports.Profile(register.TypeId).DuplicateKey;
        var columns = key.Select(k => mapping.FirstOrDefault(m => m.Value == k)).ToList();
        if (key.Count == 0 || columns.Any(c => c.Value is null)) return;
        var inspector = new SheetInspector(package);
        var seen = new HashSet<string>();
        foreach (var record in records)
        {
            var expected = columns.Where(c => !string.IsNullOrWhiteSpace(record.GetValueOrDefault(c.Value))).ToDictionary(c => c.Key, c => record[c.Value]!);
            if (expected.Count != columns.Count || !seen.Add(string.Join('|', expected.Values))) continue;
            if (inspector.FindRow(register.Sheet, info, expected) is { } row)
                throw new UserException($"{string.Join(", ", expected.Values)} đã có trong sổ ở dòng {row}, nên chưa ghi gì.", 409);
        }
    }

    /// <summary>Accepts a path copied from Windows Explorer, which comes in quotation marks.</summary>
    private static string CleanPath(string? path)
    {
        var p = (path ?? "").Trim().Trim('"').Trim();
        if (p.Length == 0) throw new UserException("Hãy nhập đường dẫn của file Excel.");
        if (!Path.IsPathFullyQualified(p)) throw new UserException("Cần đường dẫn đầy đủ, ví dụ D:\\NhanSu\\nghi-phep.xlsx.");
        if (Path.GetExtension(p).ToLowerInvariant() is not (".xlsx" or ".xlsm")) throw new UserException("Sổ Excel phải là file .xlsx hoặc .xlsm. Với file .xls, hãy mở bằng Excel và lưu lại thành .xlsx.");
        return Path.GetFullPath(p);
    }

    private static FileStream OpenFile(string path, bool write)
    {
        if (!File.Exists(path)) throw new UserException($"Không tìm thấy file {path}.", 404);
        try
        {
            return write
                ? new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }
        catch (IOException) { throw new UserException("Sổ đang được mở trong Excel. Hãy lưu và đóng file rồi thử lại.", 409); }
        catch (UnauthorizedAccessException) { throw new UserException("File chỉ cho đọc hoặc bạn không có quyền ghi vào file này.", 409); }
    }

    private static async Task<byte[]> ReadAsync(FileStream file, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        file.Position = 0;
        await file.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        return FileKind.IsZip(bytes) ? bytes : throw new UserException("Đây không phải là file Excel hợp lệ, hoặc file đang đặt mật khẩu.");
    }
}
