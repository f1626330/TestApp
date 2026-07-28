using Microsoft.AspNetCore.Server.Kestrel.Core;
using Findy.ConfigurationService.Services;

var builder = WebApplication.CreateBuilder(args);

var startupConfig = StartupConfiguration.StartupConfiguration.Load();
if (startupConfig?.ConfigurationService != null)
{
    // TODO: 
    // Currently we do not have an SSL certificate mechanism, so we need to use http.
    builder.WebHost.ConfigureKestrel(serverOptions =>
    {
        serverOptions.ListenLocalhost(startupConfig.ConfigurationService.Port);
        serverOptions.ConfigureEndpointDefaults(listenOptions =>
        {
            listenOptions.Protocols = HttpProtocols.Http2;
        });
    });
}

string _AppDataPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Findy");
builder.Logging.AddFile(_AppDataPath + "/Log/Findy.ConfigurationService-{Date}.log");
//builder.Logging.AddFile("Logs/ConfigurationService-{Date}.log", isJson: true);

// Additional configuration is required to successfully run gRPC on macOS.
// For instructions on how to configure Kestrel and gRPC clients on macOS, visit https://go.microsoft.com/fwlink/?linkid=2099682

// Add services to the container.
builder.Services.AddGrpc();
builder.Services.AddSingleton<ConfigurationService>();

var app = builder.Build();

// Configure the HTTP request pipeline.
app.MapGrpcService<ConfigurationService>();
app.MapGet("/", () => "Communication with gRPC endpoints must be made through a gRPC client. To learn how to create a client, visit: https://go.microsoft.com/fwlink/?linkid=2086909");

app.Run();
