using System.Text.Json;
using Microsoft.Win32;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// Lively Wallpaper 集成：检测安装、列出壁纸库、通过官方命令行切换壁纸。
/// Lively 是免费开源的动态壁纸应用（GitHub: rocksdanister/lively），无需 API key。
/// 官方命令行：Lively.exe setwp --file &lt;path&gt; --monitor &lt;id&gt;
/// 参考：https://github.com/rocksdanister/lively/wiki/Command-Line-Controls
/// </summary>
public static class LivelyWallpaperService
{
    /// <summary>检测 Lively 安装，返回主程序目录（找不到返回 null）。</summary>
    public static string? FindInstallDir()
    {
        // 1) 注册表卸载项（installer 版）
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

        // 2) 常见安装路径
        var candidates = new[]
        {
            @"C:\Program Files\Lively Wallpaper",
            @"C:\Program Files (x86)\Lively Wallpaper",
        };
        var found = candidates.FirstOrDefault(d => Directory.Exists(d) && File.Exists(Path.Combine(d, "Lively.exe")));
        if (found is not null) return found;

        // 3) Microsoft Store 版：从 AppData 的壁纸库反推（库目录存在即认为已安装）
        var lib = GetLibraryRoot();
        if (lib is not null && Directory.Exists(lib))
        {
            return null; // 库存在但 exe 路径特殊，切换时用 FindExe() 再定位
        }
        return null;
    }

    /// <summary>定位可执行的 Lively.exe（installer 版或 Store 版均尝试）。</summary>
    private static string? FindExe()
    {
        var dir = FindInstallDir();
        if (!string.IsNullOrEmpty(dir))
        {
            var exe = Path.Combine(dir, "Lively.exe");
            if (File.Exists(exe)) return exe;
        }
        // Store 版常见路径
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var storeExe = Path.Combine(local, "Apps", "2N1BE27Y0DW2T", "Lively.exe");
        if (File.Exists(storeExe)) return storeExe;
        return null;
    }

    /// <summary>Lively 壁纸库根目录（installer 版）。</summary>
    private static string? GetLibraryRoot()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var installer = Path.Combine(local, "Lively Wallpaper", "Library", "wallpapers");
        if (Directory.Exists(installer)) return installer;

        // Microsoft Store 版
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

    /// <summary>从壁纸目录里挑一张图片作为预览（找不到返回 null）。</summary>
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
    /// 切换 Lively 壁纸。官方 CLI：Lively.exe setwp --file &lt;path&gt; --monitor 0。
    /// 命令把指令交给已运行实例后退出；未运行时 Lively 会自动处理。
    /// 返回命令是否成功送达（退出码 0）。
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
            var psi = new System.Diagnostics.ProcessStartInfo(exe)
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
            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc is null) return false;
            var output = await proc.StandardOutput.ReadToEndAsync();
            var err = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            var ok = proc.ExitCode == 0;
            AppLogger.Info($"Lively 切换壁纸：{Path.GetFileName(wallpaperPath)} 成功={ok}{(ok ? "" : $" 错误={err.Trim()}")}");
            return ok;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"Lively 切换失败：{ex.Message}");
            return false;
        }
    }
}
