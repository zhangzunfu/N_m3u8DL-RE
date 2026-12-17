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

/// <summary>解析请求：本地 GUI 只接受单任务。</summary>
internal sealed record ProbeRequest(
    string Url,
    string? SaveDir,
    string? SaveName,
    string? TmpDir,
    Dictionary<string, string>? Headers);

/// <summary>一条轨道的展示信息。</summary>
internal sealed record TrackDto(
    int Id,
    string Kind,
    string? MediaType,
    string? GroupId,
    string? Codecs,
    string? Language,
    int? Bandwidth,
    string? Resolution,
    double? FrameRate,
    string? Channels,
    string? Name,
    string? Extension,
    int SegmentsCount,
    double TotalDuration,
    bool IsLive);

internal sealed record ProbeResponseDto(
    string Url,
    string SaveName,
    string SaveDir,
    string TmpDir,
    string ExtractorType,
    bool IsLive,
    TrackDto[] Tracks);

/// <summary>开始下载：TrackIds 为 Probe 返回的轨道编号。</summary>
internal sealed record StartRequest(int[] TrackIds);

internal sealed record JobStateDto(string State, string? Message);

internal sealed record JobTaskDto(
    int Id,
    string Description,
    double Value,
    double MaxValue,
    double Percentage,
    string SpeedText,
    string SizeText,
    long SpeedBytes,
    long DownloadedBytes,
    bool IsFinished);

internal sealed record ProgressDto(JobTaskDto[] Tasks);

internal sealed record LogDto(string Time, string Level, string Message);

internal sealed record PathRequest(string Path);

internal sealed record PathValidationDto(bool Ok, string? Error);

internal sealed record OkDto(bool Ok);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(InfoDto))]
[JsonSerializable(typeof(ErrorDto))]
[JsonSerializable(typeof(ProbeRequest))]
[JsonSerializable(typeof(ProbeResponseDto))]
[JsonSerializable(typeof(TrackDto))]
[JsonSerializable(typeof(StartRequest))]
[JsonSerializable(typeof(JobStateDto))]
[JsonSerializable(typeof(ProgressDto))]
[JsonSerializable(typeof(LogDto))]
[JsonSerializable(typeof(PathRequest))]
[JsonSerializable(typeof(PathValidationDto))]
[JsonSerializable(typeof(OkDto))]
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

    public static Task Ok(HttpContext ctx)
        => Json(ctx, new OkDto(true), GuiJsonContext.Default.OkDto);
}

internal static class Info
{
    public static InfoDto Payload()
    {
        var ffmpeg = N_m3u8DL_RE.Common.Util.GlobalUtil.FindExecutable("ffmpeg");
        return new InfoDto(
            Version: typeof(Info).Assembly.GetName().Version?.ToString(3) ?? "0.7.1",
            FfmpegFound: ffmpeg != null,
            FfmpegPath: ffmpeg,
            DefaultSaveDir: ResolveDefaultSaveDir(),
            Languages: ["zh-CN", "zh-TW", "en-US"]);
    }

    private static string ResolveDefaultSaveDir()
    {
        foreach (var folder in new[] { Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.UserProfile })
        {
            var path = Environment.GetFolderPath(folder);
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
            {
                return path;
            }
        }

        return Environment.CurrentDirectory;
    }
}
