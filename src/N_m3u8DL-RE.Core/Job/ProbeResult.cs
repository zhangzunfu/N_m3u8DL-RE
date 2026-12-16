using N_m3u8DL_RE.Common.Entity;
using N_m3u8DL_RE.Common.Enum;

namespace N_m3u8DL_RE.Job;

/// <summary>
/// 探针（解析清单）阶段的结果，供宿主展示轨道信息并做选择。
/// </summary>
internal sealed class ProbeResult
{
    /// <summary>全部媒体轨道</summary>
    public required List<StreamSpec> AllStreams { get; init; }
    /// <summary>基本流（视频，或未标注媒体类型的流）</summary>
    public required List<StreamSpec> BasicStreams { get; init; }
    /// <summary>可选音频轨道</summary>
    public required List<StreamSpec> Audios { get; init; }
    /// <summary>可选字幕轨道</summary>
    public required List<StreamSpec> Subtitles { get; init; }
    /// <summary>解封装器类型</summary>
    public required ExtractorType ExtractorType { get; init; }
    /// <summary>输入链接</summary>
    public required string Url { get; init; }
    /// <summary>最终使用的保存名称</summary>
    public required string SaveName { get; init; }
    /// <summary>本次任务的临时目录</summary>
    public required string TmpDir { get; init; }
}

/// <summary>
/// 下载阶段的结果，用于宿主决定退出码与提示。
/// </summary>
internal enum JobOutcome
{
    /// <summary>用户要求跳过下载</summary>
    Skipped,
    /// <summary>下载成功</summary>
    Succeeded,
    /// <summary>下载失败</summary>
    Failed
}
