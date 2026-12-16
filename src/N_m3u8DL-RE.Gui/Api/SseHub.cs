using System.Text.Json;
using System.Threading.Channels;
using N_m3u8DL_RE.Common.Log;
using N_m3u8DL_RE.Job;
using LogLevel = N_m3u8DL_RE.Common.Log.LogLevel;

namespace N_m3u8DL_RE.Gui.Api;

/// <summary>
/// 单任务的 SSE 事件总线。日志与状态会缓存最近若干条，便于页面刷新后回放；
/// 进度只推送实时值，避免缓存无意义的历史帧。
/// </summary>
internal sealed class SseHub
{
    private const int MaxBacklog = 500;

    private readonly object _gate = new();
    private readonly List<(long Id, string Frame)> _backlog = new();
    private readonly List<Channel<string>> _subscribers = new();
    private long _seq;

    public void PublishLog(LogEntry entry)
    {
        var dto = new LogDto(DateTime.Now.ToString("HH:mm:ss"), LevelText(entry.Level), entry.Message);
        Publish("log", JsonSerializer.Serialize(dto, GuiJsonContext.Default.LogDto));
    }

    public void PublishState(string state, string? message)
    {
        var dto = new JobStateDto(state, message);
        Publish("state", JsonSerializer.Serialize(dto, GuiJsonContext.Default.JobStateDto));
    }

    public void PublishProgress(JobProgressMonitor monitor)
    {
        var tasks = monitor.Snapshot()
            .Select(t => new JobTaskDto(t.Id, t.Description, t.Value, t.MaxValue, t.Percentage,
                t.SpeedText, t.SizeText, t.SpeedBytes, t.DownloadedBytes, t.IsFinished))
            .ToArray();
        var dto = new ProgressDto(tasks);
        Publish("progress", JsonSerializer.Serialize(dto, GuiJsonContext.Default.ProgressDto), buffer: false);
    }

    /// <summary>
    /// 新任务开始时清空回放缓存。
    /// </summary>
    public void Reset()
    {
        lock (_gate)
        {
            _backlog.Clear();
        }
    }

    public SseSubscription Subscribe(long lastEventId = 0)
    {
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(1024)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });

        lock (_gate)
        {
            // 断线重连时只回放客户端尚未收到的事件
            foreach (var item in _backlog)
            {
                if (item.Id > lastEventId)
                {
                    channel.Writer.TryWrite(item.Frame);
                }
            }
            _subscribers.Add(channel);
        }

        return new SseSubscription(this, channel);
    }

    private void Publish(string eventName, string json, bool buffer = true)
    {
        lock (_gate)
        {
            var id = ++_seq;
            var frame = $"id: {id}\nevent: {eventName}\ndata: {json}\n\n";
            if (buffer)
            {
                _backlog.Add((id, frame));
                if (_backlog.Count > MaxBacklog)
                {
                    _backlog.RemoveRange(0, _backlog.Count - MaxBacklog);
                }
            }

            foreach (var subscriber in _subscribers)
            {
                subscriber.Writer.TryWrite(frame);
            }
        }
    }

    private void Unsubscribe(Channel<string> channel)
    {
        lock (_gate)
        {
            _subscribers.Remove(channel);
        }
    }

    private static string LevelText(LogLevel level) => level switch
    {
        LogLevel.DEBUG => "debug",
        LogLevel.WARN => "warn",
        LogLevel.ERROR => "error",
        _ => "info",
    };

    internal sealed class SseSubscription : IDisposable
    {
        private readonly SseHub _hub;

        public SseSubscription(SseHub hub, Channel<string> channel)
        {
            _hub = hub;
            Channel = channel;
        }

        public Channel<string> Channel { get; }

        public void Dispose()
        {
            _hub.Unsubscribe(Channel);
            Channel.Writer.TryComplete();
        }
    }
}

/// <summary>
/// 将 Logger 的输出转发到 SSE。
/// </summary>
internal sealed class GuiLogSink : ILogSink
{
    private readonly SseHub _hub;

    public GuiLogSink(SseHub hub)
    {
        _hub = hub;
    }

    public void OnLog(LogEntry entry) => _hub.PublishLog(entry);
}
