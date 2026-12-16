using N_m3u8DL_RE.CommandLine;

namespace N_m3u8DL_RE.Config;

internal class DownloaderConfig
{
    public required MyOption MyOptions { get; set; }

    /// <summary>
    /// 前置阶段生成的文件夹名
    /// </summary>
    public required string DirPrefix { get; set; }
    /// <summary>
    /// 文件名模板
    /// </summary>
    public string? SavePattern { get; set; }
    /// <summary>
    /// 校验响应头的文件大小和实际大小
    /// </summary>
    public bool CheckContentLength { get; set; } = true;
    /// <summary>
    /// 请求头
    /// </summary>
    public Dictionary<string, string> Headers { get; set; } = new Dictionary<string, string>();
    /// <summary>
    /// 进度宿主。默认走终端进度条，GUI 会替换为 Web 端实现。
    /// </summary>
    public Job.IProgressHost ProgressHost { get; set; } = Job.TerminalProgressHost.Instance;
}