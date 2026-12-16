using System.Diagnostics;
using N_m3u8DL_RE.Gui.Api;

namespace N_m3u8DL_RE.Gui.Web;

/// <summary>
/// 保存目录校验：存在、是目录且可写。
/// </summary>
internal static class PathValidator
{
    public static PathValidationDto Validate(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new PathValidationDto(false, "path-required");
        }

        try
        {
            var full = Path.GetFullPath(path.Trim());
            if (File.Exists(full))
            {
                return new PathValidationDto(false, "not-a-directory");
            }

            if (!Directory.Exists(full))
            {
                return new PathValidationDto(false, "not-exists");
            }

            var probe = Path.Combine(full, ".re-write-test-" + Guid.NewGuid().ToString("N"));
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }

            return new PathValidationDto(true, null);
        }
        catch (Exception ex)
        {
            return new PathValidationDto(false, ex.Message);
        }
    }
}

/// <summary>
/// 打开资源管理器窗口。
/// </summary>
internal static class FolderLauncher
{
    public static void Open(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            }
            else if (OperatingSystem.IsMacOS())
            {
                Process.Start("open", path);
            }
            else
            {
                Process.Start("xdg-open", path);
            }
        }
        catch
        {
            // 打不开时静默失败，用户可自行前往目录
        }
    }
}
