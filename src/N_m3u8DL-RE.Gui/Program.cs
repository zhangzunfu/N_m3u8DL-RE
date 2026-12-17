using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Text;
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
    public static int Main(string[] args)
    {
        StartupLog.Initialize(args);
        try
        {
            StartupLog.Info("==== 启动 ====");
            StartupLog.Info($"进程: {Environment.ProcessPath}");
            StartupLog.Info($"工作目录: {Environment.CurrentDirectory}");
            StartupLog.Info($"参数: {string.Join(' ', args)}");
            StartupLog.Info($"系统: {RuntimeInformation.OSDescription}");
            StartupLog.Info($"运行时: {RuntimeInformation.FrameworkDescription}; AOT={!RuntimeFeature.IsDynamicCodeSupported}");

            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
            {
                var info = new FileInfo(exePath);
                StartupLog.Info($"程序文件: {info.Length} 字节, 修改时间 {info.LastWriteTimeUtc:yyyy-MM-dd HH:mm:ss}Z");
            }

            return RunAsync(args).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            StartupLog.Fatal(ex);
            return 1;
        }
    }

    private static async Task<int> RunAsync(string[] args)
    {
        var options = GuiStartupOptions.Parse(args);
        StartupLog.Info($"配置: port={options.Port}, openBrowser={options.OpenBrowser}, console={options.ShowConsole}");

        if (options.ShowConsole)
        {
            NativeConsole.Attach();
        }

        if (!SingleInstance.TryAcquire(out var instance))
        {
            StartupLog.Warn("检测到已有实例，本次启动退出。");
            Console.Error.WriteLine("N_m3u8DL-RE GUI is already running.");
            NativeMessage.Show("N_m3u8DL-RE GUI 已经在运行。\n\n如果看不到界面，请检查浏览器标签页或任务管理器中的既有进程。", "N_m3u8DL-RE GUI");
            return 2;
        }

        using (instance)
        {
            StartupLog.Info($"内嵌资源: {string.Join(", ", AssetStore.ResourceNames())}");

            await using var host = await GuiHost.StartAsync(options);
            StartupLog.Info($"监听地址: {host.Url}");
            Console.WriteLine(host.Url);

            if (options.OpenBrowser)
            {
                BrowserLauncher.Open(host.Url);
            }

            await host.WaitForShutdownAsync();
        }

        StartupLog.Info("==== 正常退出 ====");
        return 0;
    }
}

internal sealed record GuiStartupOptions(bool OpenBrowser, int Port, bool ShowConsole, string? LogPath)
{
    public static GuiStartupOptions Parse(string[] args)
    {
        var openBrowser = true;
        var port = 0;
        var showConsole = false;
        string? logPath = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--no-browser":
                    openBrowser = false;
                    break;
                case "--console":
                case "--debug":
                    showConsole = true;
                    break;
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p):
                    port = p;
                    i++;
                    break;
                case "--log" when i + 1 < args.Length:
                    logPath = args[i + 1];
                    i++;
                    break;
            }
        }

        return new GuiStartupOptions(openBrowser, port, showConsole, logPath);
    }
}

/// <summary>
/// 启动即失败时进程可能没有任何窗口，因此最早阶段就把日志落盘。
/// 依次尝试：--log 指定路径 → exe 同目录 → %LOCALAPPDATA% → 临时目录。
/// </summary>
internal static class StartupLog
{
    private static readonly object Gate = new();
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
    private static string? _path;

    public static string? Path => _path;

    public static void Initialize(string[] args)
    {
        var candidates = new List<string>();
        var custom = ReadLogArgument(args);
        if (!string.IsNullOrWhiteSpace(custom))
        {
            candidates.Add(custom!);
        }

        candidates.Add(System.IO.Path.Combine(AppContext.BaseDirectory, "gui-startup.log"));

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            candidates.Add(System.IO.Path.Combine(localAppData, "N_m3u8DL-RE", "logs", "gui-startup.log"));
        }

        candidates.Add(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "N_m3u8DL-RE", "gui-startup.log"));

        foreach (var candidate in candidates)
        {
            try
            {
                var dir = System.IO.Path.GetDirectoryName(candidate);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.AppendAllText(candidate, $"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===={Environment.NewLine}", Utf8NoBom);
                _path = candidate;
                break;
            }
            catch
            {
                // 换下一个候选目录
            }
        }

        Info($"日志文件: {_path ?? "(无，仅控制台)"}");
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    public static void Fatal(Exception ex)
    {
        Write("FATAL", ex.ToString());
        var tips = _path == null
            ? "日志无法写入磁盘。"
            : $"日志文件：{_path}";
        NativeMessage.Show(
            "N_m3u8DL-RE GUI 启动失败。\n\n" +
            $"{ex.GetType().Name}: {ex.Message}\n\n" +
            $"{tips}\n\n" +
            "可执行下列命令获取详细输出：\nN_m3u8DL-RE-Gui.exe --console",
            "N_m3u8DL-RE GUI 启动失败");
    }

    private static void Write(string level, string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {message}";
        try
        {
            Console.Error.WriteLine(line);
        }
        catch
        {
            // 无控制台时忽略
        }

        if (_path == null)
        {
            return;
        }

        try
        {
            lock (Gate)
            {
                File.AppendAllText(_path, line + Environment.NewLine, Utf8NoBom);
            }
        }
        catch
        {
            // 日志失败不影响主流程
        }
    }

    private static string? ReadLogArgument(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--log" && i + 1 < args.Length)
            {
                return args[i + 1];
            }
        }

        return null;
    }
}

