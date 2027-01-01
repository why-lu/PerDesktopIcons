namespace PerDesktopIcons.Models;

/// <summary>壁纸来源相关的纯逻辑（无 IO、无 UI，便于单测）。</summary>
public static class WallpaperSourceMath
{
    /// <summary>拼接 Bing 每日壁纸接口 URL。count 限制在 1..8，idx 为起始偏移（翻页）。</summary>
    public static string BingArchiveUrl(int count, string market = "zh-CN", int offset = 0)
    {
        var n = Math.Clamp(count, 1, 8);
        var start = Math.Max(0, offset);
        var m = string.IsNullOrWhiteSpace(market) ? "zh-CN" : market;
        return $"https://www.bing.com/HPImageArchive.aspx?format=js&idx={start}&n={n}&mkt={m}";
    }

    /// <summary>把接口返回的相对 url（/th?id=...）拼成完整地址。</summary>
    public static string BingFullUrl(string relativeUrl)
    {
        if (string.IsNullOrWhiteSpace(relativeUrl)) return string.Empty;
        if (relativeUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            relativeUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return relativeUrl;
        }
        return "https://www.bing.com" + (relativeUrl.StartsWith('/') ? relativeUrl : "/" + relativeUrl);
    }

    /// <summary>为 Bing 壁纸生成安全的本地缓存文件名（日期 + 标题净化，避免接口字段夹带路径分隔符）。</summary>
    public static string BingCacheFileName(string date, string title)
    {
        var d = SanitizeFileNamePart(date, 16);
        if (string.IsNullOrEmpty(d)) d = "unknown";
        var safe = SanitizeFileNamePart(title, 40);
        if (string.IsNullOrWhiteSpace(safe)) safe = "wallpaper";
        return $"bing_{d}_{safe}.jpg";
    }

    private static string SanitizeFileNamePart(string? raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var invalid = Path.GetInvalidFileNameChars();
        var chars = raw.Trim()
            .Where(c => !invalid.Contains(c))
            .Select(c => char.IsWhiteSpace(c) ? '_' : c)
            .Take(maxLength)
            .ToArray();
        return new string(chars).Trim('.');
    }

    /// <summary>
    /// 从按新到旧排序的缓存文件列表中选出超出上限且未被桌面引用的旧文件，
    /// 避免清理缓存时误删某个虚拟桌面正在使用的 Bing 壁纸。
    /// </summary>
    public static IReadOnlyList<string> SelectCacheFilesToPrune(
        IReadOnlyList<string> orderedNewestFirst,
        int maxCount,
        IEnumerable<string>? protectedPaths = null)
    {
        if (orderedNewestFirst is null || orderedNewestFirst.Count <= Math.Max(0, maxCount))
        {
            return Array.Empty<string>();
        }
        var protectedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (protectedPaths is not null)
        {
            foreach (var p in protectedPaths)
            {
                if (!string.IsNullOrWhiteSpace(p))
                {
                    protectedSet.Add(NormalizeCachePath(p));
                }
            }
        }

        var result = new List<string>();
        var kept = 0;
        foreach (var path in orderedNewestFirst)
        {
            // 配置里的壁纸路径可能带正斜杠、相对段或不同大小写，比较前统一规范化为完整路径，
            // 否则受保护的桌面壁纸会被误判为未受保护而删除。
            if (protectedSet.Contains(NormalizeCachePath(path)))
            {
                kept++;
                continue;
            }
            if (kept < maxCount)
            {
                kept++;
                continue;
            }
            result.Add(path);
        }
        return result;
    }

    private static string NormalizeCachePath(string path)
    {
        var trimmed = path.Trim();
        try
        {
            return Path.GetFullPath(trimmed);
        }
        catch
        {
            return trimmed;
        }
    }

    /// <summary>
    /// 判断启动时是否应把当前系统壁纸重新记录为“原壁纸”：
    /// 首次运行、原壁纸文件已失效、静态壁纸同步未开启，或上次为正常退出（无遗留会话日志）时刷新；
    /// 上次异常退出时保留配置中的原壁纸，避免把程序自己设置的桌面壁纸误认为用户原壁纸。
    /// </summary>
    public static bool ShouldRefreshOriginalWallpaper(
        bool hasStoredOriginal,
        bool storedOriginalExists,
        bool enableDesktopWallpaper,
        bool previousSessionClean)
    {
        if (!hasStoredOriginal || !storedOriginalExists || !enableDesktopWallpaper)
        {
            return true;
        }
        return previousSessionClean;
    }

