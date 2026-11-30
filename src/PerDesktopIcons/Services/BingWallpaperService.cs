using System.Text.Json;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// Bing 每日壁纸：通过公开接口拉取最近若干天的壁纸，下载原图到本地缓存。
/// 无需 API key。接口不稳定或网络失败时静默返回空，不影响主程序。
/// </summary>
public static class BingWallpaperService
{
    private static readonly HttpClient Http = CreateClient();

    /// <summary>Bing 壁纸本地缓存目录（D 盘，避免占 C 盘）。</summary>
    public static string CacheDirectory
    {
        get
        {
            var dir = Path.Combine(Path.GetPathRoot(AppContext.BaseDirectory) ?? "D:\\", "PerDesktopIcons", "Wallpapers", "Bing");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.Add("User-Agent", "PerDesktopIcons-Wallpaper/1.0");
        return c;
    }

    private sealed class BingImage
    {
        public string? Url { get; set; }
        public string? Title { get; set; }
        public string? Startdate { get; set; }
        public string? Copyright { get; set; }
    }

    private sealed class BingResponse
    {
        public List<BingImage>? Images { get; set; }
    }

    /// <summary>
    /// 拉取壁纸并下载到缓存，返回可选择的壁纸项。
    /// Bing 单次最多 8 张，接口用 idx 翻页；实测 idx=0 与 idx=7 能拿到两批不同日期，
    /// 之后接口会重复，故默认拉两批（约 16 张）并按缓存文件名去重。
    /// </summary>
    public static async Task<IReadOnlyList<WallpaperItem>> FetchAsync(int batchSize = 8)
    {
        var result = new List<WallpaperItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var offsets = new[] { 0, 7 }; // 两批；实测 idx>=15 接口返回重复内容，不再往后翻
        try
        {
            var cacheDir = CacheDirectory;
            foreach (var offset in offsets)
            {
                var url = WallpaperSourceMath.BingArchiveUrl(batchSize, offset: offset);
                using var resp = await Http.GetAsync(url);
                if (!resp.IsSuccessStatusCode)
                {
                    AppLogger.Info($"Bing 壁纸接口失败：HTTP {(int)resp.StatusCode} idx={offset}");
                    continue;
                }
                var json = await resp.Content.ReadAsStringAsync();
                var data = JsonSerializer.Deserialize<BingResponse>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                });
                if (data?.Images is null) continue;

                foreach (var img in data.Images)
                {
                    var fullUrl = WallpaperSourceMath.BingFullUrl(img.Url ?? string.Empty);
                    if (string.IsNullOrEmpty(fullUrl)) continue;

                    var fileName = WallpaperSourceMath.BingCacheFileName(img.Startdate ?? string.Empty, img.Title ?? string.Empty);
                    if (!seen.Add(fileName)) continue; // 两批之间去重
                    var localPath = Path.Combine(cacheDir, fileName);

                    try
                    {
                        // 已缓存则跳过重复下载（用日期+标题命名，内容稳定）
                        if (!File.Exists(localPath))
                        {
                            var bytes = await Http.GetByteArrayAsync(fullUrl);
                            await File.WriteAllBytesAsync(localPath, bytes);
                        }
                        result.Add(new WallpaperItem
                        {
                            Path = localPath,
                            FileName = string.IsNullOrEmpty(img.Title) ? Path.GetFileName(localPath) : img.Title,
                            PreviewPath = localPath,
                        });
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Info($"Bing 壁纸下载失败：{ex.Message}");
                    }
                }
            }
            AppLogger.Info($"Bing 壁纸加载：{result.Count} 张");
        }
        catch (Exception ex)
        {
            AppLogger.Info($"Bing 壁纸获取失败：{ex.Message}");
        }
        return result;
    }
}
