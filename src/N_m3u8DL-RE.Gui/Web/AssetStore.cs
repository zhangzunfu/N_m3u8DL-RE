using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace N_m3u8DL_RE.Gui.Web;

/// <summary>
/// 从程序集嵌入资源提供前端静态文件，避免单文件发布后依赖磁盘目录结构。
/// </summary>
internal static class AssetStore
{
    private const string TokenPlaceholder = "__RE_TOKEN__";

    /// <summary>
    /// 启动日志里输出内嵌资源清单，便于确认发布包没有漏资源。
    /// </summary>
    public static string[] ResourceNames() => typeof(AssetStore).Assembly.GetManifestResourceNames();

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".ico"] = "image/x-icon",
    };

    public static async Task WriteAsync(HttpContext ctx, string name, string token)
    {
        if (!IsSafeName(name))
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var assembly = typeof(AssetStore).Assembly;
        var suffix = ".WebAssets." + name;
        var resourceName = Array.Find(assembly.GetManifestResourceNames(),
            n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

        if (resourceName == null)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await using var stream = assembly.GetManifestResourceStream(resourceName)!;
        using var reader = new StreamReader(stream);
        var content = await reader.ReadToEndAsync();

        var ext = Path.GetExtension(name);
        ctx.Response.ContentType = ContentTypes.TryGetValue(ext, out var type) ? type : "application/octet-stream";
        ctx.Response.Headers[HeaderNames.CacheControl] = "no-store";

        if (ext.Equals(".html", StringComparison.OrdinalIgnoreCase))
        {
            content = content.Replace(TokenPlaceholder, token, StringComparison.Ordinal);
        }

        await ctx.Response.WriteAsync(content);
    }

    private static bool IsSafeName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Contains("..") || name.Contains('/') || name.Contains('\\'))
        {
            return false;
        }

        return name.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-');
    }
}
