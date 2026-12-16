using System.Collections.Concurrent;
using N_m3u8DL_RE.Common.Log;
using N_m3u8DL_RE.Common.Util;
using N_m3u8DL_RE.Entity;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace N_m3u8DL_RE.Job;

/// <summary>
/// 单个下载任务在进度面板中的最小契约，屏蔽 Spectre 与 Web 宿主的差异。
/// </summary>
internal interface IJobTask
{
    int Id { get; }
    string Description { get; set; }
    double MaxValue { get; set; }
    double Value { get; set; }
    double Percentage { get; }
    bool IsStarted { get; }
    bool IsFinished { get; }
    void StartTask();
    void Increment(double value);
}

/// <summary>
/// 进度上下文，负责创建任务。
/// </summary>
internal interface IProgressContext
{
    IJobTask AddTask(string description, bool autoStart = true, double maxValue = 100);
}

/// <summary>
/// 进度宿主，终端与 GUI 各自实现。
/// </summary>
internal interface IProgressHost
{
    Task RunAsync(JobProgressMonitor monitor, ProgressColumn[] columns, bool autoRefresh, Func<IProgressContext, Task> body);
}

/// <summary>
/// 一条任务的进度快照，用于推送给前端。
/// </summary>
internal sealed record JobTaskSnapshot(
    int Id,
    string Description,
    double Value,
    double MaxValue,
    double Percentage,
    string SpeedText,
    string SizeText,
    long SpeedBytes,
    long DownloadedBytes,
    bool IsStarted,
    bool IsFinished);

/// <summary>
/// 进度计算中枢。速度、低速计数与单分段进度都集中在此，
/// 保证终端与 GUI 走同一套算法（低速计数会影响下载器的重试判断）。
/// </summary>
internal sealed class JobProgressMonitor
{
    private readonly long _speedLimit;

    private readonly ConcurrentDictionary<int, IJobTask> _tasks = new();
    private readonly ConcurrentDictionary<int, SpeedContainer> _containers = new();
    private readonly ConcurrentDictionary<int, string> _speedTexts = new();
    private readonly ConcurrentDictionary<int, string> _sizeTexts = new();
    private readonly ConcurrentDictionary<int, string> _lastTick = new();

    public JobProgressMonitor(long? speedLimit)
    {
        _speedLimit = speedLimit ?? long.MaxValue;
    }

    /// <summary>
    /// 各任务的速度容器。
    /// </summary>
    public IReadOnlyDictionary<int, SpeedContainer> SpeedContainers => _containers;

    public SpeedContainer ContainerOf(IJobTask task) => _containers[task.Id];

    public void Register(IJobTask task)
    {
        _tasks[task.Id] = task;
        _containers[task.Id] = new SpeedContainer { SpeedLimit = _speedLimit };
    }

    /// <summary>
    /// 周期调用，等价于原先两个进度列每秒执行一次的统计逻辑。
    /// </summary>
    public void Tick()
    {
        var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        foreach (var (id, task) in _tasks)
        {
            if (!_containers.TryGetValue(id, out var speedContainer)) continue;

            var flag = task.IsFinished || !task.IsStarted;
            // 单文件下载汇报进度
            if (!flag && speedContainer is { SingleSegment: true, ResponseLength: not null })
            {
                task.MaxValue = speedContainer.ResponseLength.Value;
                task.Value = speedContainer.RDownloaded;
            }

            // 一秒汇报一次即可
            var bucketChanged = _lastTick.TryGetValue(id, out var oldTime) && oldTime != now;
            if (bucketChanged && !flag)
            {
                speedContainer.NowSpeed = speedContainer.Downloaded;
                // 速度为0，计数增加
                if (speedContainer.Downloaded <= 0) { speedContainer.AddLowSpeedCount(); }
                else speedContainer.ResetLowSpeedCount();
                speedContainer.Reset();
            }
            _lastTick[id] = now;

            if (bucketChanged && task.Value > 0)
            {
                var size = speedContainer.RDownloaded;
                var totalSize = speedContainer.SingleSegment
                    ? (speedContainer.ResponseLength ?? 0)
                    : (task.MaxValue > 0 ? (long)(size / (task.Value / task.MaxValue)) : 0);
                _sizeTexts[id] = $"{GlobalUtil.FormatFileSize(size)}/{GlobalUtil.FormatFileSize(totalSize)}";
            }

            if (task.IsFinished)
            {
                _sizeTexts[id] = GlobalUtil.FormatFileSize(speedContainer.RDownloaded);
            }

            _speedTexts[id] = flag
                ? "-"
                : GlobalUtil.FormatFileSize(speedContainer.NowSpeed) + "ps" + (speedContainer.LowSpeedCount > 0 ? $"({speedContainer.LowSpeedCount})" : "");
        }
    }

