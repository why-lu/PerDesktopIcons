using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// Lively Wallpaper 集成：检测安装（兼容 Installer 与 Microsoft Store 版）、列出壁纸库、通过官方 CLI 切换壁纸。
/// </summary>
public static class LivelyWallpaperService
{
    private static readonly TimeSpan CliTimeout = TimeSpan.FromSeconds(10);

    /// <summary>检测 Lively 安装，返回主程序目录或 Store 安装路径（找不到返回 null）。</summary>
    public static string? FindInstallDir()
    {
        var dir = FindDesktopInstallDir();
        if (!string.IsNullOrEmpty(dir))
        {
            return dir;
        }

        // Microsoft Store 版：优先检查 Store exe，若只检测到壁纸库目录也视为已安装
        var storeExe = FindStoreExe();
        if (!string.IsNullOrEmpty(storeExe))
        {
            return Path.GetDirectoryName(storeExe);
        }
        var lib = GetLibraryRoot();
        return lib is not null && Directory.Exists(lib) ? lib : null;
    }

    private static string? FindDesktopInstallDir()
    {
        try
        {
            var paths = new[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
            };
            foreach (var basePath in paths)
            {
                using var root = Registry.LocalMachine.OpenSubKey(basePath);
                if (root is null) continue;
                foreach (var sub in root.GetSubKeyNames())
                {
                    if (!sub.Contains("Lively", StringComparison.OrdinalIgnoreCase)) continue;
                    using var key = root.OpenSubKey(sub);
                    var name = key?.GetValue("DisplayName") as string;
                    if (name is null || !name.Contains("Lively", StringComparison.OrdinalIgnoreCase)) continue;
                    var loc = key?.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrEmpty(loc) && Directory.Exists(loc) && File.Exists(Path.Combine(loc, "Lively.exe")))
                    {
                        return loc;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"查 Lively 注册表失败：{ex.Message}");
        }

        var candidates = new[]
        {
            @"C:\Program Files\Lively Wallpaper",
            @"C:\Program Files (x86)\Lively Wallpaper",
        };
        return candidates.FirstOrDefault(d => Directory.Exists(d) && File.Exists(Path.Combine(d, "Lively.exe")));
    }

    private static string? FindStoreExe()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new[]
        {
            Path.Combine(local, "Microsoft", "WindowsApps", "Lively.exe"),
            Path.Combine(local, "Apps", "2N1BE27Y0DW2T", "Lively.exe"),
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? FindExe()
    {
        var dir = FindDesktopInstallDir();
        if (!string.IsNullOrEmpty(dir))
        {
            var exe = Path.Combine(dir, "Lively.exe");
            if (File.Exists(exe)) return exe;
        }
        return FindStoreExe();
    }

    private static string? GetLibraryRoot()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var installer = Path.Combine(local, "Lively Wallpaper", "Library", "wallpapers");
        if (Directory.Exists(installer)) return installer;

        var packages = Path.Combine(local, "Packages");
        try
        {
            if (Directory.Exists(packages))
            {
                foreach (var p in Directory.GetDirectories(packages))
                {
                    if (!Path.GetFileName(p).Contains("LivelyWallpaper", StringComparison.OrdinalIgnoreCase)) continue;
                    var store = Path.Combine(p, "LocalCache", "Local", "Lively Wallpaper", "Library", "wallpapers");
                    if (Directory.Exists(store)) return store;
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"查 Lively Store 库失败：{ex.Message}");
        }
        return Directory.Exists(installer) ? installer : null;
    }

    /// <summary>扫描 Lively 壁纸库，返回可用壁纸（目录 + 标题）。</summary>
    public static IReadOnlyList<WallpaperItem> ListWallpaperItems()
    {
        var result = new List<WallpaperItem>();
        var root = GetLibraryRoot();
        if (root is null) return result;

        try
        {
            foreach (var d in Directory.GetDirectories(root))
            {
                var info = Path.Combine(d, "LivelyInfo.json");
                if (!File.Exists(info)) continue;

                var title = Path.GetFileName(d);
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(info));
                    if (doc.RootElement.TryGetProperty("Title", out var t))
                    {
                        title = t.GetString() ?? title;
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"读 LivelyInfo 失败 {d}：{ex.Message}");
                }

                result.Add(new WallpaperItem
                {
                    Path = d,
                    FileName = title,
                    PreviewPath = FindPreviewImage(d) ?? string.Empty,
                });
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"列 Lively 壁纸失败：{ex.Message}");
        }
        return result;
    }

    private static string? FindPreviewImage(string dir)
    {
        var exts = new[] { ".png", ".jpg", ".jpeg", ".webp", ".gif" };
        try
        {
            return Directory.GetFiles(dir)
                .FirstOrDefault(f => exts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 切换 Lively 壁纸。并发读取 stdout/stderr 并带 10 秒超时，杜绝缓冲区写满导致的死锁或挂起。
    /// </summary>
    public static async Task<bool> ApplyWallpaperAsync(string wallpaperPath)
    {
        var exe = FindExe();
        if (exe is null || string.IsNullOrEmpty(wallpaperPath))
        {
            AppLogger.Info($"Lively 切换跳过：exe={exe ?? "无"} 路径={wallpaperPath}");
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
            };
            psi.ArgumentList.Add("setwp");
            psi.ArgumentList.Add("--file");
            psi.ArgumentList.Add(wallpaperPath);
            psi.ArgumentList.Add("--monitor");
            psi.ArgumentList.Add("0");
            using var proc = Process.Start(psi);
            if (proc is null) return false;

            using var cts = new CancellationTokenSource(CliTimeout);
            var outTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var errTask = proc.StandardError.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);
            await Task.WhenAll(outTask, errTask);

            var ok = proc.ExitCode == 0;
            var err = errTask.Result.Trim();
            AppLogger.Info($"Lively 切换壁纸：{Path.GetFileName(wallpaperPath)} 成功={ok}{(ok ? "" : $" 错误={err}")}");
            return ok;
        }
        catch (OperationCanceledException)
        {
            AppLogger.Warn($"Lively 切换壁纸超时（>{CliTimeout.TotalSeconds}s）：{Path.GetFileName(wallpaperPath)}");
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"Lively 切换失败：{ex.Message}");
            return false;
        }
    }
}
