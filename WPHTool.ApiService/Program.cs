using PMI.WPHTool.Api;
using PMI.WPHTool.Api.Configuration;

// WPHTool Web API 独立后端服务宿主。
// 与 WPHTool 插件内嵌 Kestrel 共用 PMI.WPHTool.Api 的同一套装配入口，
// 差异只在于：进程独立、监听固定端口、启用 CORS。
var builder = WebApplication.CreateBuilder(args);

// wph-settings.json: defaults come from the embedded resource of PMI.WPHTool.Api,
// a config/wph-settings.json next to the exe overrides it on site.
builder.Configuration.AddWphSettings(AppContext.BaseDirectory);
builder.Configuration.AddEnvironmentVariables();

// 控制器、业务服务、后台探针、JSON 契约、机台配置种子全部由共享类库注册。
builder.Services.AddWphApiServices(builder.Configuration);

var app = builder.Build();

// 独立部署时前端/客户端与服务通常不同源，这里启用跨源策略。
app.UseWphApi(enableCors: true);

app.MapGet("/", () => Results.Json(new
{
    service = "PMI.WPHTool.ApiService",
    runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
    health = "/actuator/health",
    machines = "/api/config/machines",
    spans = "/api/spans",
    processId = Environment.ProcessId
}));

app.Run();
