using Idp.Api.Data;
using Idp.Api.Services;
using Idp.Core.Ai;
using Idp.Core.Model;
using Idp.Core.Ocr;
using Microsoft.EntityFrameworkCore;

namespace Idp.Api.Endpoints;

public static class ApiEndpoints
{
    private static string ExcelType(string name) => name.EndsWith(".xlsm", StringComparison.OrdinalIgnoreCase)
        ? "application/vnd.ms-excel.sheet.macroEnabled.12" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public static void MapApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");
        api.MapGet("/system", (ToolPaths tools, AiOptions ai) => new
        {
            tesseract = tools.Tesseract is not null, poppler = tools.PdfToText is not null && tools.PdfToPpm is not null,
            language = File.Exists(Path.Combine(tools.TessData, "vie.traineddata")), ai = ai.IsUsable
        });
        api.MapGet("/profiles", (ProfileCatalog c) => c.All.Select(p => new
        {
            p.Id, p.Name, p.DefaultMode, fields = p.Fields.Select(Describe), columns = p.Table?.Columns.Select(Describe)
        }));
        api.MapGet("/dashboard", DashboardAsync);
        MapDocuments(api.MapGroup("/documents"));
        MapWorkbooks(api);
    }

    private static object Describe(FieldDef f) => new { f.Name, f.Label, f.Type, f.Required };

    private static async Task<object> DashboardAsync(AppDb db, CancellationToken ct)
    {
        var byStatus = await db.Documents.GroupBy(d => d.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var byType = await db.Documents.Where(d => d.TypeId != null).GroupBy(d => d.TypeId!).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var seconds = await db.Documents.Where(d => d.ProcessingSeconds != null).AverageAsync(d => d.ProcessingSeconds, ct);
        return new { byStatus, byType, averageSeconds = seconds };
    }

    private static void MapDocuments(RouteGroupBuilder g)
    {
        g.MapGet("/", async (AppDb db, string? status, string? type, string? q, CancellationToken ct) =>
        {
            var query = db.Documents.AsNoTracking().AsQueryable();
            if (!string.IsNullOrEmpty(status)) query = query.Where(d => d.Status == status);
            if (!string.IsNullOrEmpty(type)) query = query.Where(d => d.TypeId == type);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(d => d.FileName.Contains(q) || d.Fields.Any(f => f.Value != null && f.Value.Contains(q)));
            return await query.OrderByDescending(d => d.CreatedAt).Take(500).Select(d => new
            {
                d.Id, d.FileName, d.Status, d.TypeId, d.TypeConfidence, d.ErrorCount, d.WarningCount, d.FailureReason, d.CreatedAt, d.ProcessingSeconds, d.DuplicateKey
            }).ToListAsync(ct);
        });

        g.MapPost("/", async (HttpRequest request, DocumentService service, CancellationToken ct) =>
        {
            var created = new List<object>();
            var rejected = new List<object>();
            foreach (var file in await FilesAsync(request, ct))
            {
                try { var d = await service.UploadAsync(file.FileName, await BytesAsync(file, ct), ct); created.Add(new { d.Id, d.FileName }); }
                catch (UserException e) { rejected.Add(new { file.FileName, message = e.Message }); }
            }
            return Results.Ok(new { created, rejected });
        });

        g.MapGet("/{id:guid}", async (Guid id, DocumentService s, AppDb db, CancellationToken ct) => await DetailAsync(await s.FindAsync(id, ct), db, ct));
        g.MapPut("/{id:guid}", async (Guid id, EditRequest edit, DocumentService s, AppDb db, CancellationToken ct) => await DetailAsync(await s.EditAsync(id, edit, ct), db, ct));
        g.MapPost("/{id:guid}/approve", async (Guid id, DocumentService s, AppDb db, CancellationToken ct) => await DetailAsync(await s.ApproveAsync(id, ct), db, ct));
        g.MapPost("/{id:guid}/reprocess", async (Guid id, string? typeId, DocumentService s, CancellationToken ct) => { await s.ReprocessAsync(id, typeId, ct); return Results.Accepted(); });
        g.MapDelete("/{id:guid}", async (Guid id, DocumentService s, CancellationToken ct) => { await s.DeleteAsync(id, ct); return Results.NoContent(); });
        g.MapGet("/{id:guid}/pages/{number:int}", (Guid id, int number, FileStore files) =>
            File.Exists(files.Page(id, number)) ? Results.File(files.Page(id, number), "image/jpeg") : Results.NotFound());
        g.MapGet("/{id:guid}/file", async (Guid id, DocumentService s, FileStore files, CancellationToken ct) =>
        {
            var d = await s.FindAsync(id, ct);
            return Results.File(files.Document(d.StoredName), "application/octet-stream", d.FileName);
        });
    }

    private static void MapWorkbooks(RouteGroupBuilder api)
    {
        api.MapGet("/workbooks", async (AppDb db, CancellationToken ct) => await db.Workbooks.AsNoTracking().OrderByDescending(w => w.CreatedAt).Take(100).ToListAsync(ct));
        api.MapPost("/workbooks", async (HttpRequest request, ExportService s, CancellationToken ct) =>
        {
            var file = (await FilesAsync(request, ct)).FirstOrDefault() ?? throw new UserException("Chưa chọn file.");
            return await s.UploadAsync(file.FileName, await BytesAsync(file, ct), ct);
        });
        api.MapGet("/workbooks/{id:guid}/sheets", async (Guid id, ExportService s, CancellationToken ct) => await s.SheetsAsync(id, ct));
        api.MapGet("/workbooks/{id:guid}/inspect", async (Guid id, string sheet, string typeId, int? headerRow, ExportService s, CancellationToken ct) => await s.InspectAsync(id, sheet, typeId, headerRow, ct));
        api.MapGet("/workbooks/{id:guid}/file", async (Guid id, ExportService s, FileStore files, CancellationToken ct) =>
        {
            var w = await s.FindAsync(id, ct);
            var name = w.ParentId is null ? w.FileName : $"{Path.GetFileNameWithoutExtension(w.FileName)}-{w.CreatedAt.ToLocalTime():yyyyMMdd-HHmm}{Path.GetExtension(w.StoredName)}";
            return Results.File(files.Workbook(w.StoredName), ExcelType(w.StoredName), name);
        });

        api.MapGet("/registers", async (RegisterService s, CancellationToken ct) => await s.ListAsync(ct));
        api.MapPost("/registers/inspect", async (RegisterProbe r, RegisterService s, CancellationToken ct) => await s.InspectAsync(r, ct));
        api.MapPost("/registers", async (RegisterRequest r, RegisterService s, CancellationToken ct) => await s.AddAsync(r, ct));
        api.MapDelete("/registers/{id:guid}", async (Guid id, RegisterService s, CancellationToken ct) => { await s.RemoveAsync(id, ct); return Results.NoContent(); });
        api.MapPost("/registers/{id:guid}/write", async (Guid id, RegisterWrite r, RegisterService s, CancellationToken ct) => await s.WriteAsync(id, r.DocumentIds, ct));

        api.MapPost("/exports/preview", async (ExportRequest r, ExportService s, CancellationToken ct) => await s.RecordsAsync(r.TypeId, r.Mode, r.DocumentIds, ct));
        api.MapPost("/exports", async (ExportRequest r, ExportService s, CancellationToken ct) =>
        {
            var (export, result, report) = await s.ExportAsync(r, ct);
            return new { export.Id, workbookId = result.Id, report };
        });
        api.MapGet("/exports", async (AppDb db, CancellationToken ct) =>
        {
            var list = await db.Exports.AsNoTracking().Include(e => e.Items).OrderByDescending(e => e.CreatedAt).Take(200).ToListAsync(ct);
            var names = await db.Workbooks.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.FileName, ct);
            return list.Select(e => new
            {
                e.Id, e.Sheet, e.TypeId, e.CreatedAt, e.ResultWorkbookId, fileName = names.GetValueOrDefault(e.ResultWorkbookId), documents = e.Items.Count,
                report = Json.Read<Idp.Core.Excel.AppendReport>(e.ReportJson)
            });
        });
    }

    private static async Task<object> DetailAsync(Document d, AppDb db, CancellationToken ct) => new
    {
        d.Id, d.FileName, d.Status, d.TypeId, d.TypeConfidence, d.PageCount, d.ErrorCount, d.WarningCount, d.FailureReason, d.ProcessingSeconds, d.CreatedAt,
        fields = d.Fields.Select(DocumentService.ToValue).ToDictionary(f => f.Name),
        rows = d.Rows.OrderBy(r => r.Position).Select(r => Json.Read<RowValue>(r.CellsJson).Cells),
        issues = Json.Read<List<Issue>>(d.IssuesJson),
        history = await db.AuditLogs.AsNoTracking().Where(a => a.DocumentId == d.Id).OrderBy(a => a.Id).Select(a => new { a.Action, a.Detail, a.At }).ToListAsync(ct)
    };

    private static async Task<IReadOnlyList<IFormFile>> FilesAsync(HttpRequest request, CancellationToken ct) =>
        request.HasFormContentType ? (await request.ReadFormAsync(ct)).Files : throw new UserException("Yêu cầu không chứa file.");

    private static async Task<byte[]> BytesAsync(IFormFile file, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }
}
