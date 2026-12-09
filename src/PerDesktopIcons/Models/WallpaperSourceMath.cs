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

    /// <summary>为 Bing 壁纸生成安全的本地缓存文件名（日期 + 标题净化）。</summary>
    public static string BingCacheFileName(string date, string title)
    {
        var d = string.IsNullOrWhiteSpace(date) ? "unknown" : date;
        var safe = new string((title ?? string.Empty)
            .Where(c => !Path.GetInvalidFileNameChars().Contains(c))
            .Select(c => char.IsWhiteSpace(c) ? '_' : c)
            .Take(40).ToArray());
        if (string.IsNullOrWhiteSpace(safe)) safe = "wallpaper";
        return $"bing_{d}_{safe}.jpg";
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
                    protectedSet.Add(p.Trim());
                }
            }
        }

        var result = new List<string>();
        var kept = 0;
        foreach (var path in orderedNewestFirst)
        {
            if (protectedSet.Contains(path))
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

    /// <summary>切换桌面时对动态壁纸引擎（WE / Lively）的调度动作。</summary>
    public enum DynamicWallpaperAction
    {
        None,
        Open,
        Close,
    }

    /// <summary>切换桌面时的统一多源壁纸调度方案（WE ↔ Lively ↔ 系统/Bing 三源对称互斥）。</summary>
    public sealed record WallpaperSwitchPlan(
        DynamicWallpaperAction WeAction,
        string? WeWallpaperPath,
        DynamicWallpaperAction LivelyAction,
        string? LivelyWallpaperPath,
        string? StaticWallpaperPath,
        bool IsRestoringOriginalWe = false,
        bool IsRestoringOriginalLively = false);

    /// <summary>
    /// 裁决切换到目标桌面时的多源壁纸协同动作：
    /// 1. 优先应用当前桌面显式配置的壁纸源（WE > Lively > 静态/Bing）；
    /// 2. 切到 WE 时若 Lively 正在运行，先让 Lively 退让（closewp）；
    /// 3. 切到 Lively 时若 WE 正在运行，先让 WE 退让（closeWallpaper）；
    /// 4. 切到静态/Bing 壁纸时，让正在运行的 WE 与 Lively 同时退让，彻底露出原生静态壁纸；
    /// 5. 切回未配置独立壁纸的默认桌面（或清除当前桌面动态壁纸）时：
    ///    - 恢复原静态壁纸；
    ///    - 若此前由本程序退让或切换过 WE/Lively，则优先恢复原动态壁纸（只恢复一个防互抢）；
    ///    - 若此前切换过 WE/Lively 但启动前本来没有原动态壁纸，则 Close 撤下，真正回到系统默认。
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
        bool forceCloseDynamic = false)
    {
        if (enableWe && !string.IsNullOrWhiteSpace(wePath))
        {
            var needCloseLively = isLivelyRunning && (!livelySuppressedByUs || forceCloseDynamic);
            return new WallpaperSwitchPlan(
                WeAction: DynamicWallpaperAction.Open,
                WeWallpaperPath: wePath.Trim(),
                LivelyAction: needCloseLively ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
                LivelyWallpaperPath: null,
                StaticWallpaperPath: null);
        }

        if (enableLively && !string.IsNullOrWhiteSpace(livelyPath))
        {
            var needCloseWe = isWeRunning && (!weSuppressedByUs || forceCloseDynamic);
            return new WallpaperSwitchPlan(
                WeAction: needCloseWe ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
                WeWallpaperPath: null,
                LivelyAction: DynamicWallpaperAction.Open,
                LivelyWallpaperPath: livelyPath.Trim(),
                StaticWallpaperPath: null);
        }

        if (enableStatic && !string.IsNullOrWhiteSpace(staticPath))
        {
            var needCloseWe = isWeRunning && (!weSuppressedByUs || forceCloseDynamic);
            var needCloseLively = isLivelyRunning && (!livelySuppressedByUs || forceCloseDynamic);
            return new WallpaperSwitchPlan(
                WeAction: needCloseWe ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
                WeWallpaperPath: null,
                LivelyAction: needCloseLively ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
                LivelyWallpaperPath: null,
                StaticWallpaperPath: staticPath.Trim());
        }

        // 未配置任何独立壁纸：恢复默认静态壁纸，并按需恢复/撤下被本程序改动过的动态壁纸引擎
        var fallbackStatic = enableStatic && !string.IsNullOrWhiteSpace(originalStaticWallpaper)
            ? originalStaticWallpaper.Trim()
            : null;

        var weTouched = weSuppressedByUs || weControlledByUs;
        var livelyTouched = livelySuppressedByUs || livelyControlledByUs;

        if (weTouched && isWeRunning && !string.IsNullOrWhiteSpace(originalWeWallpaper))
        {
            var closeLively = livelyControlledByUs && isLivelyRunning && !livelySuppressedByUs;
            return new WallpaperSwitchPlan(
                WeAction: DynamicWallpaperAction.Open,
                WeWallpaperPath: originalWeWallpaper.Trim(),
                LivelyAction: closeLively ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
                LivelyWallpaperPath: null,
                StaticWallpaperPath: fallbackStatic,
                IsRestoringOriginalWe: true);
        }

        if (livelyTouched && isLivelyRunning && !string.IsNullOrWhiteSpace(originalLivelyWallpaper))
        {
            var closeWe = weControlledByUs && isWeRunning && !weSuppressedByUs;
            return new WallpaperSwitchPlan(
                WeAction: closeWe ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
                WeWallpaperPath: null,
                LivelyAction: DynamicWallpaperAction.Open,
                LivelyWallpaperPath: originalLivelyWallpaper.Trim(),
                StaticWallpaperPath: fallbackStatic,
                IsRestoringOriginalLively: true);
        }

        // 启动前没有记录到原动态壁纸，但本程序曾经打开过某动态引擎 -> 撤下以真正回到系统默认
        var closeOrphanWe = weControlledByUs && isWeRunning && !weSuppressedByUs;
        var closeOrphanLively = livelyControlledByUs && isLivelyRunning && !livelySuppressedByUs;
        return new WallpaperSwitchPlan(
            WeAction: closeOrphanWe ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
            WeWallpaperPath: null,
            LivelyAction: closeOrphanLively ? DynamicWallpaperAction.Close : DynamicWallpaperAction.None,
            LivelyWallpaperPath: null,
            StaticWallpaperPath: fallbackStatic);
    }
}
