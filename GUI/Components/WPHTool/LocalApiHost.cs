using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using PMI.WPHTool.Api;

namespace PMI.WPHTool;

/// <summary>
/// Runs the local ASP.NET Core/Kestrel server inside the WPF process.
/// </summary>
public sealed class LocalApiHost : IAsyncDisposable
{
    /// <summary>
    /// Embedded resource prefix produced by WPHTool.csproj
    /// (&lt;LogicalName&gt;WPHTool.WebContent.%(RecursiveDir)%(Filename)%(Extension)&lt;/LogicalName&gt;).
    /// Note: %(RecursiveDir) keeps the Windows directory separator, so resource
    /// names look like "WPHTool.WebContent.css\index.css".
    /// </summary>
    private const string WebContentResourcePrefix = "WPHTool.WebContent.";

    /// <summary>Page served for "/" and for directory-style requests.</summary>
    private const string DefaultDocument = "wph.html";

    private readonly ConcurrentDictionary<string, byte[]> _staticContent =
        new(StringComparer.OrdinalIgnoreCase);

    private WebApplication? _app;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string BaseAddress { get; private set; } = string.Empty;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_app is not null)
                return;

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");

            // WPHTool backend Web API：与静态页面同源，
            // 复用同一 Kestrel 实例，因此不再需要 CORS 与固定 18080 端口。
            builder.Services.AddWphApiServices(builder.Configuration);

            _app = builder.Build();

            // 全局异常中间件 + 业务单例初始化 + 后台探活/清理任务 + 控制器路由。
            _app.UseWphApi();

            // Example REST endpoint.
            _app.MapGet("/api/hello", (string? name) =>
            {
                var displayName = string.IsNullOrWhiteSpace(name)
                    ? "WPF + WebView2"
                    : name.Trim();

                return Results.Ok(new
                {
                    success = true,
                    message = $"Hello, {displayName}!",
                    serverTime = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"),
                    processId = Environment.ProcessId
                });
            });

            // Serve every file under WebContent (html / css / js / fonts ...)
            // straight from the assembly's embedded resources.
            // Literal routes above win over this catch-all, so /api/* is unaffected.
            var resources = BuildResourceMap();

            _app.MapGet("/{**path}", (HttpContext context, string? path) =>
            {
                var requested = NormalizeRequestPath(path);

                if (requested.Length == 0 || requested.EndsWith('/'))
                    requested += DefaultDocument;

                if (!resources.TryGetValue(requested, out var resourceName))
                {
                    return Results.NotFound(new
                    {
                        success = false,
                        message = $"Static resource not found: {requested}"
                    });
                }

                context.Response.Headers.CacheControl = "no-cache";

                return Results.Bytes(
                    LoadStaticContent(resourceName),
                    GetContentType(requested));
            });

            await _app.StartAsync(cancellationToken);

            var server = _app.Services.GetRequiredService<IServer>();
            var addresses = server.Features.Get<IServerAddressesFeature>();
            BaseAddress = addresses?.Addresses.FirstOrDefault()
                ?? throw new InvalidOperationException(
                    "Kestrel started, but no listening address was reported.");
        }
        catch
        {
            if (_app is not null)
            {
                await _app.DisposeAsync();
                _app = null;
            }
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Maps "css/index.css" (URL form) to the embedded resource name
    /// "Demo.WebControl.WebContent.css\index.css".
    /// </summary>
    private static Dictionary<string, string> BuildResourceMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in typeof(LocalApiHost).Assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(WebContentResourcePrefix, StringComparison.Ordinal))
                continue;

            var relative = name[WebContentResourcePrefix.Length..]
                .Replace('\\', '/');

            map[relative] = name;
        }

        return map;
    }

    private static string NormalizeRequestPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        var normalized = path.Replace('\\', '/').TrimStart('/');

        // Strip query/fragment leftovers and forbid escaping the WebContent root.
        var cut = normalized.IndexOfAny(['?', '#']);
        if (cut >= 0)
            normalized = normalized[..cut];

        if (normalized.Contains("..", StringComparison.Ordinal))
            return string.Empty;

        return normalized;
    }

    private static string GetContentType(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" or ".htm" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" or ".mjs" => "application/javascript; charset=utf-8",
            ".json" or ".map" => "application/json; charset=utf-8",
            ".txt" => "text/plain; charset=utf-8",
            ".csv" => "text/csv; charset=utf-8",
            ".xml" => "application/xml; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".ico" => "image/x-icon",
            ".woff" => "font/woff",
            ".woff2" => "font/woff2",
            ".ttf" => "font/ttf",
            ".otf" => "font/otf",
            ".eot" => "application/vnd.ms-fontobject",
            _ => "application/octet-stream"
        };

    private byte[] LoadStaticContent(string resourceName)
    {
        return _staticContent.GetOrAdd(resourceName, static name =>
        {
            using var stream = typeof(LocalApiHost).Assembly
                .GetManifestResourceStream(name)
                ?? throw new InvalidOperationException(
                    $"Embedded resource not found: {name}");

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        });
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_app is null)
                return;

            await _app.StopAsync();
            await _app.DisposeAsync();
            _app = null;
            BaseAddress = string.Empty;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _gate.Dispose();
    }
}
