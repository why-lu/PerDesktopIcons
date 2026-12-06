using System.Diagnostics;
using Microsoft.Win32;

namespace PerDesktopIcons.Services;

/// <summary>
/// 开机自启：用任务计划程序创建“登录时触发 + 最高权限运行”的任务。
/// 程序 manifest 要求管理员权限，旧的 HKCU Run 项开机时会被 UAC 拦截（弹窗不点就不启动），
/// 计划任务以最高权限运行可绕过该问题，实现真正的无人值守自启。
/// 仍清理旧 Run 项，兼容从旧版本升级上来的用户。
/// </summary>
public static class AutostartService
{
    private const string TaskName = "PerDesktopIcons_AutoStart";

    private const string LegacyRunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string LegacyEntryName = "PerDesktopIcons";

    /// <summary>
    /// 读取当前自启状态：计划任务是否存在。
    /// 任务名是本程序专用的固定名，任务存在即代表自启已开启。
    /// 不再比对路径字符串——schtasks /FO LIST 的输出可能把带引号的路径拆行或加前缀，
    /// 导致 Contains(Environment.ProcessPath) 误判为关闭（表现为更新后开关自己变关）。
    /// </summary>
    public static bool IsEnabled()
    {
        try
        {
            var output = RunSchtasks($"/Query /TN \"{TaskName}\" /FO LIST");
            return output.Success;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"读自启状态失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>开启或关闭自启。开启时顺带清理旧 Run 项。</summary>
    public static bool SetEnabled(bool enabled)
    {
        try
        {
            if (enabled)
            {
                var exe = GetExePath();
                // /TR 用转义引号包住 exe 路径，避免空格路径被截断
                var args = $"/Create /TN \"{TaskName}\" /TR \"\\\"{exe}\\\"\" /SC ONLOGON /RL HIGHEST /F";
                var r = RunSchtasks(args);
                if (!r.Success)
                {
                    AppLogger.Info($"创建自启任务失败：{r.Text.Trim()}");
                    return false;
                }
                RemoveLegacyRunEntry();
                AppLogger.Info("开机自启已开启（计划任务，登录时最高权限运行）");
            }
            else
            {
                var r = RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
                if (!r.Success && !r.Text.Contains("找不到", StringComparison.Ordinal) &&
                    !r.Text.Contains("not found", StringComparison.OrdinalIgnoreCase))
                {
                    AppLogger.Info($"删除自启任务失败：{r.Text.Trim()}");
                    return false;
                }
                AppLogger.Info("开机自启已关闭");
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"设置自启失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 迁移旧版 Run 项：若存在旧 Run 项但没有计划任务，则创建任务并删除旧项。
    /// 在程序启动时调用，让用户无感升级。
    /// </summary>
    public static void MigrateLegacyRunEntry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKey, false);
            var value = key?.GetValue(LegacyEntryName) as string;
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }
            var exe = GetExePath();
            // 旧项指向本程序才迁移，避免误处理其他软件
            if (!value.Contains(exe, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            AppLogger.Info("检测到旧版 Run 项自启，迁移到计划任务");
            SetEnabled(true);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"迁移旧自启项失败：{ex.Message}");
        }
    }

    private static void RemoveLegacyRunEntry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKey, true);
            key?.DeleteValue(LegacyEntryName, false);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"清理旧 Run 项失败：{ex.Message}");
        }
    }

    private static string GetExePath()
    {
        // Environment.ProcessPath 是 .NET 6+ 官方 API，返回当前进程 exe 路径
        return Environment.ProcessPath ?? "PerDesktopIcons.exe";
    }

    private static (bool Success, string Text) RunSchtasks(string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "schtasks.exe",
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 schtasks.exe");
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(10000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return (false, "schtasks.exe 执行超时");
        }
        var stdout = outTask.Wait(1000) ? outTask.Result : string.Empty;
        var stderr = errTask.Wait(1000) ? errTask.Result : string.Empty;
        return (proc.ExitCode == 0, stdout + stderr);
    }
}
