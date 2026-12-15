using Findy.ConfigurationService.Hosting;

var builder = WebApplication.CreateBuilder(args);

var startupConfig = StartupConfiguration.StartupConfiguration.Load();
if (startupConfig?.ConfigurationService != null)
{
    // TODO: 
    // Currently we do not have an SSL certificate mechanism, so we need to use http.
    // 监听配置（HTTP/2，无 TLS）与内嵌托管模式共用同一实现。
    builder.WebHost.ConfigureKestrel(serverOptions =>
        serverOptions.ListenConfigurationGrpc(startupConfig.ConfigurationService.IpAddress, startupConfig.ConfigurationService.Port));
}

if (startupConfig?.LoggingService?.LogFolder != null)
{
    builder.Logging.AddFile(startupConfig.LoggingService.LogFolder + "/ConfigurationService.log");
    //builder.Logging.AddFile(startupConfig.LoggingService.LogFolder + "/ConfigurationService.log", isJson: true);
}

// Additional configuration is required to successfully run gRPC on macOS.
// For instructions on how to configure Kestrel and gRPC clients on macOS, visit https://go.microsoft.com/fwlink/?linkid=2099682

// Add services to the container.
builder.Services.AddConfigurationGrpcServer();

var app = builder.Build();

// Configure the HTTP request pipeline.
app.MapConfigurationGrpcServer();

app.Run();
