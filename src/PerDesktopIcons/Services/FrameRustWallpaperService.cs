using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using PerDesktopIcons.Models;
using PerDesktopIcons.Native;

namespace PerDesktopIcons.Services;

/// <summary>
/// frame-rust 集成：检测安装、读取当前壁纸与设置、扫描壁纸库、通过官方 CLI
/// （bin\frame-tools.exe run-wallpaper）切换壁纸并回收 worker 进程。
/// frame-rust 的界面进程 frame-rust.exe 不负责实际渲染，壁纸由 frame-tools worker 承载；
/// 本服务按需拉起 worker，并在退让时结束 frame-tools worker 让出桌面层。
/// 参考：https://github.com/aliumutidiz/frame-rust
/// </summary>
public static class FrameRustWallpaperService
{
    private static readonly object Gate = new();
    private static Process? _worker;
    private static int _readyEventSeq;
    private static readonly string[] VideoExts = { ".mp4", ".mkv", ".webm", ".mov", ".avi", ".m4v", ".wmv" };
    private static readonly string[] ImageExts = { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp" };

    private sealed record FrameRustSettings(
        string? CurrentWallpaper,
        string? DefaultMonitor,
        string? DisplayMode,
        IReadOnlyList<string> ExtraDirs,
        IReadOnlyList<string> Imported);

    /// <summary>检测 frame-rust 安装目录（找不到返回 null）。</summary>
    public static string? FindInstallDir()
    {
        foreach (var dir in CandidateRoots())
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                // 必须存在可用的 CLI worker，否则界面显示“已安装”但实际无法切换壁纸
                var hasWorker = File.Exists(Path.Combine(dir, "bin", "frame-tools.exe")) ||
                                File.Exists(Path.Combine(dir, "frame-tools.exe"));
                if (hasWorker)
                {
                    return Path.GetFullPath(dir);
                }
            }
            catch
            {
                // 忽略单个候选目录读取失败
            }
        }
        return null;
    }

    private static IEnumerable<string> CandidateRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var candidates = new List<string>
        {
            Path.Combine(local, "Programs", "frame-rust"),
            Path.Combine(programFiles, "frame-rust"),
            Path.Combine(programFilesX86, "frame-rust"),
        };

        // 只信任 HKLM 卸载注册表（本程序以管理员运行，不能根据普通用户可写的 HKCU 项去执行任意目录里的程序）。
        try
        {
            foreach (var basePath in new[]
                     {
                         @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                         @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
                     })
            {
                using var root = Registry.LocalMachine.OpenSubKey(basePath);
                if (root is null) continue;
                foreach (var sub in root.GetSubKeyNames())
                {
                    if (!sub.Contains("frame", StringComparison.OrdinalIgnoreCase)) continue;
                    using var key = root.OpenSubKey(sub);
                    var name = key?.GetValue("DisplayName") as string;
                    if (name is null || !name.Contains("frame-rust", StringComparison.OrdinalIgnoreCase)) continue;
                    if (key?.GetValue("InstallLocation") is string loc &&
                        !string.IsNullOrWhiteSpace(loc) &&
                        Path.IsPathFullyQualified(loc.Trim()) &&
                        Directory.Exists(loc.Trim()))
                    {
                        candidates.Insert(0, Path.GetFullPath(loc.Trim()));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"查 frame-rust 注册表失败：{ex.Message}");
        }

        return candidates
            .Where(d => !string.IsNullOrWhiteSpace(d) && Path.IsPathFullyQualified(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>定位 frame-tools.exe（优先安装目录 bin 子目录）。</summary>
    public static string? FindWorkerExe()
    {
        foreach (var dir in CandidateRoots())
        {
            try
            {
                foreach (var exe in new[] { Path.Combine(dir, "bin", "frame-tools.exe"), Path.Combine(dir, "frame-tools.exe") })
                {
                    if (File.Exists(exe)) return exe;
                }
            }
            catch
            {
                // 忽略单个候选目录读取失败
            }
        }
        return null;
    }

    public static bool IsInstalled() => FindInstallDir() is not null;

    private static string SettingsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "frame-rust", "settings.json");

    private static FrameRustSettings ReadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return new FrameRustSettings(null, "default", "per_monitor", Array.Empty<string>(), Array.Empty<string>());
            }
            var json = File.ReadAllText(SettingsPath);
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            var root = doc.RootElement;
            var monitor = root.TryGetProperty("default_monitor", out var dm) && dm.ValueKind == JsonValueKind.String
                ? dm.GetString()
                : "default";
            var displayMode = root.TryGetProperty("display_mode", out var mode) && mode.ValueKind == JsonValueKind.String
                ? mode.GetString()
                : "per_monitor";
            var current = WallpaperSourceMath.ParseFrameRustCurrentWallpaper(json, monitor);
            var extra = ReadStringArray(root, "extra_library_dirs");
            var imported = ReadStringArray(root, "imported_wallpapers");
            return new FrameRustSettings(current, monitor, displayMode, extra, imported);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"读 frame-rust 设置失败：{ex.Message}");
            return new FrameRustSettings(null, "default", "per_monitor", Array.Empty<string>(), Array.Empty<string>());
        }
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }
        var list = new List<string>();
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
            {
                list.Add(item.GetString()!.Trim());
            }
        }
        return list;
    }

    /// <summary>读取 frame-rust 当前保存的壁纸路径（settings.json → monitors）。</summary>
    public static string? GetCurrentWallpaper()
    {
        var current = ReadSettings().CurrentWallpaper;
        if (string.IsNullOrEmpty(current)) return null;
        return File.Exists(current) || Directory.Exists(current) ? current : null;
    }

    /// <summary>
    /// 列出 frame-rust 可用壁纸：复用 Wallpaper Engine 的期刊/创意工坊扫描（同一 Steam 库），
    /// 再补充 frame-rust 设置中的额外壁纸目录、导入壁纸与当前壁纸；缺失 WE 时回退扫描 Steam 库创意工坊目录。
    /// </summary>
    public static IReadOnlyList<WallpaperItem> ListWallpaperItems()
    {
        var result = new List<WallpaperItem>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddItem(WallpaperItem item)
        {
            if (string.IsNullOrWhiteSpace(item.Path)) return;
            string full;
            try { full = Path.GetFullPath(item.Path); } catch { return; }
            var fullNorm = full.TrimEnd('\\', '/');
            var isFolder = Directory.Exists(full);
            var dirNorm = (isFolder ? full : Path.GetDirectoryName(full) ?? full).TrimEnd('\\', '/');
            if (isFolder)
            {
                if (seenDirs.Contains(dirNorm)) return;
                // 之前可能已把该目录里的入口文件（如 scene.pkg）单独加入过；整目录可见后必须移除，
                // 否则同一个壁纸会以文件和目录两种形态重复出现（且目录才带 project.json/音频）。
                for (var i = result.Count - 1; i >= 0; i--)
                {
                    var existing = result[i];
                    if (Directory.Exists(existing.Path)) continue;
                    var parent = (Path.GetDirectoryName(existing.Path) ?? existing.Path).TrimEnd('\\', '/');
                    if (string.Equals(parent, dirNorm, StringComparison.OrdinalIgnoreCase))
                    {
                        seenPaths.Remove(existing.Path.TrimEnd('\\', '/'));
                        result.RemoveAt(i);
                    }
                }
                seenDirs.Add(dirNorm);
            }
            else if (seenDirs.Contains(dirNorm))
            {
                // 该目录已作为整目录壁纸加入，跳过其中的入口文件避免重复
                return;
            }
            if (!seenPaths.Add(fullNorm)) return;
            item.Path = full;
            result.Add(item);
        }

        // 1) 已安装 Wallpaper Engine 时，创意工坊 + WE 预设/我的项目与 frame-rust 的库来源一致
        var fromWe = false;
        try
        {
            var weItems = WallpaperEngineService.ListWallpaperItems();
            if (weItems.Count > 0)
            {
                fromWe = true;
                foreach (var item in weItems) AddItem(NormalizeWeItem(item));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"frame-rust 复用 WE 壁纸库失败：{ex.Message}");
        }

        // 2) 未检测到 WE 壁纸时，直接扫描 Steam 库的创意工坊目录（frame-rust 可独立使用）
        if (!fromWe)
        {
            foreach (var root in GetSteamWorkshopRoots())
            {
                try
                {
                    foreach (var d in Directory.GetDirectories(root))
                    {
                        var item = TryCreateFolderItem(d);
                        if (item is not null) AddItem(item);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"frame-rust 扫描创意工坊失败 {root}：{ex.Message}");
                }
            }
        }

        // 3) frame-rust 设置中的额外库目录、导入壁纸与当前壁纸
        var settings = ReadSettings();
        foreach (var extra in settings.ExtraDirs)
        {
            ScanLibraryRoot(extra, AddItem);
        }
        foreach (var imported in settings.Imported)
        {
            if (Directory.Exists(imported))
            {
                var item = TryCreateFolderItem(imported, force: true);
                if (item is not null) AddItem(item);
            }
            else if (File.Exists(imported))
            {
                var item = TryCreateFileItem(imported);
                if (item is not null) AddItem(item);
            }
        }
        if (!string.IsNullOrEmpty(settings.CurrentWallpaper) &&
            (File.Exists(settings.CurrentWallpaper) || Directory.Exists(settings.CurrentWallpaper)))
        {
            var item = Directory.Exists(settings.CurrentWallpaper)
                ? TryCreateFolderItem(settings.CurrentWallpaper, force: true)
                : TryCreateFileItem(settings.CurrentWallpaper);
            if (item is not null) AddItem(item);
        }
        return result;
    }

    /// <summary>
    /// WE 库返回的是项目目录内的入口文件路径（scene.pkg / 视频 / 图片）。
    /// frame-rust 按目录加载可正确读取 project.json 的属性、音频与预设，因此项目目录存在时把路径归一化为目录。
    /// </summary>
    private static WallpaperItem NormalizeWeItem(WallpaperItem item)
    {
        try
        {
            if (!File.Exists(item.Path)) return item;
            var dir = Path.GetDirectoryName(item.Path);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return item;
            var isProjectFolder =
                File.Exists(Path.Combine(dir, "project.json")) ||
                File.Exists(Path.Combine(dir, "scene.pkg")) ||
                File.Exists(Path.Combine(dir, "scene.json"));
            if (!isProjectFolder) return item;
            return new WallpaperItem
            {
                Path = dir,
                FileName = item.FileName,
                PreviewPath = item.PreviewPath,
            };
        }
        catch
        {
            return item;
        }
    }

    private static void ScanLibraryRoot(string root, Action<WallpaperItem> add)
    {
        if (!Directory.Exists(root)) return;
        try
        {
            foreach (var d in Directory.GetDirectories(root))
            {
                var item = TryCreateFolderItem(d);
                if (item is not null) add(item);
            }
            foreach (var f in Directory.GetFiles(root))
            {
                var item = TryCreateFileItem(f);
                if (item is not null) add(item);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"frame-rust 扫描额外壁纸目录失败 {root}：{ex.Message}");
        }
    }

    private static IEnumerable<string> GetSteamWorkshopRoots()
    {
        var roots = new List<string>();
        var steamDirs = new List<string>();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("SteamPath") is string steamPath && !string.IsNullOrWhiteSpace(steamPath))
            {
                steamDirs.Add(steamPath.Replace('/', '\\'));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"查 Steam 路径失败：{ex.Message}");
        }
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        steamDirs.Add(Path.Combine(pf86, "Steam"));
        steamDirs.Add(Path.Combine(pf, "Steam"));

        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var steam in steamDirs)
        {
            if (string.IsNullOrWhiteSpace(steam) || !Path.IsPathFullyQualified(steam) || !Directory.Exists(steam)) continue;
            libraries.Add(steam);
            var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            try
            {
                if (!File.Exists(vdf)) continue;
                foreach (var line in File.ReadLines(vdf))
                {
                    var match = System.Text.RegularExpressions.Regex.Match(
                        line, "\"path\"\\s+\"([^\"]+)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (!match.Success) continue;
                    var lib = match.Groups[1].Value.Replace("\\\\", "\\").Trim();
                    if (!string.IsNullOrWhiteSpace(lib) && Path.IsPathFullyQualified(lib)) libraries.Add(lib);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Info($"解析 Steam libraryfolders.vdf 失败：{ex.Message}");
            }
        }
        foreach (var lib in libraries)
        {
            var workshop = Path.Combine(lib, "steamapps", "workshop", "content", "431960");
            if (Directory.Exists(workshop)) roots.Add(workshop);
        }
        return roots.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static WallpaperItem? TryCreateFolderItem(string dir, bool force = false)
    {
        try
        {
            if (!Directory.Exists(dir)) return null;
            var files = Directory.GetFiles(dir);
            var names = files.Select(Path.GetFileName).Where(n => n is not null).Select(n => n!).ToList();
            var hasProject = names.Any(n =>
                n.Equals("project.json", StringComparison.OrdinalIgnoreCase) ||
                n.Equals("scene.pkg", StringComparison.OrdinalIgnoreCase) ||
                n.Equals("scene.json", StringComparison.OrdinalIgnoreCase));
            var hasMedia = files.Any(f => IsSupportedWallpaperFile(f));
            if (!hasProject && !hasMedia && !force) return null;

            var title = ReadProjectTitle(Path.Combine(dir, "project.json")) ?? Path.GetFileName(dir.TrimEnd('\\', '/'));
            var preview = PickPreview(files);
            return new WallpaperItem
            {
                Path = dir,
                FileName = title,
                PreviewPath = preview ?? string.Empty,
            };
        }
        catch
        {
            return null;
        }
    }

    private static WallpaperItem? TryCreateFileItem(string file)
    {
        try
        {
            if (!File.Exists(file) || !IsSupportedWallpaperFile(file)) return null;
            var ext = Path.GetExtension(file);
            var isImage = ImageExts.Contains(ext, StringComparer.OrdinalIgnoreCase);
            return new WallpaperItem
            {
                Path = file,
                FileName = Path.GetFileNameWithoutExtension(file),
                PreviewPath = isImage ? file : string.Empty,
            };
        }
        catch
        {
            return null;
        }
    }

    private static bool IsSupportedWallpaperFile(string file)
    {
        var name = Path.GetFileName(file);
        if (name.StartsWith("preview", StringComparison.OrdinalIgnoreCase)) return false;
        var ext = Path.GetExtension(file);
        if (VideoExts.Contains(ext, StringComparer.OrdinalIgnoreCase)) return true;
        if (ImageExts.Contains(ext, StringComparer.OrdinalIgnoreCase)) return true;
        if (ext.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".htm", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".pkg", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)) return true;
        return name.EndsWith(".model3.json", StringComparison.OrdinalIgnoreCase);
    }

    private static string? PickPreview(IEnumerable<string> files)
    {
        foreach (var preferred in new[] { "preview.gif", "preview.jpg", "preview.jpeg", "preview.png", "preview.webp" })
        {
            var match = files.FirstOrDefault(f => Path.GetFileName(f).Equals(preferred, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }
        return files.FirstOrDefault(f => ImageExts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
    }

    private static string? ReadProjectTitle(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            if (doc.RootElement.TryGetProperty("title", out var title) &&
                title.ValueKind == JsonValueKind.String)
            {
                var value = title.GetString();
                if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
            }
        }
        catch
        {
            // 非法 JSON 时回退目录名
        }
        return null;
    }

    /// <summary>检测 frame-rust 壁纸 worker（frame-tools 进程）当前是否正在运行。</summary>
    public static bool IsRunning()
    {
        lock (Gate)
        {
            if (_worker is not null)
            {
                try
                {
                    if (!_worker.HasExited) return true;
                }
                catch
                {
                    // worker 句柄失效按未运行处理
                }
                try { _worker.Dispose(); } catch { }
                _worker = null;
            }
        }
        return CountWorkers() > 0;
    }

    private static int CountWorkers()
    {
        var procs = Process.GetProcessesByName("frame-tools");
        try
        {
            var alive = 0;
            foreach (var p in procs)
            {
                try
                {
                    if (!p.HasExited) alive++;
                }
                catch
                {
                    // 进程刚退出
                }
            }
            return alive;
        }
        finally
        {
            foreach (var p in procs) p.Dispose();
        }
    }

    /// <summary>
    /// 让 frame-rust 退让桌面：结束所有 frame-tools 壁纸 worker（保留 frame-rust 托盘管理器），
    /// 以露出系统静态壁纸或其他动态引擎。
    /// </summary>
    public static async Task<bool> CloseWallpaperAsync()
    {
        try
        {
            var killed = await Task.Run(TerminateWorkers).ConfigureAwait(false);
            var remaining = CountWorkers();
            AppLogger.Info($"frame-rust 退让桌面：已结束 {killed} 个 worker，剩余 {remaining} 个");
            return remaining == 0;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"frame-rust 退让桌面失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 切换 frame-rust 壁纸：先结束已有 frame-tools worker，再以 CLI
    /// （frame-tools run-wallpaper &lt;path&gt; --no-tray [--all-displays|--monitor]）拉起新 worker。
    /// 不写 --save，不修改用户原本保存的 frame-rust 设置。
    /// </summary>
    public static async Task<bool> ApplyWallpaperAsync(string wallpaperPath, Func<bool>? stillWanted = null)
    {
        var workerExe = FindWorkerExe();
        string fullPath = string.Empty;
        try
        {
            if (!string.IsNullOrWhiteSpace(wallpaperPath))
            {
                fullPath = Path.GetFullPath(wallpaperPath.Trim());
            }
        }
        catch
        {
            // 非法路径按不存在处理
        }
        if (workerExe is null ||
            string.IsNullOrEmpty(fullPath) ||
            (!File.Exists(fullPath) && !Directory.Exists(fullPath)))
        {
            AppLogger.Info($"frame-rust 切换跳过：worker={workerExe ?? "无"} 壁纸存在={(!string.IsNullOrEmpty(fullPath) && (File.Exists(fullPath) || Directory.Exists(fullPath)))}");
            return false;
        }

        await Task.Run(TerminateWorkers).ConfigureAwait(false);
        if (stillWanted is not null && !stillWanted())
        {
            // 终止旧 worker 期间已有更新的壁纸请求或程序开始退出：不再拉起新 worker。
            AppLogger.Info("frame-rust 切换取消：已有更新的壁纸请求或程序正在退出");
            return false;
        }

        Process? proc = null;
        var readyEvent = IntPtr.Zero;
        try
        {
            var settings = ReadSettings();
            // 必传 --ready-event（与 frame-rust 自己的管理器一致）：桌面上只要存在最大化/全屏窗口，
            // frame-rust 就会按 pause_on_maximized / pause_on_fullscreen 暂停渲染；此时不带 --ready-event 启动的
            // worker 窗口一开始就是可见态，暂停分支不会绘制任何帧，桌面会一直停在上一个壁纸（点击壁纸看起来“不切换”）。
            // 带 --ready-event 时 worker 以隐藏窗口启动，暂停态下也会先渲染首帧、显示窗口再进入暂停，
            // 首帧完成后还会置位该事件，便于这里确认“确实已经切过去了”。
            var readyEventName = $"Local\\PerDesktopIcons-frame-rust-ready-{Environment.ProcessId}-{Interlocked.Increment(ref _readyEventSeq)}";
            readyEvent = NativeMethods.CreateEventW(IntPtr.Zero, true, false, readyEventName);
            // 不能重定向 worker 的 stdout/stderr：frame-tools 运行期间会持续 println!/eprintln!（启动横幅、加载统计、告警），
            // 输出一旦接到本进程持有的匿名管道，本进程退出/崩溃后管道读端关闭，Rust 打印会因 broken pipe panic，
            // 把退出时刚恢复、本应继续常驻的原 frame-rust 壁纸 worker 一起杀掉。
            // 不重定向时子进程在 CreateNoWindow 的隐藏控制台里运行，输出安全丢弃且可独立于本进程存活。
            var psi = new ProcessStartInfo(workerExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(workerExe)!,
            };
            foreach (var arg in WallpaperSourceMath.BuildFrameRustWorkerArguments(
                         fullPath, settings.DefaultMonitor, settings.DisplayMode, readyEventName))
            {
                psi.ArgumentList.Add(arg);
            }
            proc = Process.Start(psi);
            if (proc is null) return false;

            // 等首帧就绪事件（或进程提前退出）：事件由 worker 在首帧渲染并显示窗口后置位。
            // 超时仍未置位只说明场景还在加载（大场景首次解码较慢），保留进程继续加载，不按失败处理。
            var firstFrameReady = false;
            var deadline = Environment.TickCount64 + 1200;
            while (Environment.TickCount64 < deadline)
            {
                if (stillWanted is not null && !stillWanted())
                {
                    CancelStartedWorker(proc);
                    proc = null;
                    AppLogger.Info("frame-rust 切换已取消（更新的壁纸请求或程序正在退出），已结束刚启动的 worker");
                    return false;
                }
                if (proc.HasExited) break;
                if (readyEvent != IntPtr.Zero)
                {
                    if (NativeMethods.WaitForSingleObject(readyEvent, 100u) == 0)
                    {
                        firstFrameReady = true;
                        break;
                    }
                }
                else
                {
                    await Task.Delay(100).ConfigureAwait(false);
                }
            }
            if (stillWanted is not null && !stillWanted())
            {
                CancelStartedWorker(proc);
                proc = null;
                AppLogger.Info("frame-rust 切换已取消（更新的壁纸请求或程序正在退出），已结束刚启动的 worker");
                return false;
            }
            if (proc.HasExited)
            {
                AppLogger.Warn($"frame-rust 切换失败：worker 提前退出 code={proc.ExitCode}");
                proc.Dispose();
                return false;
            }

            lock (Gate)
            {
                _worker = proc;
            }
            var wallpaperName = Path.GetFileName(fullPath.TrimEnd('\\', '/'));
            AppLogger.Info(firstFrameReady
                ? $"frame-rust 切换壁纸：{wallpaperName} 首帧已就绪 worker=PID {proc.Id}"
                : $"frame-rust 切换壁纸：{wallpaperName} 已启动（加载中）worker=PID {proc.Id}");
            return true;
        }
        catch (Exception ex)
        {
            try { if (proc is not null && !proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            proc?.Dispose();
            AppLogger.Info($"frame-rust 切换失败：{ex.Message}");
            return false;
        }
        finally
        {
            if (readyEvent != IntPtr.Zero)
            {
                NativeMethods.CloseHandle(readyEvent);
            }
        }
    }

    private static void CancelStartedWorker(Process? proc)
    {
        try
        {
            if (proc is not null && !proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(1500);
            }
        }
        catch
        {
            // 进程可能已退出
        }
        finally
        {
            proc?.Dispose();
        }
    }

    private static int TerminateWorkers()
    {
        Process? tracked;
        lock (Gate)
        {
            tracked = _worker;
            _worker = null;
        }
        var killed = 0;
        foreach (var p in Process.GetProcessesByName("frame-tools"))
        {
            try
            {
                if (!p.HasExited)
                {
                    p.Kill(entireProcessTree: true);
                    if (!p.WaitForExit(3000)) p.WaitForExit(500);
                    killed++;
                }
            }
            catch
            {
                // 进程可能已自行退出
            }
            finally
            {
                p.Dispose();
            }
        }
        if (tracked is not null)
        {
            try
            {
                if (!tracked.HasExited)
                {
                    tracked.Kill(entireProcessTree: true);
                    tracked.WaitForExit(3000);
                }
            }
            catch
            {
                // 已退出
            }
            finally
            {
                tracked.Dispose();
            }
        }
        return killed;
    }
}
