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
}
