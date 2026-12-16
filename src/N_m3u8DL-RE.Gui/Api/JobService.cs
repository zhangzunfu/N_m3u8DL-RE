using Microsoft.AspNetCore.Http;
using N_m3u8DL_RE.CommandLine;
using N_m3u8DL_RE.Common.Entity;
using N_m3u8DL_RE.Job;
using Spectre.Console;

namespace N_m3u8DL_RE.Gui.Api;

/// <summary>
/// 接口异常，携带 HTTP 状态码。
/// </summary>
internal sealed class ApiException : Exception
{
    public ApiException(int statusCode, string code, string message) : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }

    public int StatusCode { get; }
    public string Code { get; }
}

internal enum JobStatus
{
    Idle,
    Probing,
    AwaitingSelection,
    Downloading,
    Succeeded,
    Failed,
    Canceled,
}

/// <summary>
/// 单任务编排服务：解析 → 选择 → 下载，配合 SSE 推送日志与进度。
/// </summary>
internal sealed class JobService
{
    private readonly object _gate = new();
    private readonly SseHub _hub;
    private readonly GuiProgressHost _progressHost;

    private DownloadJob? _job;
    private ProbeResult? _probe;
    private JobStatus _status = JobStatus.Idle;
    private CancellationTokenSource? _cts;
    private string? _error;

    public JobService(SseHub hub)
    {
        _hub = hub;
        _progressHost = new GuiProgressHost(hub);
    }

    public JobStateDto Current
    {
        get
        {
            lock (_gate)
            {
                return new JobStateDto(StatusText(_status), _error);
            }
        }
    }

    /// <summary>
    /// 解析清单并返回可选轨道。
    /// </summary>
    public async Task<ProbeResponseDto> ProbeAsync(ProbeRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Url))
        {
            throw new ApiException(StatusCodes.Status400BadRequest, "invalid-url", "URL is required.");
        }

        lock (_gate)
        {
            if (_status is JobStatus.Probing or JobStatus.Downloading)
            {
                throw new ApiException(StatusCodes.Status409Conflict, "busy", "A task is already running.");
            }
        }

        ChangeStatus(JobStatus.Probing, null);

        try
        {
            var option = MyOption.CreateDefault(request.Url.Trim());
            option.SaveDir = ResolveSaveDir(request.SaveDir);
            option.TmpDir = ResolveTmpDir(request.TmpDir);
            option.SaveName = string.IsNullOrWhiteSpace(request.SaveName) ? null : request.SaveName!.Trim();
            option.NoLog = false;
            option.LogFilePath = BuildLogPath();
            if (request.Headers is { Count: > 0 })
            {
                option.Headers = request.Headers;
            }

            var job = new DownloadJob(option) { UseConsole = false, ProgressHost = _progressHost };
            var probe = await job.ProbeAsync();

            var tracks = probe.AllStreams.Select((spec, index) => ToTrack(index, spec)).ToArray();
            var isLive = probe.AllStreams.Any(s => s.Playlist?.IsLive == true);

            lock (_gate)
            {
                _job = job;
                _probe = probe;
                _error = null;
            }

            ChangeStatus(JobStatus.AwaitingSelection, null);
            return new ProbeResponseDto(probe.Url, probe.SaveName, option.SaveDir!, probe.TmpDir, probe.ExtractorType.ToString(), isLive, tracks);
        }
        catch (Exception ex)
        {
            ChangeStatus(JobStatus.Failed, ex.Message);
            throw;
        }
    }

    /// <summary>
    /// 按用户选择的轨道开始下载，后台执行。
    /// </summary>
    public JobStateDto Start(StartRequest request)
    {
        DownloadJob job;
        List<StreamSpec> selected;

        lock (_gate)
        {
            if (_status != JobStatus.AwaitingSelection || _job == null || _probe == null)
            {
                throw new ApiException(StatusCodes.Status409Conflict, "no-job", "No parsed task. Probe a URL first.");
            }

            if (request.TrackIds.Length == 0)
            {
                throw new ApiException(StatusCodes.Status400BadRequest, "no-track", "Select at least one track.");
            }

            var all = _probe.AllStreams;
            selected = request.TrackIds
                .Distinct()
                .Where(id => id >= 0 && id < all.Count)
                .Select(id => all[id])
                .ToList();

            if (selected.Count == 0)
            {
                throw new ApiException(StatusCodes.Status400BadRequest, "no-track", "Select at least one track.");
            }

            job = _job;
            _cts = new CancellationTokenSource();
            _status = JobStatus.Downloading;
            _error = null;
        }

        _hub.PublishState(StatusText(JobStatus.Downloading), null);

        var token = _cts!.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var outcome = await job.DownloadAsync(selected, token);
                if (token.IsCancellationRequested)
                {
                    ChangeStatus(JobStatus.Canceled, null);
                }
                else if (outcome == JobOutcome.Succeeded)
                {
                    ChangeStatus(JobStatus.Succeeded, null);
                }
                else if (outcome == JobOutcome.Failed)
                {
                    ChangeStatus(JobStatus.Failed, "Download failed.");
                }
                else
                {
                    ChangeStatus(JobStatus.Canceled, null);
                }
            }
            catch (OperationCanceledException)
            {
                ChangeStatus(JobStatus.Canceled, null);
            }
            catch (Exception ex)
            {
                ChangeStatus(JobStatus.Failed, ex.Message);
            }
            finally
            {
                lock (_gate)
                {
                    _cts?.Dispose();
                    _cts = null;
                }
            }
        });

        return Current;
    }

    /// <summary>
    /// 取消当前下载。返回是否发出了取消信号。
    /// </summary>
    public JobStateDto Cancel()
    {
        bool canceled = false;
        lock (_gate)
        {
            if (_status == JobStatus.Downloading)
            {
                canceled = true;
                try { _cts?.Cancel(); } catch { /* ignore */ }
            }
        }

        if (canceled)
        {
            _hub.PublishState("canceling", null);
        }

        return Current;
    }

    private void ChangeStatus(JobStatus status, string? error)
    {
        lock (_gate)
        {
            _status = status;
            _error = error;
        }

        _hub.PublishState(StatusText(status), error);
    }

    private static string StatusText(JobStatus status) => status switch
    {
        JobStatus.Idle => "idle",
        JobStatus.Probing => "probing",
        JobStatus.AwaitingSelection => "selection",
        JobStatus.Downloading => "downloading",
        JobStatus.Succeeded => "succeeded",
        JobStatus.Failed => "failed",
        JobStatus.Canceled => "canceled",
        _ => "idle",
    };

    private static TrackDto ToTrack(int id, StreamSpec spec)
    {
        var kind = spec.MediaType switch
        {
            N_m3u8DL_RE.Common.Enum.MediaType.AUDIO => "audio",
            N_m3u8DL_RE.Common.Enum.MediaType.SUBTITLES => "subtitle",
            _ => "video",
        };

        return new TrackDto(
            id,
            kind,
            spec.MediaType?.ToString(),
            spec.GroupId,
            spec.Codecs,
            spec.Language,
            spec.Bandwidth,
            spec.Resolution,
            spec.FrameRate,
            spec.Channels,
            spec.Name,
            spec.Extension,
            spec.SegmentsCount,
            spec.Playlist?.TotalDuration ?? 0,
            spec.Playlist?.IsLive == true);
    }

    private static string ResolveSaveDir(string? saveDir)
    {
        if (!string.IsNullOrWhiteSpace(saveDir))
        {
            return saveDir.Trim();
        }

        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        return string.IsNullOrEmpty(videos) ? Environment.CurrentDirectory : videos;
    }

    /// <summary>
    /// 临时目录必须独立于保存目录：合并完成后程序会清理临时目录。
    /// </summary>
    private static string ResolveTmpDir(string? tmpDir)
    {
        if (!string.IsNullOrWhiteSpace(tmpDir))
        {
            return tmpDir.Trim();
        }

        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(root))
        {
            root = Path.GetTempPath();
        }

        return Path.Combine(root, "N_m3u8DL-RE", "tmp");
    }

    private static string BuildLogPath()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(root))
        {
            root = Path.GetTempPath();
        }

        var logDir = Path.Combine(root, "N_m3u8DL-RE", "Logs");
        return Path.Combine(logDir, $"GUI_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.log");
    }
}