/// <summary>
/// --console 时附加到父控制台（从命令行启动）或新建控制台（双击启动）。
/// </summary>
internal static class NativeConsole
{
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    public static void Attach()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            if (!AttachConsole(-1) && !AllocConsole())
            {
                StartupLog.Warn("附加控制台失败（可能已存在控制台），继续执行。");
            }

            if (GetStdHandle(StdOutputHandle) != IntPtr.Zero)
            {
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
            }

            if (GetStdHandle(StdErrorHandle) != IntPtr.Zero)
            {
                Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
            }

            StartupLog.Info("控制台已就绪。");
        }
        catch (Exception ex)
        {
            StartupLog.Warn($"控制台初始化失败: {ex.GetType().Name}: {ex.Message}");
        }
    }
}

/// <summary>
/// 无控制台的 WinExe 出错时不会弹窗，这里用系统 MessageBox 把错误亮出来。
/// </summary>
internal static class NativeMessage
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    public static void Show(string text, string caption)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                MessageBoxW(IntPtr.Zero, text, caption, 0x00000010);
            }
        }
        catch
        {
            // 弹窗失败不影响返回值
        }
    }
}

/// <summary>
/// 单实例互斥。使用 Local 命名空间（Global 需要额外特权，普通用户会抛异常）；
/// 任何异常都不阻止启动，只记录日志。
/// </summary>
internal static class SingleInstance
{
    private static Mutex? _mutex;

    public static bool TryAcquire(out IDisposable? instance)
    {
        instance = null;
        if (!OperatingSystem.IsWindows())
        {
            return true;
        }

        try
        {
            _mutex = new Mutex(true, @"Local\N_m3u8DL-RE.Gui", out var createdNew);
            if (!createdNew)
            {
                _mutex.Dispose();
                _mutex = null;
                return false;
            }

            StartupLog.Info("单实例互斥对象已获取。");
            instance = new MutexReleaser();
            return true;
        }
        catch (Exception ex)
        {
            StartupLog.Warn($"创建互斥对象失败，按单实例继续启动: {ex.GetType().Name}: {ex.Message}");
            return true;
        }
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

            StartupLog.Info($"已请求打开浏览器: {url}");
        }
        catch (Exception ex)
        {
            StartupLog.Warn($"打开浏览器失败: {ex.GetType().Name}: {ex.Message}");
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    Process.Start(new ProcessStartInfo("cmd", $"/c start \"\" \"{url}\"") { CreateNoWindow = true });
                    StartupLog.Info("已通过 cmd start 兜底打开浏览器。");
                }
                catch (Exception inner)
                {
                    StartupLog.Warn($"兜底打开浏览器同样失败: {inner.Message}");
                }
            }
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
        var token = AuthToken.Create();
        WebApplication app;

        try
        {
            app = Build(options.Port, token);
            await app.StartAsync();
        }
        catch (Exception ex) when (options.Port != 0)
        {
            StartupLog.Warn($"端口 {options.Port} 启动失败: {ex.GetType().Name}: {ex.Message}；回退到随机端口");
            app = Build(0, token);
            await app.StartAsync();
        }

        var server = app.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        var url = addresses?.FirstOrDefault() ?? $"http://127.0.0.1:{options.Port}";

        return new GuiHost(app, url);
    }

    private static WebApplication Build(int port, string token)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ApplicationName = typeof(GuiHost).Assembly.GetName().Name,
        });

        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");

        var app = builder.Build();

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

        // 直接使用 RequestDelegate 而非 Delegate 形式的 handler：
        // 后者在 Native AOT 下依赖 RequestDelegateFactory 的反射/表达式构建，容易在裁剪后启动即失败。
        app.MapGet("/", ctx => AssetStore.WriteAsync(ctx, "index.html", token));
        app.MapGet("/assets/{name}", ctx =>
            AssetStore.WriteAsync(ctx, ctx.Request.RouteValues["name"] as string ?? string.Empty, token));

        app.MapGet("/api/info", ctx =>
            ApiResponse.Json(ctx, Info.Payload(), GuiJsonContext.Default.InfoDto));

        return app;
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
