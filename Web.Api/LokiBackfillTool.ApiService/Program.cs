using System.Runtime.InteropServices;
using PMI.LokiBackfillTool.Api;
using PMI.LokiBackfillTool.Api.Configuration;

// LokiBackfillTool 独立后端服务宿主：独立进程、固定监听端口、启用 CORS
var builder = WebApplication.CreateBuilder(args);

// config/loki-settings.json：默认值来自 PMI.LokiBackfillTool.Api 的嵌入资源，
// 现场覆盖文件为 {AppContext.BaseDirectory}/config/loki-settings.json，首次运行自动释放。
builder.Configuration.AddLokiSettings(AppContext.BaseDirectory);
builder.Configuration.AddEnvironmentVariables();

// 控制器、业务服务、后台清理、JSON 契约全部由共享类库注册；
// 类库默认的 IArchivePicker 实现即 HeadlessArchivePicker（IsAvailable = false）。
builder.Services.AddLokiApiServices(builder.Configuration);

var app = builder.Build();

// 独立部署时前端/调用方与服务通常不同源，这里启用跨源策略。
app.UseLokiApi(enableCors: true);

app.MapGet("/", () => Results.Json(new
{
    service = "PMI.LokiBackfillTool.ApiService",
    runtime = RuntimeInformation.FrameworkDescription,
    operatingSystem = RuntimeInformation.OSDescription,
    health = "/actuator/health",
    options = "/api/app/options",
    connection = "/api/app/connection",
    picker = "/api/archive/picker-support",
    backfillStatus = "/api/backfill/status",
    headless = true,
    processId = Environment.ProcessId
}));

app.Run();