    /// <summary>切换桌面时对动态壁纸引擎（WE / Lively / frame-rust）的调度动作。</summary>
    public enum DynamicWallpaperAction
    {
        None,
        Open,
        Close,
    }

    /// <summary>切换桌面时的统一多源壁纸调度方案（WE / Lively / frame-rust / 系统与 Bing 四源对称互斥）。</summary>
    public sealed record WallpaperSwitchPlan(
        DynamicWallpaperAction WeAction,
        string? WeWallpaperPath,
        DynamicWallpaperAction LivelyAction,
        string? LivelyWallpaperPath,
        string? StaticWallpaperPath,
        bool IsRestoringOriginalWe = false,
        bool IsRestoringOriginalLively = false,
        DynamicWallpaperAction FrameRustAction = DynamicWallpaperAction.None,
        string? FrameRustWallpaperPath = null,
        bool IsRestoringOriginalFrameRust = false);

    /// <summary>
    /// 从 frame-rust 的 settings.json 文本中解析当前保存的壁纸路径：
    /// 优先 settings.default_monitor 对应的显示器条目，其次 monitors.default，
    /// 缺失时取 monitors 中第一个可用条目。解析失败或不存在时返回 null。
    /// </summary>
    public static string? ParseFrameRustCurrentWallpaper(string? json, string? preferredMonitor = null)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json, new System.Text.Json.JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = System.Text.Json.JsonCommentHandling.Skip,
            });
            if (!doc.RootElement.TryGetProperty("monitors", out var monitors) ||
                monitors.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                return null;
            }
            var preferred = preferredMonitor?.Trim();
            if (!string.IsNullOrEmpty(preferred) &&
                !preferred.Equals("default", StringComparison.OrdinalIgnoreCase) &&
                TryGetMonitor(monitors, preferred, out var preferredElement) &&
                TryReadWallpaperPath(preferredElement, out var preferredPath))
            {
                return preferredPath;
            }
            if (TryGetMonitor(monitors, "default", out var def) && TryReadWallpaperPath(def, out var defaultPath))
            {
                return defaultPath;
            }
            foreach (var monitor in monitors.EnumerateObject())
            {
                if (TryReadWallpaperPath(monitor.Value, out var path))
                {
                    return path;
                }
            }
        }
        catch
        {
            // 非法 JSON 或非常规编码时视为无记录
        }
        return null;

        static bool TryGetMonitor(System.Text.Json.JsonElement monitors, string name, out System.Text.Json.JsonElement element)
        {
            foreach (var monitor in monitors.EnumerateObject())
            {
                if (string.Equals(monitor.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    element = monitor.Value;
                    return true;
                }
            }
            element = default;
            return false;
        }

        static bool TryReadWallpaperPath(System.Text.Json.JsonElement element, out string path)
        {
            path = string.Empty;
            if (element.ValueKind == System.Text.Json.JsonValueKind.Object &&
                element.TryGetProperty("wallpaper_path", out var value) &&
                value.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                var raw = value.GetString();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    path = raw.Trim();
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// 构造 frame-rust 的 CLI 参数：frame-tools run-wallpaper &lt;path&gt; --no-tray
    /// 并按 settings 的默认显示器配置追加 --all-displays（可叠加 --span）或 --monitor &lt;name&gt;。
    /// 传入 readyEventName 时追加 --ready-event：worker 会以隐藏窗口启动，等首帧真正渲染完成后再显示窗口。
    /// 这很关键——桌面上存在最大化/全屏窗口时 frame-rust 会暂停渲染（pause_on_maximized / pause_on_fullscreen），
    /// 不带 --ready-event 启动的 worker 在暂停态下永远不会绘制首帧，桌面会一直停在上一个壁纸上（表现为“点了壁纸不切换”）。
    /// </summary>
    public static IReadOnlyList<string> BuildFrameRustWorkerArguments(
        string wallpaperPath,
        string? defaultMonitor,
        string? displayMode,
        string? readyEventName = null)
    {
        var args = new List<string>
        {
            "run-wallpaper",
            wallpaperPath ?? string.Empty,
            "--no-tray",
        };
        var monitor = string.IsNullOrWhiteSpace(defaultMonitor) ? "default" : defaultMonitor.Trim();
        if (monitor.Equals("default", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("--all-displays");
            if (string.Equals(displayMode?.Trim(), "span", StringComparison.OrdinalIgnoreCase))
            {
                args.Add("--span");
            }
        }
        else
        {
            args.Add("--monitor");
            args.Add(monitor);
        }
        if (!string.IsNullOrWhiteSpace(readyEventName))
        {
            args.Add("--ready-event");
            args.Add(readyEventName.Trim());
        }
        return args;
    }

    /// <summary>
    /// 裁决切换到目标桌面时的多源壁纸协同动作：
    /// 1. 优先应用当前桌面显式配置的壁纸源（WE > Lively > frame-rust > 静态/Bing）；
    /// 2. 切到某个动态引擎时让另外两个正在运行的动态引擎退让；
    /// 3. 切到静态/Bing 壁纸时，让所有正在运行的动态引擎退让，彻底露出原生静态壁纸；
    /// 4. 切回未配置独立壁纸的默认桌面（或清除当前桌面动态壁纸）时：
    ///    - 恢复原静态壁纸；
    ///    - 若此前由本程序退让或切换过动态引擎，则按 WE > Lively > frame-rust 优先恢复一个；
    ///    - 若此前切换过动态引擎但启动前本来没有原动态壁纸，则 Close 撤下，真正回到系统默认。
    /// </summary>
    public static WallpaperSwitchPlan ResolveSwitchPlan(
        bool enableWe,
        string? wePath,
        bool enableLively,
        string? livelyPath,
        bool enableStatic,
        string? staticPath,
        string? originalStaticWallpaper,
        string? originalWeWallpaper,
        string? originalLivelyWallpaper,
        bool isWeRunning,
        bool weSuppressedByUs,
        bool weControlledByUs,
        bool isLivelyRunning,
        bool livelySuppressedByUs,
        bool livelyControlledByUs,
        bool forceCloseDynamic = false,
        bool enableFrameRust = false,
        string? frameRustPath = null,
        string? originalFrameRustWallpaper = null,
        bool isFrameRustRunning = false,
        bool frameRustSuppressedByUs = false,
        bool frameRustControlledByUs = false)
    {
        var closeWe = isWeRunning && (!weSuppressedByUs || forceCloseDynamic);
        var closeLively = isLivelyRunning && (!livelySuppressedByUs || forceCloseDynamic);
        var closeFrameRust = isFrameRustRunning && (!frameRustSuppressedByUs || forceCloseDynamic);

        if (enableWe && !string.IsNullOrWhiteSpace(wePath))
        {
            return new WallpaperSwitchPlan(
                WeAction: DynamicWallpaperAction.Open,
                WeWallpaperPath: wePath.Trim(),
                LivelyAction: closeLively ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
                LivelyWallpaperPath: null,
                StaticWallpaperPath: null,
                FrameRustAction: closeFrameRust ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None);
        }

        if (enableLively && !string.IsNullOrWhiteSpace(livelyPath))
        {
            return new WallpaperSwitchPlan(
                WeAction: closeWe ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
                WeWallpaperPath: null,
                LivelyAction: DynamicWallpaperAction.Open,
                LivelyWallpaperPath: livelyPath.Trim(),
                StaticWallpaperPath: null,
                FrameRustAction: closeFrameRust ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None);
        }

        if (enableFrameRust && !string.IsNullOrWhiteSpace(frameRustPath))
        {
            return new WallpaperSwitchPlan(
                WeAction: closeWe ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
                WeWallpaperPath: null,
                LivelyAction: closeLively ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
                LivelyWallpaperPath: null,
                StaticWallpaperPath: null,
                FrameRustAction: DynamicWallpaperAction.Open,
                FrameRustWallpaperPath: frameRustPath.Trim());
        }

        if (enableStatic && !string.IsNullOrWhiteSpace(staticPath))
        {
            return new WallpaperSwitchPlan(
                WeAction: closeWe ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
                WeWallpaperPath: null,
                LivelyAction: closeLively ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
                LivelyWallpaperPath: null,
                StaticWallpaperPath: staticPath.Trim(),
                FrameRustAction: closeFrameRust ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None);
        }

        // 未配置任何独立壁纸：恢复默认静态壁纸，并按需恢复/撤下被本程序改动过的动态壁纸引擎
        var fallbackStatic = enableStatic && !string.IsNullOrWhiteSpace(originalStaticWallpaper)
            ? originalStaticWallpaper.Trim()
            : null;

        var weTouched = weSuppressedByUs || weControlledByUs;
        var livelyTouched = livelySuppressedByUs || livelyControlledByUs;
        var frameRustTouched = frameRustSuppressedByUs || frameRustControlledByUs;

        if (weTouched && isWeRunning && !string.IsNullOrWhiteSpace(originalWeWallpaper))
        {
            var alsoCloseLively = livelyControlledByUs && isLivelyRunning && !livelySuppressedByUs;
            var alsoCloseFrameRust = frameRustControlledByUs && isFrameRustRunning && !frameRustSuppressedByUs;
            return new WallpaperSwitchPlan(
                WeAction: DynamicWallpaperAction.Open,
                WeWallpaperPath: originalWeWallpaper.Trim(),
                LivelyAction: alsoCloseLively ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
                LivelyWallpaperPath: null,
                StaticWallpaperPath: fallbackStatic,
                IsRestoringOriginalWe: true,
                FrameRustAction: alsoCloseFrameRust ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None);
        }

        if (livelyTouched && isLivelyRunning && !string.IsNullOrWhiteSpace(originalLivelyWallpaper))
        {
            var alsoCloseWe = weControlledByUs && isWeRunning && !weSuppressedByUs;
            var alsoCloseFrameRust = frameRustControlledByUs && isFrameRustRunning && !frameRustSuppressedByUs;
            return new WallpaperSwitchPlan(
                WeAction: alsoCloseWe ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
                WeWallpaperPath: null,
                LivelyAction: DynamicWallpaperAction.Open,
                LivelyWallpaperPath: originalLivelyWallpaper.Trim(),
                StaticWallpaperPath: fallbackStatic,
                IsRestoringOriginalLively: true,
                FrameRustAction: alsoCloseFrameRust ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None);
        }

        // frame-rust 的 worker 由本程序按需拉起/终止，关闭后退让时进程可能已不存在，
        // 因此只要曾被本程序改动过且记录了原壁纸，就恢复原壁纸（无需 isFrameRustRunning）。
        if (frameRustTouched && !string.IsNullOrWhiteSpace(originalFrameRustWallpaper))
        {
            var alsoCloseWe = weControlledByUs && isWeRunning && !weSuppressedByUs;
            var alsoCloseLively = livelyControlledByUs && isLivelyRunning && !livelySuppressedByUs;
            return new WallpaperSwitchPlan(
                WeAction: alsoCloseWe ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
                WeWallpaperPath: null,
                LivelyAction: alsoCloseLively ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
                LivelyWallpaperPath: null,
                StaticWallpaperPath: fallbackStatic,
                FrameRustAction: DynamicWallpaperAction.Open,
                FrameRustWallpaperPath: originalFrameRustWallpaper.Trim(),
                IsRestoringOriginalFrameRust: true);
        }

        // 启动前没有记录到原动态壁纸，但本程序曾经打开过某动态引擎 -> 撤下以真正回到系统默认
        var closeOrphanWe = weControlledByUs && isWeRunning && !weSuppressedByUs;
        var closeOrphanLively = livelyControlledByUs && isLivelyRunning && !livelySuppressedByUs;
        var closeOrphanFrameRust = frameRustControlledByUs && isFrameRustRunning && !frameRustSuppressedByUs;
        return new WallpaperSwitchPlan(
            WeAction: closeOrphanWe ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
            WeWallpaperPath: null,
            LivelyAction: closeOrphanLively ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
            LivelyWallpaperPath: null,
            StaticWallpaperPath: fallbackStatic,
            FrameRustAction: closeOrphanFrameRust ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None);
    }
}
