using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media.Imaging;
using PerDesktopIcons.Native;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PerDesktopIcons.Services;

/// <summary>
/// 用 Shell 的 SHGetFileInfo 提取文件真实图标（对 .lnk/.url/.exe 都能拿到正确图标，
/// 比 StorageFile.GetThumbnailAsync 可靠）。HICON 画到 32 位 DIB 后转成 SoftwareBitmapSource。
/// </summary>
public static class FileIconService
{
    /// <summary>取文件路径的真实图标，失败返回 null。</summary>
    public static async Task<SoftwareBitmapSource?> GetIconAsync(string path, int size = 32)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        var info = new NativeMethods.SHFILEINFOW();
        var result = NativeMethods.SHGetFileInfoW(
            path, 0, ref info,
            (uint)Marshal.SizeOf(typeof(NativeMethods.SHFILEINFOW)),
            NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON | NativeMethods.SHGFI_ADDOVERLAYS);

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

    /// <summary>把 HICON 画到 32 位 BGRA DIB，转成预乘 alpha 的 SoftwareBitmap。</summary>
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
        bmi.bmiHeader.biHeight = size * 2; // 上：颜色，下：掩码
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        bmi.bmiHeader.biCompression = 0;

        var hBitmap = NativeMethods.CreateCompatibleBitmap(hdc, size, size * 2);
        if (hBitmap == IntPtr.Zero)
        {
            NativeMethods.DeleteDC(hdc);
            return null;
        }

        var oldBitmap = NativeMethods.SelectObject(hdc, hBitmap);
        try
        {
            var rect = new NativeMethods.RECT { Left = 0, Top = 0, Right = size, Bottom = size * 2 };
            NativeMethods.FillRect(hdc, ref rect, IntPtr.Zero); // 透明背景
            NativeMethods.DrawIconEx(hdc, 0, 0, hIcon, size, size, 0, IntPtr.Zero, 0x0003 /* DI_NORMAL */);

            // 只读颜色部分（下半，高度 = size）。DIB 自下而上，读 y=size..2*size。
            var readInfo = new NativeMethods.BITMAPINFO();
            readInfo.bmiHeader.biSize = bmi.bmiHeader.biSize;
            readInfo.bmiHeader.biWidth = size;
            readInfo.bmiHeader.biHeight = size;
            readInfo.bmiHeader.biPlanes = 1;
            readInfo.bmiHeader.biBitCount = 32;
            readInfo.bmiHeader.biCompression = 0;

            var stride = size * 4;
            var pixels = new byte[stride * size];
            var read = NativeMethods.GetDIBits(hdc, hBitmap, (uint)size, (uint)size, pixels, ref readInfo, 0);
            if (read == 0)
            {
                return null;
            }

            // GetDIBits 自下而上输出，翻转到从上到下（SoftwareBitmap 的行序）
            var flipped = new byte[pixels.Length];
            for (var y = 0; y < size; y++)
            {
                var srcOffset = (size - 1 - y) * stride;
                var dstOffset = y * stride;
                Array.Copy(pixels, srcOffset, flipped, dstOffset, stride);
            }

            using var writer = new DataWriter();
            writer.WriteBytes(flipped);
            var buffer = writer.DetachBuffer();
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
