using System.Runtime.InteropServices;
using PerDesktopIcons.Models;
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
            AppLogger.Info($"获取桌面视图失败：{ex.Message}");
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

    /// <summary>读取 Shell 项的显示名（虚拟项如"回收站"没有文件系统路径，用显示名识别）。</summary>
    private static string? GetDisplayName(IntPtr pidl)
    {
        try
        {
            var hr = NativeMethods.SHGetNameFromIDList(pidl, NativeMethods.SIGDN_NORMALDISPLAY, out var ptr);
            if (hr != 0 || ptr == IntPtr.Zero)
            {
                return null;
            }
            var name = Marshal.PtrToStringUni(ptr);
            NativeMethods.CoTaskMemFree(ptr);
            return name;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>返回当前桌面上所有可见项的 文件名 -&gt; 位置。</summary>
    public Dictionary<string, NativeMethods.POINT> GetAll() => GetAllCore(includeVirtual: false);

    /// <summary>
    /// 返回所有可见项的位置，含虚拟项（回收站/此电脑等）。
    /// 虚拟项用 IconLayoutMath.VirtualKey 前缀的 key 区分，不会与真实文件名冲突。
    /// </summary>
    public Dictionary<string, NativeMethods.POINT> GetAllIncludingVirtual() => GetAllCore(includeVirtual: true);

    private Dictionary<string, NativeMethods.POINT> GetAllCore(bool includeVirtual)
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
                    // 虚拟项没有文件系统路径
                    if (!includeVirtual)
                    {
                        continue;
                    }
                    var display = GetDisplayName(pidl);
                    if (string.IsNullOrWhiteSpace(display) || !VirtualItems.Contains(display))
                    {
                        continue;
                    }
                    view.GetItemPosition(pidl, out var vpt);
                    result[IconLayoutMath.VirtualKey(display)] = vpt;
                    continue;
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
            AppLogger.Info($"读取桌面图标位置失败：{ex.Message}");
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
            AppLogger.Info($"设置图标位置失败：{ex.Message}");
        }
        return false;
    }

    private const int SVSI_NOSTATECHANGE = unchecked((int)0x80000000);
    private const int POSITION_FLAGS = SVSI_POSITIONITEM | SVSI_NOSTATECHANGE;

    /// <summary>
    /// 逐项把图标定位到目标坐标，并立即回读校验；对未到位的项重新设置。
    /// 返回"仍需修正的图标数量"（0 表示全部到位）。
    /// 参考 Maroom（同场景开源项目）与 Raymond Chen 官方范例：逐项定位 + 回读重试，
    /// 因为 Explorer 在 MoveIn 后仍会异步把迟到的图标放到默认槽位。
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
            return items.Count;
        }

        try
        {
            var wanted = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                wanted[item.Name] = (item.X, item.Y);
            }

            // 本轮在视图里实际观测到的坐标。关键：迟到的图标此时还不在视图里，
            // 不会被写入 observed，FindUnpositioned 会据此把它们算作"未到位"，
            // 避免调用方误判为全部完成而提前退出（这正是切换后"几个图标乱序"的根因）。
            var observed = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
            var count = view.ItemCount(0);
            for (var i = 0; i < count; i++)
            {
                var pidl = view.Item(i);
                if (pidl == IntPtr.Zero)
                {
                    continue;
                }
                // 解析当前项的 key：真实文件用文件名，虚拟项用 VirtualKey(显示名)。
                string key;
                var path = GetPath(pidl);
                if (path is null)
                {
                    var display = GetDisplayName(pidl);
                    if (string.IsNullOrWhiteSpace(display) || !VirtualItems.Contains(display))
                    {
                        continue;
                    }
                    key = IconLayoutMath.VirtualKey(display);
                }
                else
                {
                    key = Path.GetFileName(path);
                }
                if (!wanted.TryGetValue(key, out var target))
                {
                    continue;
                }
                var name = key;

                // 已在目标位置则跳过
                view.GetItemPosition(pidl, out var now);
                if (now.X == target.X && now.Y == target.Y)
                {
                    observed[name] = (now.X, now.Y);
                    continue;
                }

                // 逐项定位（不缓存 PIDL，每轮重新枚举），带 NOSTATECHANGE 避免改变选中/焦点
                var pt = new NativeMethods.POINT(target.X, target.Y);
                view.SelectAndPositionItems(1, new[] { pidl }, new[] { pt }, POSITION_FLAGS);

                // 回读校验（无论成功与否都记录观测值）
                view.GetItemPosition(pidl, out var after);
                observed[name] = (after.X, after.Y);
            }

            var unpositioned = IconLayoutMath.FindUnpositioned(wanted, observed);
            return unpositioned.Count;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"设置图标位置失败：{ex.Message}");
            return items.Count;
        }
    }

    /// <summary>通知 Explorer 刷新桌面图标。</summary>
    public static void Refresh()
    {
        NativeMethods.SHChangeNotify(
            NativeMethods.SHCNE_ASSOCCHANGED, NativeMethods.SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
    }
}
