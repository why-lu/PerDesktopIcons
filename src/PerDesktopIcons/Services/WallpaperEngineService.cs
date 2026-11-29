using System.Text.Json;
using Microsoft.Win32;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// Wallpaper Engine 集成：检测安装、读取当前壁纸、列出可用壁纸、切换壁纸。
/// WE 是 Steam 应用（appid 431960），配置在 install\config.json，
/// 当前壁纸记录于 general.wallpaperconfig.selectedwallpapers.Monitor0.file。
/// </summary>
public static class WallpaperEngineService
{
    private const string SteamAppId = "431960";

    private sealed class WeConfig
    {
        public string? Installdirectory { get; set; }
        // JSON 顶层用户名不定，用 JsonElement 处理
    }

    /// <summary>检测 WE 是否安装，返回安装目录（找不到返回 null）。</summary>
    public static string? FindInstallDir()
    {
        // 1) 注册表卸载项（Steam 安装的标准位置）
        try
        {
            var uninstalls = new[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 431960",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 431960",
            };
            foreach (var path in uninstalls)
            {
                using var key = Registry.LocalMachine.OpenSubKey(path) ?? Registry.CurrentUser.OpenSubKey(path);
                var loc = key?.GetValue("InstallLocation") as string;
                if (!string.IsNullOrEmpty(loc) && Directory.Exists(loc))
                {
                    return loc;
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"查 WE 注册表失败：{ex.Message}");
        }

        // 2) 常见路径
        var candidates = new[]
        {
            @"D:\SteamLibrary\steamapps\common\wallpaper_engine",
            @"C:\Program Files (x86)\Steam\steamapps\common\wallpaper_engine",
            @"C:\Program Files\Steam\steamapps\common\wallpaper_engine",
        };
        return candidates.FirstOrDefault(d => Directory.Exists(d) && File.Exists(Path.Combine(d, "wallpaper64.exe")));
    }

    /// <summary>读取 WE 当前壁纸路径（从 config.json）。</summary>
    public static string? GetCurrentWallpaper()
    {
        var dir = FindInstallDir();
        if (dir is null) return null;
        return ReadSelectedWallpaper(Path.Combine(dir, "config.json"));
    }

    private static string? ReadSelectedWallpaper(string configPath)
    {
        try
        {
            if (!File.Exists(configPath)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
            var root = doc.RootElement;
            // 跳过 "?installdirectory"，找用户对象（含 general）
            foreach (var prop in root.EnumerateObject())
            {
                if (prop.Name.StartsWith('?')) continue;
                if (!prop.Value.TryGetProperty("general", out var general)) continue;
                if (!general.TryGetProperty("wallpaperconfig", out var wc)) continue;
                if (!wc.TryGetProperty("selectedwallpapers", out var sel)) continue;
                foreach (var monitor in sel.EnumerateObject())
                {
                    if (monitor.Value.TryGetProperty("file", out var file))
                    {
                        var path = file.GetString();
                        if (!string.IsNullOrEmpty(path)) return path;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"读 WE 配置失败：{ex.Message}");
        }
        return null;
    }

    /// <summary>列出 WE 可用壁纸（projects + Steam workshop）。</summary>
    public static IReadOnlyList<string> ListWallpapers()
    {
        var result = new List<string>();
        var dir = FindInstallDir();
        if (dir is null) return result;

        var roots = new List<string>
        {
            Path.Combine(dir, "projects", "myprojects"),
            Path.Combine(dir, "projects", "defaultprojects"),
        };
        // Steam workshop 目录（与 install 同盘推断）
        var drive = Path.GetPathRoot(dir);
        if (!string.IsNullOrEmpty(drive))
        {
            roots.Add(Path.Combine(drive, "SteamLibrary", "steamapps", "workshop", "content", SteamAppId));
        }

        var exts = new[] { ".pkg", ".mp4", ".jpg", ".jpeg", ".png", ".webp", ".gif" };
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var d in Directory.GetDirectories(root))
                {
                    // 优先主壁纸文件（scene.pkg / 视频 / 图片），避免拿到 preview.gif
                    var files = Directory.GetFiles(d);
                    var file = files.FirstOrDefault(f =>
                        Path.GetFileName(f).Equals("scene.pkg", StringComparison.OrdinalIgnoreCase))
                        ?? files.FirstOrDefault(f =>
                        {
                            var ext = Path.GetExtension(f);
                            return (ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
                                    ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                                    ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)) &&
                                   !Path.GetFileName(f).StartsWith("preview", StringComparison.OrdinalIgnoreCase);
                        });
                    if (file is not null) result.Add(file);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Info($"列 WE 壁纸失败 {root}：{ex.Message}");
            }
        }
        return result;
    }

    /// <summary>
    /// 列出 WE 壁纸（带预览路径和标题），供设置窗口显示缩略图。
    /// </summary>
    public static IReadOnlyList<WallpaperItem> ListWallpaperItems()
    {
        var result = new List<WallpaperItem>();
        var dir = FindInstallDir();
        if (dir is null) return result;

        var roots = new List<string>
        {
            Path.Combine(dir, "projects", "myprojects"),
            Path.Combine(dir, "projects", "defaultprojects"),
        };
        var drive = Path.GetPathRoot(dir);
        if (!string.IsNullOrEmpty(drive))
        {
            roots.Add(Path.Combine(drive, "SteamLibrary", "steamapps", "workshop", "content", SteamAppId));
        }

        var mediaExts = new[] { ".pkg", ".mp4", ".jpg", ".jpeg", ".png", ".webp", ".gif" };
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var d in Directory.GetDirectories(root))
                {
                    var files = Directory.GetFiles(d);
                    // 主壁纸文件：优先 scene.pkg，其次非 preview 的图片/视频
                    var main = files.FirstOrDefault(f =>
                        Path.GetFileName(f).Equals("scene.pkg", StringComparison.OrdinalIgnoreCase))
                        ?? files.FirstOrDefault(f =>
                        {
                            var ext = Path.GetExtension(f);
                            return (ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
                                    ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                                    ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)) &&
                                   !Path.GetFileName(f).StartsWith("preview", StringComparison.OrdinalIgnoreCase);
                        });
                    if (main is null) continue;

                    // 预览图
                    var preview = files.FirstOrDefault(f =>
                        Path.GetFileName(f).Equals("preview.gif", StringComparison.OrdinalIgnoreCase))
                        ?? files.FirstOrDefault(f =>
                        Path.GetFileName(f).Equals("preview.jpg", StringComparison.OrdinalIgnoreCase))
                        ?? files.FirstOrDefault(f =>
                        Path.GetFileName(f).Equals("preview.png", StringComparison.OrdinalIgnoreCase))
                        ?? string.Empty;

                    // 标题：优先 project.json 的 title
                    var title = ReadProjectTitle(Path.Combine(d, "project.json"))
                                ?? Path.GetFileName(d);

                    result.Add(new WallpaperItem
                    {
                        Path = main,
                        PreviewPath = preview,
                        FileName = title,
                    });
                }
            }
            catch (Exception ex)
            {
                AppLogger.Info($"列 WE 壁纸失败 {root}：{ex.Message}");
            }
        }
        return result;
    }

    /// <summary>读 project.json 的 title（编码容错）。</summary>
    private static string? ReadProjectTitle(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var json = File.ReadAllText(path, System.Text.Encoding.UTF8);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("title", out var title))
            {
                var t = title.GetString();
                if (!string.IsNullOrWhiteSpace(t)) return t;
            }
        }
        catch
        {
            // 编码不标准时尝试 GBK
            try
            {
                var json = File.ReadAllText(path, System.Text.Encoding.GetEncoding("GBK"));
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("title", out var title))
                {
                    return title.GetString();
                }
            }
            catch { /* 忽略 */ }
        }
        return null;
    }

    /// <summary>
    /// 切换 WE 壁纸。官方 CLI：-control openWallpaper -file &lt;path&gt; -monitor 0（WE 必须已在运行）。
    /// 命令进程把指令交给已运行实例后退出；未运行时先启动 WE 并等待。
    /// 返回命令是否成功送达（退出码 0）。
    /// 参考：https://help.wallpaperengine.io/functionality/cli.html
    /// </summary>
    public static async Task<bool> ApplyWallpaperAsync(string wallpaperPath)
    {
        var dir = FindInstallDir();
        if (dir is null || !File.Exists(wallpaperPath))
        {
            AppLogger.Info($"WE 切换跳过：安装={dir ?? "无"} 壁纸存在={File.Exists(wallpaperPath)}");
            return false;
        }
        var exe = Path.Combine(dir, "wallpaper64.exe");
        if (!File.Exists(exe))
        {
            exe = Path.Combine(dir, "wallpaper32.exe");
        }
        if (!File.Exists(exe))
        {
            return false;
        }

        try
        {
            var running = System.Diagnostics.Process.GetProcessesByName("wallpaper64").Length > 0 ||
                          System.Diagnostics.Process.GetProcessesByName("wallpaper32").Length > 0;
            if (!running)
            {
                // WE 未运行：先无参启动，等待初始化
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    WorkingDirectory = dir,
                });
                await Task.Delay(3000);
            }

            var psi = new System.Diagnostics.ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
                WorkingDirectory = dir,
            };
            psi.ArgumentList.Add("-control");
            psi.ArgumentList.Add("openWallpaper");
            psi.ArgumentList.Add("-file");
            psi.ArgumentList.Add(wallpaperPath);
            psi.ArgumentList.Add("-monitor");
            psi.ArgumentList.Add("0");
            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc is null)
            {
                return false;
            }
            await proc.WaitForExitAsync();
            var ok = proc.ExitCode == 0;
            AppLogger.Info($"WE 切换壁纸：{Path.GetFileName(wallpaperPath)} 命令送达={ok}（原先运行={running}）");
            return ok;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"WE 切换失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>读取 WE 当前壁纸（用官方 -control getWallpaper，权威）。</summary>
    public static string? GetCurrentWallpaperFromCli()
    {
        var dir = FindInstallDir();
        if (dir is null) return null;
        var exe = Path.Combine(dir, "wallpaper64.exe");
        if (!File.Exists(exe)) return null;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
                WorkingDirectory = dir,
            };
            psi.ArgumentList.Add("-control");
            psi.ArgumentList.Add("getWallpaper");
            psi.ArgumentList.Add("-monitor");
            psi.ArgumentList.Add("0");
            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc is null) return null;
            var output = proc.StandardOutput.ReadToEnd().Trim();
            proc.WaitForExit(3000);
            return string.IsNullOrEmpty(output) ? null : output;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"WE 读当前壁纸失败：{ex.Message}");
            return null;
        }
    }
}
