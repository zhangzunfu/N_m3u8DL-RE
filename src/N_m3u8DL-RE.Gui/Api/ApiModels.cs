using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;

namespace N_m3u8DL_RE.Gui.Api;

internal sealed record InfoDto(
    string Version,
    bool FfmpegFound,
    string? FfmpegPath,
    string DefaultSaveDir,
    string[] Languages);

internal sealed record ErrorDto(string Code, string Message);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(InfoDto))]
[JsonSerializable(typeof(ErrorDto))]
internal partial class GuiJsonContext : JsonSerializerContext
{
}

internal static class ApiResponse
{
    public static async Task Json<T>(HttpContext ctx, T value, JsonTypeInfo<T> typeInfo, int statusCode = StatusCodes.Status200OK)
    {
        ctx.Response.StatusCode = statusCode;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(value, typeInfo));
    }

    public static Task Error(HttpContext ctx, string code, string message, int statusCode)
        => Json(ctx, new ErrorDto(code, message), GuiJsonContext.Default.ErrorDto, statusCode);
}

internal static class Info
{
    public static InfoDto Payload()
    {
        var ffmpeg = N_m3u8DL_RE.Common.Util.GlobalUtil.FindExecutable("ffmpeg");
        return new InfoDto(
            Version: typeof(Info).Assembly.GetName().Version?.ToString(3) ?? "0.6.0",
            FfmpegFound: ffmpeg != null,
            FfmpegPath: ffmpeg,
            DefaultSaveDir: Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Languages: ["zh-CN", "zh-TW", "en-US"]);
    }
}
