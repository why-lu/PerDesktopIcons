using System.Diagnostics;
using System.Text;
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
    private static readonly TimeSpan CliTimeout = TimeSpan.FromSeconds(10);
    private static readonly object ListCacheLock = new();
    private static List<WallpaperItem>? _listCache;
    private static long _listCacheAtTicks;
    private const long ListCacheTtlMs = 5000;
    private static readonly JsonDocumentOptions LenientJson = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>检测 WE 是否安装，返回安装目录（找不到返回 null）。</summary>
    public static string? FindInstallDir()
    {
        try
        {
            var uninstalls = new[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 431960",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 431960",
            };
            foreach (var path in uninstalls)
            {
                // 只信任 HKLM：本程序以管理员运行，不能依据普通用户可写的 HKCU 项去执行任意目录的程序
                using var key = Registry.LocalMachine.OpenSubKey(path);
                var loc = key?.GetValue("InstallLocation") as string;
                if (!string.IsNullOrWhiteSpace(loc) &&
                    Path.IsPathFullyQualified(loc.Trim()) &&
                    Directory.Exists(loc.Trim()))
                {
                    return Path.GetFullPath(loc.Trim());
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"查 WE 注册表失败：{ex.Message}");
        }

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
            using var doc = JsonDocument.Parse(File.ReadAllText(configPath), LenientJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            foreach (var prop in root.EnumerateObject())
            {
                if (prop.Name.StartsWith('?')) continue;
                // 配置里任意一个显示器/字段类型异常时跳过该分支，不能让整份 WE 配置解析失败。
                if (prop.Value.ValueKind != JsonValueKind.Object ||
                    !prop.Value.TryGetProperty("general", out var general) ||
                    general.ValueKind != JsonValueKind.Object ||
                    !general.TryGetProperty("wallpaperconfig", out var wc) ||
                    wc.ValueKind != JsonValueKind.Object ||
                    !wc.TryGetProperty("selectedwallpapers", out var sel) ||
                    sel.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                foreach (var monitor in sel.EnumerateObject())
                {
                    if (monitor.Value.ValueKind == JsonValueKind.Object &&
                        monitor.Value.TryGetProperty("file", out var file) &&
                        file.ValueKind == JsonValueKind.String)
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

    /// <summary>根据安装目录推导所有壁纸扫描根目录（兼容任意 Steam 库路径，不再写死 SteamLibrary）。</summary>
    private static List<string> GetWallpaperRoots(string installDir)
    {
        var roots = new List<string>
        {
            Path.Combine(installDir, "projects", "myprojects"),
            Path.Combine(installDir, "projects", "defaultprojects"),
        };

        // 优先从 <steamapps>\common\wallpaper_engine 向上两级推导对应的 steamapps\workshop\content\431960
        try
        {
            var steamAppsDir = Path.GetFullPath(Path.Combine(installDir, "..", ".."));
            if (string.Equals(Path.GetFileName(steamAppsDir), "steamapps", StringComparison.OrdinalIgnoreCase))
            {
                roots.Add(Path.Combine(steamAppsDir, "workshop", "content", SteamAppId));
            }
        }
        catch { /* 忽略路径解析异常 */ }

        var drive = Path.GetPathRoot(installDir);
        if (!string.IsNullOrEmpty(drive))
        {
            roots.Add(Path.Combine(drive, "SteamLibrary", "steamapps", "workshop", "content", SteamAppId));
        }

        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>列出 WE 可用壁纸路径。</summary>
    public static IReadOnlyList<string> ListWallpapers() =>
        ListWallpaperItems().Select(w => w.Path).ToList();

    /// <summary>
    /// 列出 WE 壁纸（带预览路径和标题），供设置窗口显示缩略图。
    /// 扫描需要遍历全部创意工坊目录并读取每个 project.json，这里做 5 秒短缓存并返回副本：
    /// 壁纸页刷新时 WE 与 frame-rust 两个来源会先后扫描同一批库，短时间内的重复/并发调用直接复用结果。
    /// </summary>
    public static IReadOnlyList<WallpaperItem> ListWallpaperItems()
    {
        lock (ListCacheLock)
        {
            var now = Environment.TickCount64;
            var age = now - _listCacheAtTicks;
            if (_listCache is not null && age >= 0 && age < ListCacheTtlMs)
            {
                return CloneItems(_listCache);
            }
            var scanned = ScanWallpaperItems();
            _listCache = scanned;
            _listCacheAtTicks = now;
            return CloneItems(scanned);
        }
    }

    private static List<WallpaperItem> CloneItems(List<WallpaperItem> source) =>
        source.Select(item => new WallpaperItem
        {
            Path = item.Path,
            FileName = item.FileName,
            PreviewPath = item.PreviewPath,
        }).ToList();

    private static List<WallpaperItem> ScanWallpaperItems()
    {
        var result = new List<WallpaperItem>();
        var dir = FindInstallDir();
        if (dir is null) return result;

        foreach (var root in GetWallpaperRoots(dir))
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var d in Directory.GetDirectories(root))
                {
                    try
                    {
                        var files = Directory.GetFiles(d);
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

                        var preview = files.FirstOrDefault(f =>
                            Path.GetFileName(f).Equals("preview.gif", StringComparison.OrdinalIgnoreCase))
                            ?? files.FirstOrDefault(f =>
                                Path.GetFileName(f).Equals("preview.jpg", StringComparison.OrdinalIgnoreCase))
                            ?? files.FirstOrDefault(f =>
                                Path.GetFileName(f).Equals("preview.png", StringComparison.OrdinalIgnoreCase))
                            ?? string.Empty;

                        var title = ReadProjectTitle(Path.Combine(d, "project.json"))
                                    ?? Path.GetFileName(d);

                        result.Add(new WallpaperItem
                        {
                            Path = main,
                            PreviewPath = preview,
                            FileName = title,
                        });
                    }
                    catch (Exception ex)
                    {
                        // 单个创意工坊目录瞬时不可读（权限/占用）不应中断其余壁纸的列出
                        AppLogger.Info($"列 WE 壁纸目录失败 {Path.GetFileName(d)}：{ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Info($"列 WE 壁纸失败 {root}：{ex.Message}");
            }
        }
        return result;
    }

    private static string? ReadProjectTitle(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            using var doc = JsonDocument.Parse(json, LenientJson);
            if (doc.RootElement.TryGetProperty("title", out var title))
            {
                var t = title.GetString();
                if (!string.IsNullOrWhiteSpace(t)) return t;
            }
        }
        catch
        {
            // 非法 JSON 或非常规编码时回退到目录名
        }
        return null;
    }

    /// <summary>检测 Wallpaper Engine 主进程当前是否正在运行。</summary>
    public static bool IsRunning() =>
        IsProcessRunning("wallpaper64") || IsProcessRunning("wallpaper32");

    private static (string Dir, string Exe)? FindExecutable()
    {
        var dir = FindInstallDir();
        if (dir is null)
        {
            return null;
        }
        var exe = Path.Combine(dir, "wallpaper64.exe");
        if (!File.Exists(exe))
        {
            exe = Path.Combine(dir, "wallpaper32.exe");
        }
        return File.Exists(exe) ? (dir, exe) : null;
    }

    private static bool IsProcessRunning(string name)
    {
        var procs = Process.GetProcessesByName(name);
        try
        {
            return procs.Length > 0;
        }
        finally
        {
            foreach (var p in procs)
            {
                p.Dispose();
            }
        }
    }

    /// <summary>
    /// 关闭当前所有显示器上正在渲染的 WE 壁纸（官方 CLI：-control closeWallpaper），
    /// 让出 WorkerW 渲染层以露出 Windows 原生系统/Bing 静态壁纸，同时保留 WE 进程常驻。
    /// 若 WE 当前未运行则直接跳过，绝不额外拉起进程。
    /// </summary>
    public static async Task<bool> CloseWallpaperAsync()
    {
        if (!IsRunning())
        {
            return true;
        }
        var target = FindExecutable();
        if (target is null)
        {
            return false;
        }
        var (dir, exe) = target.Value;

        Process? proc = null;
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = dir,
            };
            psi.ArgumentList.Add("-control");
            psi.ArgumentList.Add("closeWallpaper");
            proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }
            using var cts = new CancellationTokenSource(CliTimeout);
            // 同时排空 stdout/stderr，避免 CLI 往未读取的 stderr 写满管道缓冲区后阻塞到超时。
            var drainOut = proc.StandardOutput.ReadToEndAsync();
            var drainErr = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            await Task.WhenAll(drainOut, drainErr).ConfigureAwait(false);
            var ok = proc.ExitCode == 0;
            AppLogger.Info($"WE 退让桌面（closeWallpaper）命令送达={ok}");
            return ok;
        }
        catch (OperationCanceledException)
        {
            try { if (proc is not null && !proc.HasExited) proc.Kill(); } catch { }
            AppLogger.Warn($"WE 退让桌面超时（>{CliTimeout.TotalSeconds}s）");
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"WE 退让桌面失败：{ex.Message}");
            return false;
        }
        finally
        {
            proc?.Dispose();
        }
    }

    /// <summary>
    /// 切换 WE 壁纸。官方 CLI：-control openWallpaper -file &lt;path&gt; -monitor 0。
    /// 进程句柄安全释放，并带 10 秒 CLI 超时保护避免挂死。
    /// </summary>
    public static async Task<bool> ApplyWallpaperAsync(string wallpaperPath)
    {
        var target = FindExecutable();
        if (target is null || !File.Exists(wallpaperPath))
        {
            AppLogger.Info($"WE 切换跳过：安装={target?.Dir ?? "无"} 壁纸存在={File.Exists(wallpaperPath)}");
            return false;
        }
        var (dir, exe) = target.Value;

        Process? proc = null;
        try
        {
            var running = IsRunning();
            if (!running)
            {
                using var starter = Process.Start(new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    WorkingDirectory = dir,
                });
                await Task.Delay(3000).ConfigureAwait(false);
            }

            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = dir,
            };
            psi.ArgumentList.Add("-control");
            psi.ArgumentList.Add("openWallpaper");
            psi.ArgumentList.Add("-file");
            psi.ArgumentList.Add(wallpaperPath);
            psi.ArgumentList.Add("-monitor");
            psi.ArgumentList.Add("0");
            proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }
            using var cts = new CancellationTokenSource(CliTimeout);
            var drainOut = proc.StandardOutput.ReadToEndAsync();
            var drainErr = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            await Task.WhenAll(drainOut, drainErr).ConfigureAwait(false);
            var ok = proc.ExitCode == 0;
            AppLogger.Info($"WE 切换壁纸：{Path.GetFileName(wallpaperPath)} 命令送达={ok}（原先运行={running}）");
            return ok;
        }
        catch (OperationCanceledException)
        {
            try { if (proc is not null && !proc.HasExited) proc.Kill(); } catch { }
            AppLogger.Warn($"WE 切换壁纸超时（>{CliTimeout.TotalSeconds}s）：{Path.GetFileName(wallpaperPath)}");
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"WE 切换失败：{ex.Message}");
            return false;
        }
        finally
        {
            proc?.Dispose();
        }
    }

    /// <summary>读取 WE 当前壁纸（用官方 -control getWallpaper，权威）。</summary>
    public static string? GetCurrentWallpaperFromCli()
    {
        var target = FindExecutable();
        if (target is null) return null;
        var (dir, exe) = target.Value;
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = dir,
            };
            psi.ArgumentList.Add("-control");
            psi.ArgumentList.Add("getWallpaper");
            psi.ArgumentList.Add("-monitor");
            psi.ArgumentList.Add("0");
            using var proc = Process.Start(psi);
            if (proc is null) return null;
            // 同时读取 stdout/stderr，避免 CLI 把错误输出写到未排空的 stderr 管道时阻塞
            var readTask = proc.StandardOutput.ReadToEndAsync();
            var errorTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(3000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            if (errorTask.Wait(1000)) _ = errorTask.Result;
            var output = readTask.Wait(1000) ? readTask.Result.Trim() : string.Empty;
            return string.IsNullOrEmpty(output) ? null : output;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"WE 读当前壁纸失败：{ex.Message}");
            return null;
        }
    }
}
