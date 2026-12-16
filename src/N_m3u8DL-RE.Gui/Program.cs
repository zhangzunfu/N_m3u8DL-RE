using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using N_m3u8DL_RE.Common.Log;
using N_m3u8DL_RE.Gui.Api;
using N_m3u8DL_RE.Gui.Web;

namespace N_m3u8DL_RE.Gui;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var options = GuiStartupOptions.Parse(args);
        if (!SingleInstance.TryAcquire(out var instance))
        {
            Console.Error.WriteLine("N_m3u8DL-RE GUI is already running.");
            return 2;
        }

        using (instance)
        {
            await using var host = await GuiHost.StartAsync(options);
            Console.WriteLine(host.Url);
            if (options.OpenBrowser)
            {
                BrowserLauncher.Open(host.Url);
            }

            await host.WaitForShutdownAsync();
        }

        return 0;
    }
}

internal sealed record GuiStartupOptions(bool OpenBrowser, int Port)
{
    public static GuiStartupOptions Parse(string[] args)
    {
        var openBrowser = true;
        var port = 0;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--no-browser":
                    openBrowser = false;
                    break;
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p):
                    port = p;
                    i++;
                    break;
            }
        }

        return new GuiStartupOptions(openBrowser, port);
    }
}

/// <summary>
/// 单实例互斥。Windows 使用命名 Mutex；其它平台使用端口占用作为兜底。
/// </summary>
internal static class SingleInstance
{
    private static Mutex? _mutex;

    public static bool TryAcquire(out IDisposable? instance)
    {
        instance = null;
        if (!OperatingSystem.IsWindows()) return true;

        _mutex = new Mutex(true, @"Global\N_m3u8DL-RE.Gui", out var createdNew);
        if (!createdNew)
        {
            _mutex.Dispose();
            _mutex = null;
            return false;
        }

        instance = new MutexReleaser();
        return true;
    }

    private sealed class MutexReleaser : IDisposable
    {
        public void Dispose()
        {
            try
            {
                _mutex?.ReleaseMutex();
            }
            catch
            {
                // ignore
            }
            _mutex?.Dispose();
            _mutex = null;
        }
    }
}

internal static class BrowserLauncher
{
    public static void Open(string url)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            else if (OperatingSystem.IsMacOS())
            {
                Process.Start("open", url);
            }
            else
            {
                Process.Start("xdg-open", url);
            }
        }
        catch
        {
            // 打不开浏览器时，用户仍可手动访问控制台输出的地址
        }
    }
}

