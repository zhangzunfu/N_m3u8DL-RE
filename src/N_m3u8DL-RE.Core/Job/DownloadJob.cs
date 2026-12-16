using System.Net;
using System.Runtime.InteropServices;
using N_m3u8DL_RE.CommandLine;
using N_m3u8DL_RE.Common.Entity;
using N_m3u8DL_RE.Common.Enum;
using N_m3u8DL_RE.Common.Log;
using N_m3u8DL_RE.Common.Resource;
using N_m3u8DL_RE.Common.Util;
using N_m3u8DL_RE.Config;
using N_m3u8DL_RE.DownloadManager;
using N_m3u8DL_RE.Enum;
using N_m3u8DL_RE.Parser;
using N_m3u8DL_RE.Parser.Config;
using N_m3u8DL_RE.Processor;
using N_m3u8DL_RE.Util;
using Spectre.Console;

namespace N_m3u8DL_RE.Job;

/// <summary>
/// 一次下载任务的编排。CLI 与 GUI 共用同一份流程，仅通过注入的委托区分交互方式。
/// </summary>
internal sealed class DownloadJob
{
    private readonly MyOption _option;
    private StreamExtractor? _extractor;
    private ParserConfig? _parserConfig;
    private string _tmpDir = "";
    private string _url = "";

    public DownloadJob(MyOption option)
    {
        _option = option;
    }

    /// <summary>
    /// 是否保留控制台输出（ANSI 控制台初始化、重定向检测）。GUI 置为 false。
    /// </summary>
    public bool UseConsole { get; init; } = true;

    /// <summary>
    /// 检查更新的动作。为空则不检查。
    /// </summary>
    public Func<Task>? UpdateCheck { get; init; }

    /// <summary>
    /// 交互式选择轨道的动作。为空时使用内置的交互式选择框。
    /// </summary>
    public Func<List<StreamSpec>, List<StreamSpec>>? StreamSelector { get; init; }

    /// <summary>
    /// 进度宿主。默认走终端进度条，GUI 会注入 Web 端实现。
    /// </summary>
    public IProgressHost ProgressHost { get; init; } = TerminalProgressHost.Instance;

