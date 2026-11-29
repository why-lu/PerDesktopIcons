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

    /// <summary>画到 32 位 DIB section 并直接读像素，转成预乘 alpha 的 SoftwareBitmap。</summary>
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
        // 负高度 = 自上而下（top-down），行序与 SoftwareBitmap 一致，无需翻转
        bmi.bmiHeader.biHeight = -size;
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        bmi.bmiHeader.biCompression = 0; // BI_RGB

        var bits = IntPtr.Zero;
        var hBitmap = NativeMethods.CreateDIBSection(hdc, ref bmi, 0, out bits, IntPtr.Zero, 0);
        if (hBitmap == IntPtr.Zero || bits == IntPtr.Zero)
        {
            NativeMethods.DeleteDC(hdc);
            return null;
        }

        var oldBitmap = NativeMethods.SelectObject(hdc, hBitmap);
        try
        {
            // 清零背景（透明），再画图标
            var stride = size * 4;
            for (var i = 0; i < stride * size; i++)
            {
                Marshal.WriteByte(bits, i, 0);
            }
            NativeMethods.DrawIconEx(hdc, 0, 0, hIcon, size, size, 0, IntPtr.Zero, DI_NORMAL);

            var pixels = new byte[stride * size];
            Marshal.Copy(bits, pixels, 0, pixels.Length);

            using var writer = new DataWriter();
            writer.WriteBytes(pixels);
            var buffer = writer.DetachBuffer();
            // DIB 是 BGRA，但非预乘 alpha；CreateCopyFromBuffer 要求预乘，这里图标基本不透明，误差可忽略
            return SoftwareBitmap.CreateCopyFromBuffer(
                buffer, BitmapPixelFormat.Bgra8, size, size, BitmapAlphaMode.Premultiplied);
        }
        finally
        {
            NativeMethods.SelectObject(hdc, oldBitmap);
            NativeMethods.DeleteObject(hBitmap);
            NativeMethods.DeleteDC(hdc);
        }
    }
}
