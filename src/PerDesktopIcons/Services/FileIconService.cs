using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media.Imaging;
using PerDesktopIcons.Native;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PerDesktopIcons.Services;

/// <summary>
/// 提取文件在资源管理器/桌面上真实显示的图标：
/// - 首选 IShellItemImageFactory（与桌面一致：快捷方式自定义图标、UWP 快捷方式、.url 网站图标、文件关联图标）；
/// - 失败时回退 SHGetFileInfoW（真实文件路径，仅当失败才按扩展名兜底）；
/// - HBITMAP 转字节后按需把直通 alpha 转预乘，再转为 SoftwareBitmapSource。
/// </summary>
public static class FileIconService
{
    private const uint DI_NORMAL = 0x0003;
    private const uint SHGFI_USEFILEATTRIBUTES = 0x00000010;
    private const int SIIGBF_ICONONLY = 0x00000004;
    private const int MaxCacheEntries = 256;
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, SoftwareBitmapSource> IconCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> IconCacheOrder = new();

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeMethods.SIZE size, int flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? ppv);

    /// <summary>源文件修改时间戳（文件不存在或读取失败返回空串），供界面判断是否需要重新提取图标。</summary>
    public static string GetFileStamp(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }
        try
        {
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks.ToString() : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>设置窗口关闭后释放静态图标缓存，避免托盘常驻期间长期保留已不再使用的位图。</summary>
    public static void ClearIconCache()
    {
        lock (CacheLock)
        {
            IconCache.Clear();
            IconCacheOrder.Clear();
        }
    }

    /// <summary>取文件在桌面上真实显示的图标（带基于修改时间的内存缓存），失败返回 null。</summary>
    public static async Task<SoftwareBitmapSource?> GetIconAsync(string path, int size = 64)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch
        {
            return null;
        }
        if (!File.Exists(fullPath))
        {
            return null;
        }

        string? cacheKey = null;
        try
        {
            var ticks = File.GetLastWriteTimeUtc(fullPath).Ticks;
            cacheKey = $"shell|{fullPath}|{size}|{ticks}";
            lock (CacheLock)
            {
                if (IconCache.TryGetValue(cacheKey, out var cached))
                {
                    return cached;
                }
            }
        }
        catch
        {
            // 取时间戳失败时跳过缓存直接读取
        }

        SoftwareBitmap? bitmap;
        try
        {
            bitmap = TryGetShellItemBitmap(fullPath, size) ?? TryGetShellFileInfoBitmap(fullPath, size);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"提取文件图标失败 {path}：{ex.Message}");
            return null;
        }
        if (bitmap is null)
        {
            return null;
        }

        try
        {
            // 注意：不能 using/Dispose 这个 SoftwareBitmap。SoftwareBitmapSource 只持有引用不复制像素，
            // XAML 在 Image 首次可见/虚拟化回收/设备重建时会再次读取；若已 Close 会抛 RO_E_CLOSED(0x80000013)
            // 并在 Microsoft.UI.Xaml 原生层 fail-fast（0xc000027b），托管异常处理器无法捕获。生命周期交给 GC。
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap);
            if (cacheKey is not null)
            {
                lock (CacheLock)
                {
                    if (!IconCache.ContainsKey(cacheKey))
                    {
                        // 达到上限时按插入顺序淘汰最旧条目，避免整表清空后整页图标同时重新解码闪烁。
                        while (IconCache.Count >= MaxCacheEntries && IconCacheOrder.Count > 0)
                        {
                            var oldest = IconCacheOrder.Dequeue();
                            IconCache.Remove(oldest);
                        }
                        IconCacheOrder.Enqueue(cacheKey);
                    }
                    IconCache[cacheKey] = source;
                }
            }
            return source;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"提取文件图标失败 {path}：{ex.Message}");
            return null;
        }
    }

    /// <summary>通过 shell 图像工厂获取资源管理器实际显示的图标位图（不含快捷方式小箭头叠标）。</summary>
    private static SoftwareBitmap? TryGetShellItemBitmap(string fullPath, int size)
    {
        IShellItemImageFactory? factory = null;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            var hr = SHCreateItemFromParsingName(fullPath, IntPtr.Zero, ref iid, out factory);
            if (hr != 0 || factory is null)
            {
                return null;
            }

            var hrImage = factory.GetImage(new NativeMethods.SIZE(size, size), SIIGBF_ICONONLY, out var hBitmap);
            if (hrImage != 0 || hBitmap == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                return HBITMAPToSoftwareBitmap(hBitmap, size);
            }
            finally
            {
                NativeMethods.DeleteObject(hBitmap);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"Shell 图标提取失败 {fullPath}：{ex.Message}");
            return null;
        }
        finally
        {
            if (factory is not null && Marshal.IsComObject(factory))
            {
                Marshal.FinalReleaseComObject(factory);
            }
        }
    }

    /// <summary>回退方案：SHGetFileInfoW 按真实路径取图标，仍失败才按扩展名取系统默认关联图标。</summary>
    private static SoftwareBitmap? TryGetShellFileInfoBitmap(string fullPath, int size)
    {
        var info = new NativeMethods.SHFILEINFOW();
        var flags = NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON;
        var result = NativeMethods.SHGetFileInfoW(
            fullPath, 0, ref info,
            (uint)Marshal.SizeOf(typeof(NativeMethods.SHFILEINFOW)), flags);
        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
        {
            info = new NativeMethods.SHFILEINFOW();
            result = NativeMethods.SHGetFileInfoW(
                fullPath, 0, ref info,
                (uint)Marshal.SizeOf(typeof(NativeMethods.SHFILEINFOW)),
                flags | SHGFI_USEFILEATTRIBUTES);
        }
        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            return HIconToSoftwareBitmap(info.hIcon, size);
        }
        finally
        {
            NativeMethods.DestroyIcon(info.hIcon);
        }
    }

    /// <summary>
    /// 把 IShellItemImageFactory 返回的 32 位 BGRA DIB 转成 SoftwareBitmap；
    /// 若检测到直通 alpha（通道值大于 alpha）则先转换为预乘 alpha。
    /// </summary>
    private static SoftwareBitmap? HBITMAPToSoftwareBitmap(IntPtr hBitmap, int fallbackSize)
    {
        var width = fallbackSize;
        var height = fallbackSize;
        if (NativeMethods.GetObjectW(hBitmap, Marshal.SizeOf<NativeMethods.BITMAP>(), out var bmp) > 0 &&
            bmp.bmWidth > 0 && bmp.bmHeight != 0)
        {
            width = bmp.bmWidth;
            height = Math.Abs(bmp.bmHeight);
        }
        if (width <= 0 || height <= 0 || (long)width * height > 4096L * 4096L)
        {
            return null;
        }

        var bmi = new NativeMethods.BITMAPINFO();
        bmi.bmiHeader.biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>();
        bmi.bmiHeader.biWidth = width;
        bmi.bmiHeader.biHeight = -height; // top-down，行序与 SoftwareBitmap 一致
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        bmi.bmiHeader.biCompression = 0;

        var pixels = new byte[width * height * 4];
        var hdc = NativeMethods.CreateCompatibleDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero)
        {
            return null;
        }
        uint lines;
        try
        {
            lines = NativeMethods.GetDIBits(hdc, hBitmap, 0, (uint)height, pixels, ref bmi, 0);
        }
        finally
        {
            NativeMethods.DeleteDC(hdc);
        }
        if (lines == 0)
        {
            return null;
        }

        var anyAlpha = false;
        var straightAlpha = false;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var a = pixels[i + 3];
            if (a != 0)
            {
                anyAlpha = true;
            }
            if (pixels[i] > a || pixels[i + 1] > a || pixels[i + 2] > a)
            {
                straightAlpha = true;
            }
        }
        // 完全没有 alpha 通道的位图交给 SHGetFileInfo 回退处理，避免整张图变透明
        if (!anyAlpha)
        {
            return null;
        }
        if (straightAlpha)
        {
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var a = pixels[i + 3];
                if (a == 0)
                {
                    pixels[i] = 0;
                    pixels[i + 1] = 0;
                    pixels[i + 2] = 0;
                }
                else if (a < 255)
                {
                    pixels[i] = (byte)((pixels[i] * a + 127) / 255);
                    pixels[i + 1] = (byte)((pixels[i + 1] * a + 127) / 255);
                    pixels[i + 2] = (byte)((pixels[i + 2] * a + 127) / 255);
                }
            }
        }

        using var writer = new DataWriter();
        writer.WriteBytes(pixels);
        var buffer = writer.DetachBuffer();
        return SoftwareBitmap.CreateCopyFromBuffer(
            buffer, BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);
    }

    /// <summary>
    /// 先把图标 DrawIconEx 到 32 位 DIB，再用 AlphaBlend 合成到目标 DIB（保证 alpha 正确），
    /// 最后直接读目标像素转 SoftwareBitmap。
    /// </summary>
    private static SoftwareBitmap? HIconToSoftwareBitmap(IntPtr hIcon, int size)
    {
        var hdc = NativeMethods.CreateCompatibleDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero)
        {
            return null;
        }

        var bmi = new NativeMethods.BITMAPINFO();
        bmi.bmiHeader.biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>();
        bmi.bmiHeader.biWidth = size;
        bmi.bmiHeader.biHeight = -size; // top-down，行序与 SoftwareBitmap 一致
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        bmi.bmiHeader.biCompression = 0;

        var srcBits = IntPtr.Zero;
        var dstBits = IntPtr.Zero;
        var hSrc = NativeMethods.CreateDIBSection(hdc, ref bmi, 0, out srcBits, IntPtr.Zero, 0);
        var hDst = NativeMethods.CreateDIBSection(hdc, ref bmi, 0, out dstBits, IntPtr.Zero, 0);
        if (hSrc == IntPtr.Zero || hDst == IntPtr.Zero || srcBits == IntPtr.Zero || dstBits == IntPtr.Zero)
        {
            if (hSrc != IntPtr.Zero) NativeMethods.DeleteObject(hSrc);
            if (hDst != IntPtr.Zero) NativeMethods.DeleteObject(hDst);
            NativeMethods.DeleteDC(hdc);
            return null;
        }

        var stride = size * 4;
        var oldBitmap = NativeMethods.SelectObject(hdc, hSrc);
        try
        {
            for (var i = 0; i < stride * size; i++) Marshal.WriteByte(srcBits, i, 0);
            NativeMethods.DrawIconEx(hdc, 0, 0, hIcon, size, size, 0, IntPtr.Zero, DI_NORMAL);

            var hdcDst = NativeMethods.CreateCompatibleDC(IntPtr.Zero);
            if (hdcDst == IntPtr.Zero) return null;
            var oldDst = NativeMethods.SelectObject(hdcDst, hDst);
            try
            {
                for (var i = 0; i < stride * size; i++) Marshal.WriteByte(dstBits, i, 0);
                var blend = new NativeMethods.BLENDFUNCTION
                {
                    BlendOp = 0,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = 1, // AC_SRC_ALPHA
                };
                NativeMethods.AlphaBlend(
                    hdcDst, 0, 0, size, size, hdc, 0, 0, size, size, blend);

                var pixels = new byte[stride * size];
                Marshal.Copy(dstBits, pixels, 0, pixels.Length);

                using var writer = new DataWriter();
                writer.WriteBytes(pixels);
                var buffer = writer.DetachBuffer();
                return SoftwareBitmap.CreateCopyFromBuffer(
                    buffer, BitmapPixelFormat.Bgra8, size, size, BitmapAlphaMode.Premultiplied);
            }
            finally
            {
                NativeMethods.SelectObject(hdcDst, oldDst);
                NativeMethods.DeleteDC(hdcDst);
            }
        }
        finally
        {
            NativeMethods.SelectObject(hdc, oldBitmap);
            NativeMethods.DeleteObject(hSrc);
            NativeMethods.DeleteObject(hDst);
            NativeMethods.DeleteDC(hdc);
        }
    }
}
