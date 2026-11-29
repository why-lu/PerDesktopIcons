using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media.Imaging;
using PerDesktopIcons.Native;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PerDesktopIcons.Services;

/// <summary>
/// 用 SHGetFileInfoW 取文件真实图标（.lnk/.url/.exe 都能拿到正确图标），
/// 用 CreateDIBSection 创建 32 位 BGRA 位图直接绘制图标并读取像素，转成 SoftwareBitmapSource。
/// 比 GetThumbnailAsync 可靠（后者对快捷方式常返回空白）。
/// </summary>
public static class FileIconService
{
    private const uint SHGFI_LINKOVERLAY = 0x00008000;
    private const uint DI_NORMAL = 0x0003;

    public static async Task<SoftwareBitmapSource?> GetIconAsync(string path, int size = 32)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        var flags = NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON |
                    NativeMethods.SHGFI_ADDOVERLAYS;
        var ext = Path.GetExtension(path);
        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
        {
            flags |= SHGFI_LINKOVERLAY;
        }

        var info = new NativeMethods.SHFILEINFOW();
        var result = NativeMethods.SHGetFileInfoW(
            path, 0, ref info,
            (uint)Marshal.SizeOf(typeof(NativeMethods.SHFILEINFOW)), flags);

        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var bitmap = HIconToSoftwareBitmap(info.hIcon, size);
            if (bitmap is null)
            {
                return null;
            }
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap);
            return source;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"提取文件图标失败 {path}：{ex.Message}");
            return null;
        }
        finally
        {
            NativeMethods.DestroyIcon(info.hIcon);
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
            // 源：清零后画图标
            for (var i = 0; i < stride * size; i++) Marshal.WriteByte(srcBits, i, 0);
            NativeMethods.DrawIconEx(hdc, 0, 0, hIcon, size, size, 0, IntPtr.Zero, DI_NORMAL);

            // 目标：清零后用 AlphaBlend 合成（AC_SRC_ALPHA 保留源 alpha）
            var hdcDst = NativeMethods.CreateCompatibleDC(IntPtr.Zero);
            if (hdcDst == IntPtr.Zero) return null;
            var oldDst = NativeMethods.SelectObject(hdcDst, hDst);
            try
            {
                for (var i = 0; i < stride * size; i++) Marshal.WriteByte(dstBits, i, 0);
                var blend = new NativeMethods.BLENDFUNCTION
                {
                    BlendOp = 0,           // AC_SRC_OVER
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = 1,       // AC_SRC_ALPHA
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
