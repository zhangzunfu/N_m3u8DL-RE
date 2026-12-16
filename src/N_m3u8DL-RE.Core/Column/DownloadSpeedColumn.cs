using N_m3u8DL_RE.Job;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace N_m3u8DL_RE.Column;

internal sealed class DownloadSpeedColumn : ProgressColumn
{
    protected override bool NoWrap => true;

    private JobProgressMonitor Monitor { get; }

    public DownloadSpeedColumn(JobProgressMonitor monitor)
    {
        Monitor = monitor;
    }

    public Style MyStyle { get; set; } = new Style(foreground: Color.Green);

    public override IRenderable Render(RenderOptions options, ProgressTask task, TimeSpan deltaTime)
    {
        // 统计逻辑统一在 JobProgressMonitor 中完成，这里只负责显示
        var flag = task.IsFinished || !task.IsStarted;
        var style = flag ? Style.Plain : MyStyle;
        return flag ? new Text("-", style).Centered() : new Text(Monitor.SpeedTextOf(task.Id), style).Centered();
    }
}
