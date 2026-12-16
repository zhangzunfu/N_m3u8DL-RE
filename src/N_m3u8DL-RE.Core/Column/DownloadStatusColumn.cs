using N_m3u8DL_RE.Job;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace N_m3u8DL_RE.Column;

internal class DownloadStatusColumn : ProgressColumn
{
    private JobProgressMonitor Monitor { get; }

    public Style MyStyle { get; set; } = new Style(foreground: Color.DarkCyan);
    public Style FinishedStyle { get; set; } = new Style(foreground: Color.Green);

    public DownloadStatusColumn(JobProgressMonitor monitor)
    {
        Monitor = monitor;
    }

    public override IRenderable Render(RenderOptions options, ProgressTask task, TimeSpan deltaTime)
    {
        if (task.Value == 0) return new Text("-", MyStyle).RightJustified();

        // 统计逻辑统一在 JobProgressMonitor 中完成，这里只负责显示
        return new Text(Monitor.SizeTextOf(task.Id), MyStyle).RightJustified();
    }
}