    /// <summary>
    /// 探针阶段：初始化运行环境、解析清单、输出轨道信息。
    /// </summary>
    public async Task<ProbeResult> ProbeAsync()
    {
        var option = _option;

        // HttpClient 的 Timeout/代理只能在首个请求前设置；
        // GUI 会在同一进程内反复解析，这里对重复设置做兜底。
        TryApplyHttpSettings(option);

        if (UseConsole)
        {
            if (Console.IsOutputRedirected || Console.IsErrorRedirected)
            {
                option.ForceAnsiConsole = true;
                option.NoAnsiColor = true;
                Logger.Info(ResString.consoleRedirected);
            }
            CustomAnsiConsole.InitConsole(option.ForceAnsiConsole, option.NoAnsiColor);
        }

        // 检测更新
        if (!option.DisableUpdateCheck && UpdateCheck != null)
            _ = UpdateCheck();

        Logger.IsWriteFile = !option.NoLog;
        Logger.LogFilePath = option.LogFilePath;
        Logger.InitLogFile();
        Logger.LogLevel = option.LogLevel;
        Logger.Info(JobInfo.VersionInfo);

        // 检查互斥的选项
        if (option is { MuxAfterDone: false, MuxImports.Count: > 0 })
        {
            throw new ArgumentException("MuxAfterDone disabled, MuxImports not allowed!");
        }

        if (option.UseShakaPackager)
        {
            option.DecryptionEngine = DecryptEngine.SHAKA_PACKAGER;
        }

        // LivePipeMux开启时 LiveRealTimeMerge必须开启
        if (option is { LivePipeMux: true, LiveRealTimeMerge: false })
        {
            Logger.WarnMarkUp("LivePipeMux detected, forced enable LiveRealTimeMerge");
            option.LiveRealTimeMerge = true;
        }

        // 预先检查ffmpeg
        option.FFmpegBinaryPath ??= GlobalUtil.FindExecutable("ffmpeg");

        if (string.IsNullOrEmpty(option.FFmpegBinaryPath) || !File.Exists(option.FFmpegBinaryPath))
        {
            throw new FileNotFoundException(ResString.ffmpegNotFound);
        }

        Logger.Extra($"ffmpeg => {option.FFmpegBinaryPath}");

        // 预先检查mkvmerge
        if (option is { MuxOptions.UseMkvmerge: true, MuxAfterDone: true })
        {
            option.MkvmergeBinaryPath ??= GlobalUtil.FindExecutable("mkvmerge");
            if (string.IsNullOrEmpty(option.MkvmergeBinaryPath) || !File.Exists(option.MkvmergeBinaryPath))
            {
                throw new FileNotFoundException(ResString.mkvmergeNotFound);
            }
            Logger.Extra($"mkvmerge => {option.MkvmergeBinaryPath}");
        }

        // 预先检查
        if (option.Keys is { Length: > 0 } || option.KeyTextFile != null)
        {
            if (!string.IsNullOrEmpty(option.DecryptionBinaryPath) && !File.Exists(option.DecryptionBinaryPath))
            {
                throw new FileNotFoundException(option.DecryptionBinaryPath);
            }
            switch (option.DecryptionEngine)
            {
                case DecryptEngine.SHAKA_PACKAGER:
                {
                    var file = FindShakaPackager();
                    if (file == null) throw new FileNotFoundException(ResString.shakaPackagerNotFound);
                    option.DecryptionBinaryPath = file;
                    Logger.Extra($"shaka-packager => {option.DecryptionBinaryPath}");
                    break;
                }
                case DecryptEngine.MP4DECRYPT:
                {
                    var file = GlobalUtil.FindExecutable("mp4decrypt");
                    if (file == null) throw new FileNotFoundException(ResString.mp4decryptNotFound);
                    option.DecryptionBinaryPath = file;
                    Logger.Extra($"mp4decrypt => {option.DecryptionBinaryPath}");
                    break;
                }
                case DecryptEngine.FFMPEG:
                default:
                    option.DecryptionBinaryPath = option.FFmpegBinaryPath;
                    break;
            }
        }

        // 默认的headers
        var headers = new Dictionary<string, string>()
        {
            ["user-agent"] = "Mozilla/5.0 (Windows NT 10.0; WOW64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/78.0.3904.108 Safari/537.36"
        };
        // 添加或替换用户输入的headers
        foreach (var item in option.Headers)
        {
            headers[item.Key] = item.Value;
            Logger.Extra($"User-Defined Header => {item.Key}: {item.Value}");
        }

        var parserConfig = new ParserConfig()
        {
            AppendUrlParams = option.AppendUrlParams,
            UrlProcessorArgs = option.UrlProcessorArgs,
            BaseUrl = option.BaseUrl!,
            Headers = headers,
            CustomMethod = option.CustomHLSMethod,
            CustomeKey = option.CustomHLSKey,
            CustomeIV = option.CustomHLSIv,
        };

        if (option.AllowHlsMultiExtMap)
        {
            parserConfig.CustomParserArgs.Add("AllowHlsMultiExtMap", "true");
        }

        // demo1
        parserConfig.ContentProcessors.Insert(0, new DemoProcessor());
        // demo2
        parserConfig.KeyProcessors.Insert(0, new DemoProcessor2());
        // for www.nowehoryzonty.pl
        parserConfig.UrlProcessors.Insert(0, new NowehoryzontyUrlProcessor());

        // 等待任务开始时间
        if (option.TaskStartAt != null && option.TaskStartAt > DateTime.Now)
        {
            Logger.InfoMarkUp(ResString.taskStartAt + option.TaskStartAt);
            while (option.TaskStartAt > DateTime.Now)
            {
                await Task.Delay(1000);
            }
        }

        var url = option.Input;

        // 流提取器配置
        var extractor = new StreamExtractor(parserConfig);
        // 从链接加载内容
        await RetryUtil.WebRequestRetryAsync(async () =>
        {
            await extractor.LoadSourceFromUrlAsync(url);
            return true;
        });
        // 解析流信息
        var streams = await extractor.ExtractStreamsAsync();

        // 全部媒体
        var lists = streams.OrderBy(p => p.MediaType).ThenByDescending(p => p.Bandwidth).ThenByDescending(GetOrder).ToList();
        // 基本流
        var basicStreams = lists.Where(x => x.MediaType is null or MediaType.VIDEO).ToList();
        // 可选音频轨道
        var audios = lists.Where(x => x.MediaType == MediaType.AUDIO).ToList();
        // 可选字幕轨道
        var subs = lists.Where(x => x.MediaType == MediaType.SUBTITLES).ToList();

        // 尝试从URL或文件读取文件名
        if (string.IsNullOrEmpty(option.SaveName))
        {
            option.SaveName = OtherUtil.GetFileNameFromInput(option.Input);
        }

        // 生成文件夹
        var tmpDir = Path.Combine(option.TmpDir ?? Environment.CurrentDirectory, $"{option.SaveName ?? DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss")}");
        // 记录文件
        if (option.WriteMetaJson)
        {
            extractor.RawFiles["meta.json"] = GlobalUtil.ConvertToJson(lists);
        }
        // 写出文件
        await WriteRawFilesAsync(extractor, tmpDir);

