using System.Runtime.InteropServices;
using PerDesktopIcons.Native;

namespace PerDesktopIcons.Services;

/// <summary>
/// 通过 Shell 官方链路 IFolderView 读写桌面图标位置：
/// Shell.Application -> IShellWindows -> IServiceProvider -> IShellBrowser -> IFolderView。
/// 不使用跨进程 SysListView32 消息，Win10 1809+ / Win11 下可用。
/// 参考：Simon Mourier 的 IFolderView::SelectAndPositionItems 示例（Raymond Chen 官方文档链路）。
/// </summary>
public sealed class DesktopIconLayout
{
    private const int SWC_DESKTOP = 8;
    private const int SWFO_NEEDDISPATCH = 1;
    private static readonly Guid SID_STopLevelBrowser = new("4c96be40-915c-11cf-99d3-00aa004ae837");
    private const int SVSI_POSITIONITEM = 0x00000020;

    [ComImport]
    [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object QueryService(
            [MarshalAs(UnmanagedType.LPStruct)] Guid service,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid);
    }

    [ComImport]
    [Guid("000214E2-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void _VtblGap1_12();
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object QueryActiveShellView();
    }

    [ComImport]
    [Guid("cde725b0-ccc9-4519-917e-325d72fab4ce")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView
    {
        void _VtblGap1_3();
        IntPtr Item(int iItemIndex);
        int ItemCount(uint uFlags = 0);
        void _VtblGap2_3();
        void GetItemPosition(IntPtr pidl, out NativeMethods.POINT ppt);
        void _VtblGap1_4();
        void SelectAndPositionItems(
            int cidl,
            [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] apidl,
            [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] NativeMethods.POINT[] apt,
            int dwFlags);
    }

    private static IFolderView? GetDesktopFolderView()
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null)
            {
                return null;
            }
            dynamic shell = Activator.CreateInstance(shellType)!;
            var windows = shell.Windows;
            var hwnd = 0;
            var dispatch = windows.FindWindowSW(
                Type.Missing, Type.Missing, SWC_DESKTOP, ref hwnd, SWFO_NEEDDISPATCH);
            if (dispatch is not IServiceProvider provider)
            {
                return null;
            }
            var browser = provider.QueryService(SID_STopLevelBrowser, typeof(IShellBrowser).GUID) as IShellBrowser;
            var view = browser?.QueryActiveShellView();
            return view as IFolderView;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"获取桌面视图失败：{ex.Message}");
            return null;
        }
    }

    private static string? GetPath(IntPtr pidl)
    {
        try
        {
            var hr = NativeMethods.SHGetNameFromIDList(pidl, NativeMethods.SIGDN_FILESYSPATH, out var ptr);
            if (hr != 0 || ptr == IntPtr.Zero)
            {
                return null;
            }
            var path = Marshal.PtrToStringUni(ptr);
            NativeMethods.CoTaskMemFree(ptr);
            return path;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>返回当前桌面上所有可见项的 文件名 -&gt; 位置。</summary>
    public Dictionary<string, NativeMethods.POINT> GetAll()
    {
        var result = new Dictionary<string, NativeMethods.POINT>(StringComparer.OrdinalIgnoreCase);
        var view = GetDesktopFolderView();
        if (view is null)
        {
            return result;
        }

        try
        {
            var count = view.ItemCount(0);
            for (var i = 0; i < count; i++)
            {
                var pidl = view.Item(i);
                if (pidl == IntPtr.Zero)
                {
                    continue;
                }
                var path = GetPath(pidl);
                if (path is null)
                {
                    continue;
                }
                view.GetItemPosition(pidl, out var pt);
                result[Path.GetFileName(path)] = pt;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"读取桌面图标位置失败：{ex.Message}");
        }
        return result;
    }

    /// <summary>把指定文件名的桌面图标移动到目标位置。</summary>
    public bool SetPosition(string fileName, int x, int y)
    {
        var view = GetDesktopFolderView();
        if (view is null)
        {
            return false;
        }

        try
        {
            var count = view.ItemCount(0);
            for (var i = 0; i < count; i++)
            {
                var pidl = view.Item(i);
                if (pidl == IntPtr.Zero)
                {
                    continue;
                }
                var path = GetPath(pidl);
                if (path is null || !string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var pt = new NativeMethods.POINT(x, y);
                view.SelectAndPositionItems(1, new[] { pidl }, new[] { pt }, SVSI_POSITIONITEM);
                return true;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"设置图标位置失败：{ex.Message}");
        }
        return false;
    }

    /// <summary>通知 Explorer 刷新桌面图标。</summary>
    public static void Refresh()
    {
        NativeMethods.SHChangeNotify(
            NativeMethods.SHCNE_ASSOCCHANGED, NativeMethods.SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
    }
}
