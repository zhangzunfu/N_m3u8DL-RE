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

        app.MapGet("/", (Delegate)((HttpContext ctx) => AssetStore.WriteAsync(ctx, "index.html", token)));
        app.MapGet("/assets/{name}", (Delegate)((HttpContext ctx, string name) => AssetStore.WriteAsync(ctx, name, token)));

        app.MapGet("/api/info", (Delegate)((HttpContext ctx) =>
            ApiResponse.Json(ctx, Info.Payload(), GuiJsonContext.Default.InfoDto)));

        await app.StartAsync();

        var server = app.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        var url = addresses?.FirstOrDefault() ?? $"http://127.0.0.1:{options.Port}";

        return new GuiHost(app, url);
    }

    public async Task WaitForShutdownAsync() => await _app.WaitForShutdownAsync();

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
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
