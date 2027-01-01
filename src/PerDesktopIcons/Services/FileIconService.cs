using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml.Media.Imaging;
using PerDesktopIcons.Native;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PerDesktopIcons.Services;

/// <summary>
/// 提取文件真实图标：
/// - .lnk/.url 先用 IShellLink 解析出目标路径，再取目标的图标（Dev-C++ 快捷方式显示 Dev-C++ 图标）；
/// - SHGetFileInfoW 必须带 SHGFI_USEFILEATTRIBUTES 才返回图标（本机实测）；
/// - HICON 画到 DIB，用 AlphaBlend 保留 alpha，转 SoftwareBitmapSource。
/// </summary>
public static class FileIconService
{
    private const uint DI_NORMAL = 0x0003;
    private const uint SHGFI_USEFILEATTRIBUTES = 0x00000010;
    private const int MaxCacheEntries = 256;
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, SoftwareBitmapSource> IconCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> IconCacheOrder = new();

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath(StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription(StringBuilder pszName, int cchMaxName);
        void SetDescription(string pszName);
        void GetWorkingDirectory(StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory(string pszDir);
        void GetArguments(StringBuilder pszArgs, int cchMaxPath);
        void SetArguments(string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation(StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation(string pszIconPath, int iIcon);
        void SetRelativePath(string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath(string pszFile);
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    /// <summary>设置窗口关闭后释放静态图标缓存，避免托盘常驻期间长期保留已不再使用的位图。</summary>
    public static void ClearIconCache()
    {
        lock (CacheLock)
        {
            IconCache.Clear();
            IconCacheOrder.Clear();
        }
    }

    /// <summary>取文件路径的真实图标（带基于修改时间的内存缓存），失败返回 null。</summary>
    public static async Task<SoftwareBitmapSource?> GetIconAsync(string path, int size = 32)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        string? cacheKey = null;
        try
        {
            var ticks = File.GetLastWriteTimeUtc(path).Ticks;
            cacheKey = $"{path}|{size}|{ticks}";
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

        // 快捷方式解析成目标路径；.url 文件解析出 URL，用浏览器图标兜底
        var iconSource = path;
        var ext = Path.GetExtension(path);
        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var target = ResolveShortcutTarget(path);
            if (!string.IsNullOrWhiteSpace(target) && File.Exists(target))
            {
                iconSource = target;
            }
        }

        var info = new NativeMethods.SHFILEINFOW();
        var flags = NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON | SHGFI_USEFILEATTRIBUTES;
        var result = NativeMethods.SHGetFileInfoW(
            iconSource, 0, ref info,
            (uint)Marshal.SizeOf(typeof(NativeMethods.SHFILEINFOW)), flags);

        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            // 注意：不能 using/Dispose 这个 SoftwareBitmap。SoftwareBitmapSource 只持有引用不复制像素，
            // XAML 在 Image 首次可见/虚拟化回收/设备重建时会再次读取；若已 Close 会抛 RO_E_CLOSED(0x80000013)
            // 并在 Microsoft.UI.Xaml 原生层 fail-fast（0xc000027b），托管异常处理器无法捕获。生命周期交给 GC。
            var bitmap = HIconToSoftwareBitmap(info.hIcon, size);
            if (bitmap is null)
            {
                return null;
            }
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
        finally
        {
            NativeMethods.DestroyIcon(info.hIcon);
        }
    }

    /// <summary>解析 .lnk 的目标路径。</summary>
    private static string? ResolveShortcutTarget(string shortcutPath)
    {
        object? comObj = null;
        try
        {
            comObj = new ShellLink();
            var link = (IShellLinkW)comObj;
            var persist = (System.Runtime.InteropServices.ComTypes.IPersistFile)link;
            persist.Load(shortcutPath, 0);
            var sb = new StringBuilder(1024);
            link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            return sb.ToString();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"解析快捷方式失败 {shortcutPath}：{ex.Message}");
            return null;
        }
        finally
        {
            if (comObj is not null && Marshal.IsComObject(comObj))
            {
                Marshal.FinalReleaseComObject(comObj);
            }
        }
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
