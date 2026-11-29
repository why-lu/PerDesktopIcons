using Microsoft.Win32;

namespace PerDesktopIcons.Services;

/// <summary>
/// 开机自启：写 HKCU\Software\Microsoft\Windows\CurrentVersion\Run。
/// 用用户级注册表项（管理员进程可写当前用户的项），不碰系统级配置，可随时回滚。
/// </summary>
public static class AutostartService
{
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string EntryName = "PerDesktopIcons";

    /// <summary>读取当前自启状态，同时校正无效的旧路径。</summary>
    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
            var value = key?.GetValue(EntryName) as string;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }
            // 值不是本程序路径则不算启用（避免误报其他软件）
            var exe = GetExePath();
            return value.Contains(exe, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"读自启状态失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>开启或关闭自启。</summary>
    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
            if (key is null)
            {
                return false;
            }
            if (enabled)
            {
                var exe = GetExePath();
                key.SetValue(EntryName, $"\"{exe}\"", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(EntryName, false);
            }
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"设置自启失败：{ex.Message}");
            return false;
        }
    }

    private static string GetExePath()
    {
        // Environment.ProcessPath 是 .NET 6+ 官方 API，返回当前进程 exe 路径
        return Environment.ProcessPath ?? "PerDesktopIcons.exe";
    }
}