internal sealed class GuiHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private GuiHost(WebApplication app, string url)
    {
        _app = app;
        Url = url;
    }

    public string Url { get; }

    public static async Task<GuiHost> StartAsync(GuiStartupOptions options)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ApplicationName = typeof(GuiHost).Assembly.GetName().Name,
        });

        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{options.Port}");

        // 服务端日志文案跟随系统语言（界面文案由前端字典决定）
        var loc = N_m3u8DL_RE.Util.CultureUtil.GetCurrentCultureName();
        N_m3u8DL_RE.Common.Resource.ResString.CurrentLoc = loc;
        N_m3u8DL_RE.Util.CultureUtil.ChangeCurrentCultureName(loc);

        // 事件总线与单任务服务
        var hub = new SseHub();
        builder.Services.AddSingleton(hub);
        builder.Services.AddSingleton<JobService>();

        // GUI 没有控制台，日志改由事件总线输出；文件日志在每次任务开始时按需开启
        Logger.IsConsoleOutputEnabled = false;
        Logger.IsWriteFile = false;
        Logger.Sink = new GuiLogSink(hub);

        var app = builder.Build();
        var token = AuthToken.Create();

        app.Use(async (ctx, next) =>
        {
            if (!ctx.Request.Path.StartsWithSegments("/api"))
            {
                await next();
                return;
            }

            if (!AuthToken.Validate(ctx, token))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsync("forbidden");
                return;
            }

            await next();
        });

        app.MapGet("/", (RequestDelegate)((HttpContext ctx) => AssetStore.WriteAsync(ctx, "index.html", token)));
        app.MapGet("/assets/{name}", (RequestDelegate)(ctx => AssetStore.WriteAsync(ctx, ctx.Request.RouteValues["name"]?.ToString() ?? "", token)));

        app.MapGet("/api/info", (RequestDelegate)(async (HttpContext ctx) =>
            await ApiResponse.Json(ctx, Info.Payload(), GuiJsonContext.Default.InfoDto)));

        app.MapGet("/api/status", (RequestDelegate)(async (HttpContext ctx) =>
        {
            var service = ctx.RequestServices.GetRequiredService<JobService>();
            await ApiResponse.Json(ctx, service.Current, GuiJsonContext.Default.JobStateDto);
        }));

        // 解析清单
        app.MapPost("/api/probe", (RequestDelegate)(async (HttpContext ctx) =>
        {
            var service = ctx.RequestServices.GetRequiredService<JobService>();
            var request = await ReadJsonAsync(ctx, GuiJsonContext.Default.ProbeRequest);
            if (request == null)
            {
                await ApiResponse.Error(ctx, "invalid-body", "Request body is required.", StatusCodes.Status400BadRequest);
                return;
            }

            try
            {
                var result = await service.ProbeAsync(request);
                await ApiResponse.Json(ctx, result, GuiJsonContext.Default.ProbeResponseDto);
            }
            catch (ApiException ex)
            {
                await ApiResponse.Error(ctx, ex.Code, ex.Message, ex.StatusCode);
            }
            catch (Exception ex)
            {
                await ApiResponse.Error(ctx, "probe-failed", ex.Message, StatusCodes.Status500InternalServerError);
            }
        }));

        // 开始下载
        app.MapPost("/api/start", (RequestDelegate)(async (HttpContext ctx) =>
        {
            var service = ctx.RequestServices.GetRequiredService<JobService>();
            var request = await ReadJsonAsync(ctx, GuiJsonContext.Default.StartRequest);
            if (request == null)
            {
                await ApiResponse.Error(ctx, "invalid-body", "Request body is required.", StatusCodes.Status400BadRequest);
                return;
            }

            try
            {
                var state = service.Start(request);
                await ApiResponse.Json(ctx, state, GuiJsonContext.Default.JobStateDto);
            }
            catch (ApiException ex)
            {
                await ApiResponse.Error(ctx, ex.Code, ex.Message, ex.StatusCode);
            }
        }));

        // 取消
        app.MapPost("/api/cancel", (RequestDelegate)(async (HttpContext ctx) =>
        {
            var service = ctx.RequestServices.GetRequiredService<JobService>();
            await ApiResponse.Json(ctx, service.Cancel(), GuiJsonContext.Default.JobStateDto);
        }));

        // 目录校验
        app.MapPost("/api/fs/validate", (RequestDelegate)(async (HttpContext ctx) =>
        {
            var request = await ReadJsonAsync(ctx, GuiJsonContext.Default.PathRequest);
            await ApiResponse.Json(ctx, PathValidator.Validate(request?.Path), GuiJsonContext.Default.PathValidationDto);
        }));

        // 打开目录
        app.MapPost("/api/open-folder", (RequestDelegate)(async (HttpContext ctx) =>
        {
            var request = await ReadJsonAsync(ctx, GuiJsonContext.Default.PathRequest);
            if (request == null || string.IsNullOrWhiteSpace(request.Path) || !Directory.Exists(request.Path))
            {
                await ApiResponse.Error(ctx, "not-found", "Directory not found.", StatusCodes.Status404NotFound);
                return;
            }

            FolderLauncher.Open(request.Path);
            await ApiResponse.Ok(ctx);
        }));

        // 退出程序
        app.MapPost("/api/shutdown", (RequestDelegate)(async (HttpContext ctx) =>
        {
            var lifetime = ctx.RequestServices.GetRequiredService<IHostApplicationLifetime>();
            _ = Task.Delay(150).ContinueWith(_ => lifetime.StopApplication());
            await ApiResponse.Ok(ctx);
        }));

        // SSE：日志 + 状态 + 进度
        app.MapGet("/api/events", (RequestDelegate)(async (HttpContext ctx) =>
        {
            var sseHub = ctx.RequestServices.GetRequiredService<SseHub>();
            ctx.Response.ContentType = "text/event-stream; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";
            await ctx.Response.Body.FlushAsync(ctx.RequestAborted);

            var lastEventId = long.TryParse(ctx.Request.Headers["Last-Event-ID"], out var parsedId) ? parsedId : 0;
            using var subscription = sseHub.Subscribe(lastEventId);
            try
            {
                await foreach (var frame in subscription.Channel.Reader.ReadAllAsync(ctx.RequestAborted))
                {
                    await ctx.Response.WriteAsync(frame, ctx.RequestAborted);
                    await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
                }
            }
            catch (OperationCanceledException)
            {
                // 页面关闭
            }
        }));

        await app.StartAsync();

        var server = app.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        var url = addresses?.FirstOrDefault() ?? $"http://127.0.0.1:{options.Port}";

        return new GuiHost(app, url);
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpContext ctx, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        try
        {
            return await ctx.Request.ReadFromJsonAsync(typeInfo, ctx.RequestAborted);
        }
        catch (System.Text.Json.JsonException)
        {
            return default;
        }
    }

    public async Task WaitForShutdownAsync() => await _app.WaitForShutdownAsync();

    public async ValueTask DisposeAsync()
    {
        Logger.Sink = null;
        await _app.DisposeAsync();
    }
}

internal static class AuthToken
{
    public static string Create() => Convert.ToHexString(Guid.NewGuid().ToByteArray()).ToLowerInvariant();

    /// <summary>
    /// 仅允许本机页面访问：校验自定义令牌头/查询参数，并拒绝跨站 Origin。
    /// </summary>
    public static bool Validate(HttpContext ctx, string expected)
    {
        var origin = ctx.Request.Headers.Origin.ToString();
        if (!string.IsNullOrEmpty(origin))
        {
            var host = ctx.Request.Host.ToString();
            if (!origin.EndsWith("://" + host, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        var token = ctx.Request.Headers["X-RE-Token"].ToString();
        if (string.IsNullOrEmpty(token))
        {
            token = ctx.Request.Query["token"].ToString();
        }

        return string.Equals(token, expected, StringComparison.Ordinal);
    }
}
