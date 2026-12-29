using Idp.Api.Data;
using Idp.Api.Endpoints;
using Idp.Api.Services;
using Idp.Core.Ai;
using Idp.Core.Extraction;
using Idp.Core.Imaging;
using Idp.Core.Model;
using Idp.Core.Ocr;
using Idp.Imaging;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true);
var settings = builder.Configuration.GetSection("Idp");

var root = settings["Root"] is { Length: > 0 } configured ? Path.GetFullPath(configured) : FindRoot(builder.Environment.ContentRootPath);
var dataFolder = settings["DataFolder"] is { Length: > 0 } custom ? Path.GetFullPath(custom) : Path.Combine(root, "data");
var maxUpload = settings.GetValue("MaxUploadMb", 25) * 1024L * 1024L;
var files = new FileStore(dataFolder);
var tools = ToolLocator.Locate(root, settings["TesseractPath"], settings["PopplerBin"]);
var ai = settings.GetSection("Ai").Get<AiOptions>() ?? new AiOptions();
ai.ApiKey = Environment.GetEnvironmentVariable("IDP_AI_KEY");

builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = maxUpload);
builder.Services.Configure<FormOptions>(f => f.MultipartBodyLengthLimit = maxUpload);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Encoder = Json.Options.Encoder);
builder.Services.AddDbContext<AppDb>(o => o.UseSqlite($"Data Source={Path.Combine(dataFolder, "idp.db")}"));
builder.Services.AddSingleton(files);
builder.Services.AddSingleton(tools);
builder.Services.AddSingleton(ai);
builder.Services.AddSingleton(ProfileCatalog.Load(Path.Combine(root, "config", "profiles")));
builder.Services.AddSingleton<IOcrEngine>(new TesseractOcr(tools));
builder.Services.AddSingleton<IImageCodec, SkiaImageCodec>();
builder.Services.AddSingleton<Idp.Core.Grid.ILegacyWorkbookReader, LegacyWorkbookReader>();
builder.Services.AddSingleton<DocumentReader>();
builder.Services.AddSingleton<DocumentExtractor>();
builder.Services.AddSingleton<ProcessingQueue>();
builder.Services.AddHttpClient<AiExtractor>(c => c.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddScoped<DocumentService>();
builder.Services.AddScoped<ExportService>();
builder.Services.AddScoped<RegisterService>();
builder.Services.AddHostedService<ProcessingWorker>();

var app = builder.Build();
using (var scope = app.Services.CreateScope()) scope.ServiceProvider.GetRequiredService<AppDb>().Prepare();

app.UseExceptionHandler(handler => handler.Run(async context =>
{
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    var (status, message) = error switch
    {
        UserException u => (u.Status, u.Message),
        BadHttpRequestException b => (b.StatusCode, b.StatusCode == 413 ? $"File vượt quá {maxUpload / 1024 / 1024} MB." : "Yêu cầu không hợp lệ."),
        InvalidDataException => (400, $"File không hợp lệ hoặc vượt quá {maxUpload / 1024 / 1024} MB."),
        _ => (500, "Máy chủ gặp lỗi. Hãy thử lại.")
    };
    context.Response.StatusCode = status;
    await context.Response.WriteAsJsonAsync(new { message });
}));

// There is no sign-in yet, so state-changing requests are accepted only from this application's own pages.
app.Use(async (context, next) =>
{
    var origin = context.Request.Headers.Origin.ToString();
    if (!HttpMethods.IsGet(context.Request.Method) && origin.Length > 0 && Uri.TryCreate(origin, UriKind.Absolute, out var from) && !from.IsLoopback)
        throw new UserException("Yêu cầu từ trang khác bị từ chối.", 403);
    context.Response.Headers.XContentTypeOptions = "nosniff";
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapApi();
app.Map("/api/{**rest}", () => Results.NotFound(new { message = "Không có địa chỉ này." }));
app.MapFallbackToFile("index.html");

if (tools.Tesseract is null || tools.PdfToPpm is null) app.Logger.LogWarning("Thiếu Tesseract hoặc Poppler. Hãy chạy scripts/setup.bat.");
app.Run();

static string FindRoot(string start)
{
    for (var d = new DirectoryInfo(start); d is not null; d = d.Parent)
        if (Directory.Exists(Path.Combine(d.FullName, "config", "profiles"))) return d.FullName;
    throw new InvalidOperationException("Không tìm thấy thư mục config/profiles.");
}

public partial class Program { }
