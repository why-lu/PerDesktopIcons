using System.Diagnostics;

namespace PerDesktopIcons.Tests;

/// <summary>测试用目录联接（junction）辅助：mklink /J 不需要管理员权限。</summary>
internal static class TestJunctions
{
    public static bool TryCreate(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }
        using var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        if (proc is null)
        {
            return false;
        }
        proc.WaitForExit(5000);
        return proc.ExitCode == 0 && Directory.Exists(link);
    }

    public static void Remove(string link)
    {
        try
        {
            using var rm = Process.Start(new ProcessStartInfo("cmd.exe", $"/c rmdir \"{link}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            rm?.WaitForExit(3000);
        }
        catch
        {
            // 清理失败不影响测试结果
        }
    }
}
