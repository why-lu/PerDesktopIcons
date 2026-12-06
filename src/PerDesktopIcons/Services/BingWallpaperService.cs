using System.Text.Json;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// Bing 每日壁纸：通过公开接口拉取最近若干天的壁纸，并发原子下载到本地缓存，并限制缓存上限。
/// 无需 API key。接口不稳定或网络失败时静默返回空，不影响主程序。
/// </summary>
public static class BingWallpaperService
{
    private const int MaxCachedWallpapers = 40;
    private const int MaxConcurrentDownloads = 4;
    private static readonly HttpClient Http = CreateClient();
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Bing 壁纸本地缓存目录（跟随 exe 所在盘，装到哪盘都能用）。</summary>
    public static string CacheDirectory
    {
        get
        {
            var dir = AppPaths.BingWallpapers;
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

    /// <summary>拉取壁纸并有界并发原子下载到缓存，自动清理超额旧图。</summary>
    public static async Task<IReadOnlyList<WallpaperItem>> FetchAsync(int batchSize = 8)
    {
        var (items, _) = await FetchResultAsync(batchSize);
        return items;
    }

    /// <summary>拉取壁纸并显式返回接口或网络错误原因，供 UI 准确提示失败而非误报 0 张。</summary>
    public static async Task<(IReadOnlyList<WallpaperItem> Items, string? Error)> FetchResultAsync(
        int batchSize = 8,
        IEnumerable<string>? protectedPaths = null)
    {
        var jobs = new List<(string FullUrl, string LocalPath, string Title)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var offsets = new[] { 0, 7 };
        string? lastHttpError = null;
        try
        {
            var cacheDir = CacheDirectory;
            foreach (var offset in offsets)
            {
                var url = WallpaperSourceMath.BingArchiveUrl(batchSize, offset: offset);
                using var resp = await Http.GetAsync(url);
                if (!resp.IsSuccessStatusCode)
                {
                    lastHttpError = $"HTTP {(int)resp.StatusCode}";
                    AppLogger.Info($"Bing 壁纸接口失败：{lastHttpError} idx={offset}");
                    continue;
                }
                var json = await resp.Content.ReadAsStringAsync();
                var data = JsonSerializer.Deserialize<BingResponse>(json, JsonOptions);
                if (data?.Images is null) continue;

                foreach (var img in data.Images)
                {
                    var fullUrl = WallpaperSourceMath.BingFullUrl(img.Url ?? string.Empty);
                    if (string.IsNullOrEmpty(fullUrl)) continue;

                    var fileName = WallpaperSourceMath.BingCacheFileName(img.Startdate ?? string.Empty, img.Title ?? string.Empty);
                    if (!seen.Add(fileName)) continue;

                    var localPath = Path.Combine(cacheDir, fileName);
                    var title = string.IsNullOrEmpty(img.Title) ? Path.GetFileName(localPath) : img.Title;
                    jobs.Add((fullUrl, localPath, title));
                }
            }

            using var gate = new SemaphoreSlim(MaxConcurrentDownloads);
            var tasks = jobs.Select(async job =>
            {
                await gate.WaitAsync();
                try
                {
                    if (!File.Exists(job.LocalPath))
                    {
                        var bytes = await Http.GetByteArrayAsync(job.FullUrl);
                        var tmp = $"{job.LocalPath}.{Guid.NewGuid():N}.tmp";
                        try
                        {
                            await File.WriteAllBytesAsync(tmp, bytes);
                            File.Move(tmp, job.LocalPath, overwrite: true);
                        }
                        catch
                        {
                            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                            throw;
                        }
                    }
                    return new WallpaperItem
                    {
                        Path = job.LocalPath,
                        FileName = job.Title,
                        PreviewPath = job.LocalPath,
                    };
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"Bing 壁纸下载失败：{ex.Message}");
                    return null;
                }
                finally
                {
                    gate.Release();
                }
            });

            var downloaded = (await Task.WhenAll(tasks)).OfType<WallpaperItem>().ToList();
            PruneOldCache(cacheDir, protectedPaths);
            AppLogger.Info($"Bing 壁纸加载：{downloaded.Count} 张");
            var err = downloaded.Count == 0 && !string.IsNullOrEmpty(lastHttpError) ? lastHttpError : null;
            return (downloaded, err);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"Bing 壁纸获取失败：{ex.Message}");
            return (Array.Empty<WallpaperItem>(), ex.Message);
        }
    }

    private static void PruneOldCache(string cacheDir, IEnumerable<string>? protectedPaths = null)
    {
        try
        {
            var files = Directory.GetFiles(cacheDir, "bing_*.jpg")
                .Select(p => new FileInfo(p))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Select(f => f.FullName)
                .ToList();
            foreach (var oldPath in WallpaperSourceMath.SelectCacheFilesToPrune(files, MaxCachedWallpapers, protectedPaths))
            {
                try { File.Delete(oldPath); } catch { }
            }
        }
        catch { /* 清理失败不影响主流程 */ }
    }
}
