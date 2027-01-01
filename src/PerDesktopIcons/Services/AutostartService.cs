using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// 开机自启：用任务计划程序创建“登录时触发 + 最高权限运行 + 允许电池启动 + 不限时运行”的任务。
/// 程序 manifest 要求管理员权限，旧的 HKCU Run 项开机时会被 UAC 拦截（弹窗不点就不启动），
/// 计划任务以最高权限运行可绕过该问题；并通过 XML 导入关闭“仅交流电启动/切电池中止/72 小时中止”默认限制。
/// </summary>
public static class AutostartService
{
    private const string TaskName = "PerDesktopIcons_AutoStart";

    private const string LegacyRunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string LegacyEntryName = "PerDesktopIcons";
    private static readonly object TaskSync = new();

    /// <summary>
    /// 读取当前自启状态：计划任务存在、任务与登录触发器均为启用状态、且目标可执行文件存在。
    /// 通过解析 schtasks /Query /XML（UTF-8）避免 /FO LIST 文本折行或代码页乱码导致误判。
    /// </summary>
    public static bool IsEnabled()
    {
        lock (TaskSync)
        {
            try
            {
                var output = RunSchtasks($"/Query /TN \"{TaskName}\" /XML", utf8Output: true);
                if (!output.Success)
                {
                    return false;
                }
                var parsed = AutostartTaskMath.TryParseTaskXml(output.Text);
                if (parsed is null || !parsed.TaskEnabled || !parsed.TriggerEnabled)
                {
                    return false;
                }
                return !string.IsNullOrWhiteSpace(parsed.CommandPath) && File.Exists(parsed.CommandPath);
            }
            catch (Exception ex)
            {
                AppLogger.Info($"读自启状态失败：{ex.Message}");
                return false;
            }
        }
    }

    /// <summary>开启或关闭自启。开启时通过 XML 创建任务并清理旧 Run 项。</summary>
    public static bool SetEnabled(bool enabled)
    {
        lock (TaskSync)
        {
            try
            {
                if (enabled)
                {
                    var exe = GetExePath();
                    if (!CreateOrUpdateTask(exe))
                    {
                        return false;
                    }
                    RemoveLegacyRunEntry();
                    AppLogger.Info($"开机自启已开启（计划任务，登录时最高权限运行，支持电池启动）：{exe}");
                }
                else
                {
                    // 先用 /Query 判断任务是否存在（只看退出码，不受系统语言影响）：
                    // 任务本来就不存在时视为关闭成功，避免删除失败的错误文本因语言不同被误报为失败。
                    var query = RunSchtasks($"/Query /TN \"{TaskName}\"");
                    if (!query.Success)
                    {
                        AppLogger.Info("开机自启已关闭（计划任务原本不存在）");
                        return true;
                    }
                    var r = RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
                    if (!r.Success)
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
    }

    /// <summary>
    /// 启动时自动巡检并自愈已有计划任务：
    /// 1) 补齐旧版 schtasks /Create 留下的“电池禁止启动 / 切电池中止 / 72 小时中止 / 缺失工作目录”；
    /// 2) 修正因更新或移动目录导致的旧路径/调试路径漂移（调试目录运行不会劫持已安装的正式版任务）。
    /// </summary>
    public static void SyncExistingTaskOnStartup()
    {
        lock (TaskSync)
        {
            try
            {
                var query = RunSchtasks($"/Query /TN \"{TaskName}\" /XML", utf8Output: true);
                if (!query.Success)
                {
                    return;
                }
                var parsed = AutostartTaskMath.TryParseTaskXml(query.Text);
                if (parsed is null)
                {
                    return;
                }
                var currentExe = GetExePath();
                var repairTarget = AutostartTaskMath.ResolveRepairTargetExe(parsed, currentExe, File.Exists);
                if (repairTarget is null)
                {
                    return;
                }
                if (CreateOrUpdateTask(repairTarget))
                {
                    AppLogger.Info($"已自动修复开机自启计划任务（目标={repairTarget}，已解除电池限制与时限）");
                }
            }
            catch (Exception ex)
            {
                AppLogger.Info($"巡检修复自启任务失败：{ex.Message}");
            }
        }
    }

    private static bool CreateOrUpdateTask(string exePath)
    {
        var (userId, author) = GetCurrentUserIdentity();
        var xml = AutostartTaskMath.BuildTaskXml(exePath, userId, author);
        var tempXml = Path.Combine(Path.GetTempPath(), $"pdi-autostart-{Guid.NewGuid():N}.xml");
        try
        {
            // 先写入 UTF-16 LE（含 BOM）XML 并关闭写句柄。
            var encoding = Encoding.Unicode;
            var preamble = encoding.GetPreamble();
            var body = encoding.GetBytes(xml);
            var xmlBytes = new byte[preamble.Length + body.Length];
            Buffer.BlockCopy(preamble, 0, xmlBytes, 0, preamble.Length);
            Buffer.BlockCopy(body, 0, xmlBytes, preamble.Length, body.Length);
            using (var stream = new FileStream(tempXml, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(xmlBytes, 0, xmlBytes.Length);
                stream.Flush(flushToDisk: true);
            }

            // 重新以“只读 + FileShare.Read”打开并保持到 schtasks 结束：
            // 只允许其他进程读取（schtasks 可正常打开），拒绝任何进程改写/替换/删除/改名；
            // 打开后先校验文件内容哈希，挡住关闭写句柄后、重新打开前被掉包的竞态。
            // %TEMP% 同用户低完整性进程可访问，否则任务 XML 可能被篡改成提权任务的载荷。
            using (var verify = new FileStream(tempXml, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var expectedHash = SHA256.HashData(xmlBytes);
                var actualHash = SHA256.HashData(verify);
                if (!CryptographicOperations.FixedTimeEquals(expectedHash, actualHash))
                {
                    throw new InvalidOperationException("临时任务 XML 在导入前被其他进程修改，已中止创建自启任务。");
                }
                var r = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{tempXml}\" /F");
                if (r.Success)
                {
                    return true;
                }
                AppLogger.Warn($"XML 导入创建自启任务失败，回退命令行方式：{r.Text.Trim()}");
            }
        }
        finally
        {
            try { if (File.Exists(tempXml)) File.Delete(tempXml); } catch { }
        }

        // 极端环境回退命令行创建
        var fallbackArgs = $"/Create /TN \"{TaskName}\" /TR \"\\\"{exePath}\\\"\" /SC ONLOGON /RL HIGHEST /F";
        var fallback = RunSchtasks(fallbackArgs);
        if (!fallback.Success)
        {
            AppLogger.Info($"创建自启任务失败：{fallback.Text.Trim()}");
            return false;
        }
        return true;
    }

    private static (string UserId, string Author) GetCurrentUserIdentity()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var sid = identity.User?.Value;
            var name = identity.Name;
            var userId = !string.IsNullOrWhiteSpace(sid) ? sid : name;
            return (userId, name);
        }
        catch
        {
            return (Environment.UserName, Environment.UserName);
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

    private static (bool Success, string Text) RunSchtasks(string arguments, bool utf8Output = false)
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
        if (utf8Output)
        {
            psi.StandardOutputEncoding = Encoding.UTF8;
        }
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
