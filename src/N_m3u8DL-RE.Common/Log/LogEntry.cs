namespace N_m3u8DL_RE.Common.Log;

/// <summary>
/// 一条已去除标记的日志记录，供非控制台宿主（如 GUI）消费。
/// </summary>
/// <param name="Level">日志级别</param>
/// <param name="Message">纯文本内容（已移除 Spectre 标记）</param>
public sealed record LogEntry(LogLevel Level, string Message);

/// <summary>
/// 日志接收器。宿主注册后即可接管控制台以外的日志输出。
/// </summary>
public interface ILogSink
{
    void OnLog(LogEntry entry);
}
