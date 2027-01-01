using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media.Imaging;
using PerDesktopIcons.Models;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PerDesktopIcons.Services;

/// <summary>
/// 壁纸切换：用 Windows 官方 API SystemParametersInfo(SPI_SETDESKWALLPAPER)。
/// 程序启动时记录原壁纸，切换虚拟桌面时按配置换壁纸，退出时恢复原壁纸。
/// 不碰未公开接口、不改注册表，随时可回滚。
/// </summary>
public static class WallpaperService
{
    private const uint SPI_SETDESKWALLPAPER = 0x0014;
    private const uint SPI_GETDESKWALLPAPER = 0x0073;
    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDCHANGE = 0x02;
    private const int MaxThumbCacheEntries = 200;
    private static readonly object ThumbCacheLock = new();
    private static readonly Dictionary<string, SoftwareBitmapSource> ThumbCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> ThumbCacheOrder = new();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(
        uint uiAction, uint uiParam, string? pvParam, uint fWinIni);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(
        uint uiAction, uint uiParam, System.Text.StringBuilder pvParam, uint fWinIni);

    /// <summary>设置窗口关闭后释放静态缩略图缓存，托盘常驻期间不再占用数十 MB 位图内存。</summary>
    public static void ClearThumbnailCache()
    {
        lock (ThumbCacheLock)
        {
            ThumbCache.Clear();
            ThumbCacheOrder.Clear();
        }
    }

    /// <summary>移除指定图片路径对应的全部缩略图缓存（删除自定义壁纸后调用，避免已删图片的位图继续占用内存）。</summary>
    public static void EvictThumbnailCache(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var prefix = path + "|";
        lock (ThumbCacheLock)
        {
            var keys = ThumbCache.Keys
                .Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (keys.Count == 0) return;
            foreach (var key in keys)
            {
                ThumbCache.Remove(key);
            }
            var remaining = ThumbCacheOrder.Where(ThumbCache.ContainsKey).ToList();
            ThumbCacheOrder.Clear();
            foreach (var key in remaining)
            {
                ThumbCacheOrder.Enqueue(key);
            }
        }
    }

    /// <summary>读取当前壁纸路径。</summary>
    public static string GetCurrent()
    {
        try
        {
            // 最大路径可达 260+，OneDrive 重定向后更长：给足缓冲区避免读取失败被当成空壁纸。
            var sb = new System.Text.StringBuilder(4096);
            return SystemParametersInfoW(SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0)
                ? sb.ToString()
                : string.Empty;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"读取壁纸失败：{ex.Message}");
            return string.Empty;
        }
    }

    /// <summary>
    /// 设置壁纸。fWinIni=0 表示只改当前会话、不写注册表（配合"退出恢复"策略）。
    /// </summary>
    public static bool Set(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }
        try
        {
            // 只改会话，不写用户配置；程序退出时恢复原壁纸
            var ok = SystemParametersInfoW(SPI_SETDESKWALLPAPER, 0, path, 0);
            if (!ok)
            {
                AppLogger.Info($"设置壁纸失败：{path}");
            }
            return ok;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"设置壁纸异常：{ex.Message}");
            return false;
        }
    }

    /// <summary>是否是可用的图片文件。</summary>
    public static bool IsValidImage(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }
        var ext = Path.GetExtension(path);
        return ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".webp", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>系统自带壁纸目录（供设置窗口列出）。</summary>
    public static IReadOnlyList<string> GetSystemWallpapers()
    {
        var result = new List<string>();
        var roots = new[] { @"C:\Windows\Web\Wallpaper" };
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var file in Directory.GetFiles(root, "*.*", SearchOption.AllDirectories)
                             .Where(f => IsValidImage(f))
                             .Take(40))
                {
                    result.Add(file);
                }
            }
            catch { /* 权限不足跳过 */ }
        }
        return result;
    }

    /// <summary>
    /// 生成壁纸缩略图：用 WinRT BitmapDecoder 解码并缩放到 160×90，转 SoftwareBitmapSource。
    /// 不用 StorageFile.GetFileFromPathAsync（管理员进程里对某些文件会挂起），
    /// 直接用 System.IO.FileStream + AsRandomAccessStream。
    /// </summary>
    public static async Task<SoftwareBitmapSource?> GetThumbnailAsync(string path, int width = 160, int height = 90)
    {
        // 缩略图支持 gif（WE 的 preview.gif），比壁纸文件本身的范围更宽
        var ext = Path.GetExtension(path);
        var isGif = ext.Equals(".gif", StringComparison.OrdinalIgnoreCase);
        if (!IsValidImage(path) && !isGif)
        {
            return null;
        }
        if (!File.Exists(path))
        {
            return null;
        }

        string? cacheKey = null;
        try
        {
            var ticks = File.GetLastWriteTimeUtc(path).Ticks;
            cacheKey = $"{path}|{width}x{height}|{ticks}";
            lock (ThumbCacheLock)
            {
                if (ThumbCache.TryGetValue(cacheKey, out var cached))
                {
                    return cached;
                }
            }
        }
        catch
        {
            // 忽略缓存键异常
        }
        try
        {
            using var fileStream = File.OpenRead(path);
            using var raStream = fileStream.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(raStream);
            // 保持原图宽高比等比缩放，避免竖图/4:3 图片被强行拉扁
            var (scaledW, scaledH) = UiStateMath.ComputeProportionalThumbnailSize(
                decoder.PixelWidth, decoder.PixelHeight, width, height);
            var transform = new BitmapTransform
            {
                ScaledWidth = scaledW,
                ScaledHeight = scaledH,
                InterpolationMode = BitmapInterpolationMode.Linear,
            };
            // 不能 using/Dispose：SoftwareBitmapSource 仅引用该位图，XAML 渲染时还会读取，
            // 提前 Close 会导致 RO_E_CLOSED 原生崩溃（0xc000027b）。生命周期交给 GC。
            var bitmap = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                transform, ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage);
            if (bitmap is null)
            {
                return null;
            }
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap);
            if (cacheKey is not null)
            {
                lock (ThumbCacheLock)
                {
                    if (!ThumbCache.ContainsKey(cacheKey))
                    {
                        // 达到上限时按插入顺序淘汰最旧条目（而不是整表清空）：
                        // 整表清空会让紧接着的列表刷新把全部缩略图重新解码，造成明显卡顿与内存尖峰。
                        while (ThumbCache.Count >= MaxThumbCacheEntries && ThumbCacheOrder.Count > 0)
                        {
                            var oldest = ThumbCacheOrder.Dequeue();
                            ThumbCache.Remove(oldest);
                        }
                        ThumbCacheOrder.Enqueue(cacheKey);
                    }
                    ThumbCache[cacheKey] = source;
                }
            }
            return source;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"生成壁纸缩略图失败 {Path.GetFileName(path)}：{ex.Message}");
            return null;
        }
    }
}