    public string SpeedTextOf(int taskId) => _speedTexts.TryGetValue(taskId, out var text) ? text : "-";

    public string SizeTextOf(int taskId) => _sizeTexts.TryGetValue(taskId, out var text) ? text : "-";

    /// <summary>
    /// 生成快照，供 Web 端轮询或 SSE 推送。
    /// </summary>
    public IReadOnlyList<JobTaskSnapshot> Snapshot()
    {
        return _tasks.Values
            .OrderBy(t => t.Id)
            .Select(t =>
            {
                var container = _containers[t.Id];
                return new JobTaskSnapshot(
                    t.Id,
                    t.Description.RemoveMarkup(),
                    t.Value,
                    t.MaxValue,
                    t.Percentage,
                    SpeedTextOf(t.Id),
                    SizeTextOf(t.Id),
                    container.NowSpeed,
                    container.RDownloaded,
                    t.IsStarted,
                    t.IsFinished);
            })
            .ToList();
    }
}

/// <summary>
/// 终端进度宿主：沿用 Spectre 的进度条渲染。
/// </summary>
internal sealed class TerminalProgressHost : IProgressHost
{
    public static readonly TerminalProgressHost Instance = new();

    public async Task RunAsync(JobProgressMonitor monitor, ProgressColumn[] columns, bool autoRefresh, Func<IProgressContext, Task> body)
    {
        var progress = CustomAnsiConsole.Console.Progress().AutoClear(true);
        progress.AutoRefresh = autoRefresh;
        progress.Columns(columns);

        using var timer = new Timer(_ => SafeTick(monitor), null, 200, 500);
        await progress.StartAsync(async ctx => await body(new SpectreProgressContext(ctx, monitor)));
    }

    private static void SafeTick(JobProgressMonitor monitor)
    {
        try
        {
            monitor.Tick();
        }
        catch
        {
            // 进度统计异常不应影响下载
        }
    }
}

internal sealed class SpectreProgressContext : IProgressContext
{
    private readonly ProgressContext _context;
    private readonly JobProgressMonitor _monitor;

    public SpectreProgressContext(ProgressContext context, JobProgressMonitor monitor)
    {
        _context = context;
        _monitor = monitor;
    }

    public IJobTask AddTask(string description, bool autoStart = true, double maxValue = 100)
    {
        var progressTask = _context.AddTask(description, autoStart, maxValue);
        var task = new SpectreJobTask(progressTask);
        _monitor.Register(task);
        return task;
    }
}

internal sealed class SpectreJobTask : IJobTask
{
    private readonly ProgressTask _task;

    public SpectreJobTask(ProgressTask task)
    {
        _task = task;
    }

    public int Id => _task.Id;

    public string Description
    {
        get => _task.Description;
        set => _task.Description = value;
    }

    public double MaxValue
    {
        get => _task.MaxValue;
        set => _task.MaxValue = value;
    }

    public double Value
    {
        get => _task.Value;
        set => _task.Value = value;
    }

    public double Percentage => _task.Percentage;

    public bool IsStarted => _task.IsStarted;

    public bool IsFinished => _task.IsFinished;

    public void StartTask() => _task.StartTask();

    public void Increment(double value) => _task.Increment(value);
}
