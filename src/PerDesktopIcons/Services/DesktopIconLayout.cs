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
    private const int SVSI_POSITIONITEM = 0x00000080;

    /// <summary>
    /// 桌面上的 Shell 虚拟项（非真实文件），本工具永不读写它们的位置。
    /// GetPath 对这些项返回 null，这里再显式列一次作为双保险。
    /// </summary>
    private static readonly HashSet<string> VirtualItems = new(StringComparer.OrdinalIgnoreCase)
    {
        "此电脑", "This PC", "我的电脑", "回收站", "Recycle Bin", "Network", "网络",
    };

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

    // IFolderView2 用于关闭/查询“自动排列图标”。
    // 官方 vtable：IFolderView 的 18 个方法之后，SetCurrentFolderFlags 是第 19 个（索引 18）。
    [ComImport]
    [Guid("1af3a467-214f-4298-908e-06b03e0b39f9")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView2
    {
        // ---- IFolderView 的 18 个方法（用 gap 跳过）----
        void _VtblGap_IFolderView_18();

        // ---- IFolderView2 追加方法，从索引 18 开始 ----
        void SetSortColumn(int iColumn);
        void GetSortColumn(out int piColumn);
        void SetSortColumnDirection(int iDirection);
        void GetSortColumnDirection(out int piDirection);
        void GetSortColumnPixel(out int piColumn);
        void SetCurrentViewMode(uint viewMode);
        void GetCurrentViewMode(out uint pViewMode);
        void SetFolderFlags(uint dwFlags, uint dwMask);
        void GetFolderFlags(out uint pdwFlags);
        void SetCurrentFolderFlags(uint dwFlags, uint dwMask);
        void GetCurrentFolderFlags(out uint pdwFlags);
        void _VtblGap2_Rest();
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
                    continue; // 虚拟项（此电脑/回收站等）没有文件系统路径，跳过
                }
                var name = Path.GetFileName(path);
                if (VirtualItems.Contains(name))
                {
                    continue;
                }
                view.GetItemPosition(pidl, out var pt);
                result[name] = pt;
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

    /// <summary>
    /// 一次性把多个图标移动到各自目标位置。相比逐个调用 SetPosition，
    /// 批量提交可避免 Shell 在每次调用后重排导致的连锁错位。
    /// 返回实际找到并设置的图标数量。
    /// </summary>
    public int SetPositions(IReadOnlyList<(string Name, int X, int Y)> items)
    {
        if (items.Count == 0)
        {
            return 0;
        }
        var view = GetDesktopFolderView();
        if (view is null)
        {
            return 0;
        }

        try
        {
            var wanted = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                wanted[item.Name] = (item.X, item.Y);
            }

            var pidls = new List<IntPtr>();
            var points = new List<NativeMethods.POINT>();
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
                var name = Path.GetFileName(path);
                if (!wanted.TryGetValue(name, out var target))
                {
                    continue;
                }
                pidls.Add(pidl);
                points.Add(new NativeMethods.POINT(target.X, target.Y));
            }

            if (pidls.Count == 0)
            {
                return 0;
            }
            view.SelectAndPositionItems(pidls.Count, pidls.ToArray(), points.ToArray(), SVSI_POSITIONITEM);
            return pidls.Count;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"批量设置图标位置失败：{ex.Message}");
            return 0;
        }
    }

    private const uint FWF_AUTOARRANGE = 0x00000001;

    /// <summary>
    /// 关闭桌面的“自动排列图标”。自动排列开启时 Explorer 会忽略程序设置的坐标，
    /// 导致跨虚拟桌面还原位置后乱序。用 IFolderView2::SetCurrentFolderFlags 只影响当前会话，
    /// 不写注册表，异常时静默跳过。
    /// </summary>
    public void DisableAutoArrange()
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            var windows = shell.Windows;
            var hwnd = 0;
            var dispatch = windows.FindWindowSW(
                Type.Missing, Type.Missing, SWC_DESKTOP, ref hwnd, SWFO_NEEDDISPATCH);
            if (dispatch is not IServiceProvider provider) return;
            var browser = provider.QueryService(SID_STopLevelBrowser, typeof(IShellBrowser).GUID) as IShellBrowser;
            var view = browser?.QueryActiveShellView() as IFolderView2;
            if (view is null) return;
            view.GetCurrentFolderFlags(out var flags);
            if ((flags & FWF_AUTOARRANGE) != 0)
            {
                // dwMask 指定要修改的位：清除 AUTOARRANGE
                view.SetCurrentFolderFlags(0, FWF_AUTOARRANGE);
                System.Diagnostics.Debug.WriteLine("已关闭桌面自动排列图标");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"关闭自动排列失败（不影响主功能）：{ex.Message}");
        }
    }

    /// <summary>通知 Explorer 刷新桌面图标。</summary>
    public static void Refresh()
    {
        NativeMethods.SHChangeNotify(
            NativeMethods.SHCNE_ASSOCCHANGED, NativeMethods.SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
    }
}