        Logger.Info(ResString.streamsInfo, lists.Count, basicStreams.Count, audios.Count, subs.Count);

        foreach (var item in lists)
        {
            Logger.InfoMarkUp(item.ToString());
        }

        _extractor = extractor;
        _parserConfig = parserConfig;
        _tmpDir = tmpDir;
        _url = url;

        return new ProbeResult
        {
            AllStreams = lists,
            BasicStreams = basicStreams,
            Audios = audios,
            Subtitles = subs,
            ExtractorType = extractor.ExtractorType,
            Url = url,
            SaveName = option.SaveName!,
            TmpDir = tmpDir,
        };
    }

    /// <summary>
    /// 按命令行参数中的过滤/自动选择规则挑选轨道；未指定时走交互式选择。
    /// </summary>
    public List<StreamSpec> SelectStreams(ProbeResult probe)
    {
        var option = _option;
        var basicStreams = probe.BasicStreams;
        var audios = probe.Audios;
        var subs = probe.Subtitles;
        var lists = probe.AllStreams;

        var selectedStreams = new List<StreamSpec>();
        if (option.DropVideoFilter != null || option.DropAudioFilter != null || option.DropSubtitleFilter != null)
        {
            basicStreams = FilterUtil.DoFilterDrop(basicStreams, option.DropVideoFilter);
            audios = FilterUtil.DoFilterDrop(audios, option.DropAudioFilter);
            subs = FilterUtil.DoFilterDrop(subs, option.DropSubtitleFilter);
            lists = basicStreams.Concat(audios).Concat(subs).ToList();
        }

        if (option.DropVideoFilter != null) Logger.Extra($"DropVideoFilter => {option.DropVideoFilter}");
        if (option.DropAudioFilter != null) Logger.Extra($"DropAudioFilter => {option.DropAudioFilter}");
        if (option.DropSubtitleFilter != null) Logger.Extra($"DropSubtitleFilter => {option.DropSubtitleFilter}");
        if (option.VideoFilter != null) Logger.Extra($"VideoFilter => {option.VideoFilter}");
        if (option.AudioFilter != null) Logger.Extra($"AudioFilter => {option.AudioFilter}");
        if (option.SubtitleFilter != null) Logger.Extra($"SubtitleFilter => {option.SubtitleFilter}");

        if (option.AutoSelect)
        {
            if (basicStreams.Count != 0)
                selectedStreams.Add(basicStreams.First());
            var langs = audios.DistinctBy(a => a.Language).Select(a => a.Language);
            foreach (var lang in langs)
            {
                selectedStreams.Add(audios.Where(a => a.Language == lang).OrderByDescending(a => a.Bandwidth).ThenByDescending(GetOrder).First());
            }
            selectedStreams.AddRange(subs);
        }
        else if (option.SubOnly)
        {
            selectedStreams.AddRange(subs);
        }
        else if (option.VideoFilter != null || option.AudioFilter != null || option.SubtitleFilter != null)
        {
            basicStreams = FilterUtil.DoFilterKeep(basicStreams, option.VideoFilter);
            audios = FilterUtil.DoFilterKeep(audios, option.AudioFilter);
            subs = FilterUtil.DoFilterKeep(subs, option.SubtitleFilter);
            selectedStreams = basicStreams.Concat(audios).Concat(subs).ToList();
        }
        else
        {
            // 展示交互式选择框
            selectedStreams = StreamSelector != null ? StreamSelector(lists) : FilterUtil.SelectStreams(lists);
        }

        if (selectedStreams.Count == 0)
            throw new Exception(ResString.noStreamsToDownload);

        return selectedStreams;
    }

    /// <summary>
    /// 下载阶段：加载播放列表、应用范围/广告过滤，并按类型分发给对应的下载管理器。
    /// </summary>
    public async Task<JobOutcome> DownloadAsync(IReadOnlyList<StreamSpec> selectedStreams, CancellationToken cancellationToken = default)
    {
        var option = _option;
        var extractor = _extractor ?? throw new InvalidOperationException("ProbeAsync must be called first.");

        // HLS: 选中流中若有没加载出playlist的，加载playlist
        // DASH/MSS: 加载playlist (调用url预处理器)
        if (selectedStreams.Any(s => s.Playlist == null) || extractor.ExtractorType == ExtractorType.MPEG_DASH || extractor.ExtractorType == ExtractorType.MSS)
            await extractor.FetchPlayListAsync(selectedStreams.ToList());

        // 直播检测
        var livingFlag = selectedStreams.Any(s => s.Playlist?.IsLive == true) && !option.LivePerformAsVod;
        if (livingFlag)
        {
            Logger.WarnMarkUp($"[white on darkorange3_1]{ResString.liveFound}[/]");
        }

        // 无法识别的加密方式，自动开启二进制合并
        if (selectedStreams.Any(s => s.Playlist!.MediaParts.Any(p => p.MediaSegments.Any(m => m.EncryptInfo.Method == EncryptMethod.UNKNOWN))))
        {
            Logger.WarnMarkUp($"[darkorange3_1]{ResString.autoBinaryMerge3}[/]");
            option.BinaryMerge = true;
        }

        // 应用用户自定义的分片范围
        if (!livingFlag)
            FilterUtil.ApplyCustomRange(selectedStreams.ToList(), option.CustomRange);

        // 应用用户自定义的广告分片关键字
        FilterUtil.CleanAd(selectedStreams.ToList(), option.AdKeywords);

        // 记录文件
        if (option.WriteMetaJson)
        {
            extractor.RawFiles["meta_selected.json"] = GlobalUtil.ConvertToJson(selectedStreams);
        }

        Logger.Info(ResString.selectedStream);
        foreach (var item in selectedStreams)
        {
            Logger.InfoMarkUp(item.ToString());
        }

        // 写出文件
        await WriteRawFilesAsync(extractor, _tmpDir);

        if (option.SkipDownload)
        {
            return JobOutcome.Skipped;
        }

        Logger.InfoMarkUp(ResString.saveName + $"[deepskyblue1]{option.SaveName.EscapeMarkup()}[/]");

        // 开始MuxAfterDone后自动使用二进制版
        if (option is { BinaryMerge: false, MuxAfterDone: true })
        {
            option.BinaryMerge = true;
            Logger.WarnMarkUp($"[darkorange3_1]{ResString.autoBinaryMerge6}[/]");
        }

        // 下载配置
        var downloadConfig = new DownloaderConfig()
        {
            MyOptions = option,
            DirPrefix = _tmpDir,
            Headers = _parserConfig!.Headers, // 使用命令行解析得到的Headers
            ProgressHost = ProgressHost,
        };

        var result = false;

        if (extractor.ExtractorType == ExtractorType.HTTP_LIVE)
        {
            var sldm = new HTTPLiveRecordManager(downloadConfig, selectedStreams.ToList(), extractor);
            result = await sldm.StartRecordAsync(cancellationToken);
        }
        else if (!livingFlag)
        {
            // 开始下载
            var sdm = new SimpleDownloadManager(downloadConfig, selectedStreams.ToList(), extractor);
            result = await sdm.StartDownloadAsync(cancellationToken);
        }
        else
        {
            var sldm = new SimpleLiveRecordManager2(downloadConfig, selectedStreams.ToList(), extractor);
            result = await sldm.StartRecordAsync(cancellationToken);
        }

        return result ? JobOutcome.Succeeded : JobOutcome.Failed;
    }

    /// <summary>
    /// 应用超时与代理设置。HttpClient 一旦发出过请求，这些属性就不能再改，
    /// 此时保留已有设置并忽略本次修改（CLI 单次运行不受影响）。
    /// </summary>
    private static void TryApplyHttpSettings(MyOption option)
    {
        try
        {
            HTTPUtil.AppHttpClient.Timeout = TimeSpan.FromSeconds(option.HttpRequestTimeout);
        }
        catch (InvalidOperationException)
        {
            // 已有请求发出，保留原超时设置
        }

        try
        {
            if (option.UseSystemProxy == false)
            {
                HTTPUtil.HttpClientHandler.UseProxy = false;
            }

            if (option.CustomProxy != null)
            {
                HTTPUtil.HttpClientHandler.Proxy = option.CustomProxy;
                HTTPUtil.HttpClientHandler.UseProxy = true;
            }
        }
        catch (InvalidOperationException)
        {
            // 已有请求发出，保留原代理设置
        }
    }

    private static int GetOrder(StreamSpec streamSpec)
    {
        if (streamSpec.Channels == null) return 0;

        var str = streamSpec.Channels.Split('/')[0];
        return int.TryParse(str, out var order) ? order : 0;
    }

    private async Task WriteRawFilesAsync(StreamExtractor extractor, string tmpDir)
    {
        // 写出json文件
        if (!_option.WriteMetaJson) return;

        if (!Directory.Exists(tmpDir)) Directory.CreateDirectory(tmpDir);
        Logger.Warn(ResString.writeJson);
        foreach (var item in extractor.RawFiles)
        {
            var file = Path.Combine(tmpDir, item.Key);
            if (!File.Exists(file)) await File.WriteAllTextAsync(file, item.Value, System.Text.Encoding.UTF8);
        }
    }

    private static string? FindShakaPackager()
    {
        var file = GlobalUtil.FindExecutable("shaka-packager");
        if (file != null) return file;

        // 按照架构优先搜索同架构二进制
        var names = new List<string>();
        if (OperatingSystem.IsLinux())
        {
            if (RuntimeInformation.OSArchitecture == Architecture.Arm64)
            {
                names.Add("packager-linux-arm64");
                names.Add("packager-linux-x64");
            }
            else
            {
                names.Add("packager-linux-x64");
                names.Add("packager-linux-arm64");
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            if (RuntimeInformation.OSArchitecture == Architecture.Arm64)
            {
                names.Add("packager-osx-arm64");
                names.Add("packager-osx-x64");
            }
            else
            {
                names.Add("packager-osx-x64");
                names.Add("packager-osx-arm64");
            }
        }
        else if (OperatingSystem.IsWindows())
        {
            names.Add("packager-win-x64");
        }

        foreach (var name in names)
        {
            file = GlobalUtil.FindExecutable(name);
            if (file != null) return file;
        }

        return null;
    }
}