/// <summary>
/// GUI 进度宿主：周期性统计并通过 SSE 推送，不做终端渲染。
/// </summary>
internal sealed class GuiProgressHost : IProgressHost
{
    private readonly SseHub _hub;

    public GuiProgressHost(SseHub hub)
    {
        _hub = hub;
    }

    public async Task RunAsync(JobProgressMonitor monitor, ProgressColumn[] columns, bool autoRefresh, Func<IProgressContext, Task> body)
    {
        void Publish()
        {
            try
            {
                monitor.Tick();
                _hub.PublishProgress(monitor);
            }
            catch
            {
                // 进度推送异常不应影响下载
            }
        }

        using var timer = new Timer(_ => Publish(), null, 0, 250);
        try
        {
            await body(new GuiProgressContext(monitor));
        }
        finally
        {
            // 收尾时补一帧，避免任务过快结束时前端拿不到最终进度
            Publish();
        }
    }
}

internal sealed class GuiProgressContext : IProgressContext
{
    private readonly JobProgressMonitor _monitor;
    private int _nextId;

    public GuiProgressContext(JobProgressMonitor monitor)
    {
        _monitor = monitor;
    }

    public IJobTask AddTask(string description, bool autoStart = true, double maxValue = 100)
    {
        var task = new GuiJobTask(_nextId++, description, maxValue)
        {
            IsStarted = autoStart,
        };
        _monitor.Register(task);
        return task;
    }
}

internal sealed class GuiJobTask : IJobTask
{
    private readonly object _gate = new();
    private string _description;
    private double _maxValue;
    private double _value;

    public GuiJobTask(int id, string description, double maxValue)
    {
        Id = id;
        _description = description;
        _maxValue = maxValue;
    }

    public int Id { get; }

    public string Description
    {
        get { lock (_gate) return _description; }
        set { lock (_gate) _description = value; }
    }

    public double MaxValue
    {
        get { lock (_gate) return _maxValue; }
        set { lock (_gate) _maxValue = value; }
    }

    public double Value
    {
        get { lock (_gate) return _value; }
        set { lock (_gate) _value = value; }
    }

    public bool IsStarted { get; set; }

    public double Percentage
    {
        get
        {
            lock (_gate)
            {
                if (_maxValue <= 0) return 0;
                return Math.Min(_value / _maxValue * 100, 100);
            }
        }
    }

    public bool IsFinished
    {
        get
        {
            lock (_gate)
            {
                return _maxValue > 0 && _value >= _maxValue;
            }
        }
    }

    public void StartTask() => IsStarted = true;

    public void Increment(double value)
    {
        lock (_gate)
        {
            _value += value;
        }
    }
}
