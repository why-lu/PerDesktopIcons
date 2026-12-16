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
    private const int SVSI_NOSTATECHANGE = unchecked((int)0x80000000);
    private const int POSITION_FLAGS = SVSI_POSITIONITEM | SVSI_NOSTATECHANGE;

    /// <summary>
    /// 桌面 Shell 虚拟项显示名兜底列表（优先通过 SIGDN_DESKTOPABSOLUTEPARSING 的 CLSID 解析名识别，
    /// 不受系统语言和用户重命名影响；仅在个别系统项拿不到解析名时用此列表兜底）。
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

    private static string? GetShellName(IntPtr pidl, int sigdn)
    {
        try
        {
            var hr = NativeMethods.SHGetNameFromIDList(pidl, sigdn, out var ptr);
            if (hr != 0 || ptr == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                return Marshal.PtrToStringUni(ptr);
            }
            finally
            {
                NativeMethods.CoTaskMemFree(ptr);
            }
        }
        catch
        {
            return null;
        }
    }

    private static string? GetPath(IntPtr pidl) => GetShellName(pidl, NativeMethods.SIGDN_FILESYSPATH);

    /// <summary>读取 Shell 项的显示名（供旧版配置键兼容与兜底识别）。</summary>
    private static string? GetDisplayName(IntPtr pidl) => GetShellName(pidl, NativeMethods.SIGDN_NORMALDISPLAY);

    /// <summary>读取 Shell 项的桌面绝对解析名（虚拟项返回如 ::{645FF040-...}，跨语言且不受重命名影响）。</summary>
    private static string? GetParsingName(IntPtr pidl) => GetShellName(pidl, NativeMethods.SIGDN_DESKTOPABSOLUTEPARSING);

    /// <summary>
    /// 解析虚拟项的规范 key（优先 CLSID 解析名，兜底显示名），并返回其旧版显示名 key 供向后兼容匹配。
    /// </summary>
    private static (string? CanonicalKey, string? LegacyKey) ResolveVirtualKeys(IntPtr pidl)
    {
        var parsing = GetParsingName(pidl);
        var display = GetDisplayName(pidl);

        string? canonical = null;
        if (IconLayoutMath.IsVirtualParsingName(parsing))
        {
            canonical = IconLayoutMath.VirtualKey(parsing!);
        }

        string? legacy = null;
        if (!string.IsNullOrWhiteSpace(display) && VirtualItems.Contains(display))
        {
            legacy = IconLayoutMath.VirtualKey(display);
        }

        canonical ??= legacy;
        return (canonical, legacy);
    }

    /// <summary>返回当前桌面上所有可见真实文件项的 文件名 -&gt; 位置。</summary>
    public Dictionary<string, NativeMethods.POINT> GetAll() => GetAllCore(includeVirtual: false);

    /// <summary>
    /// 返回所有可见项的位置，含虚拟项（回收站/此电脑等）。
    /// 虚拟项用 IconLayoutMath.VirtualKey 前缀的 key 区分，不会与真实文件名冲突。
    /// </summary>
    public Dictionary<string, NativeMethods.POINT> GetAllIncludingVirtual() => GetAllCore(includeVirtual: true);

    /// <summary>安全读取第 i 项 PIDL：Explorer 异步增删图标时索引可能缩小并抛 E_BOUNDS(0x8000000B)，遇到即平滑终止本轮枚举。</summary>
    private static bool TryGetItem(IFolderView view, int index, out IntPtr pidl)
    {
        try
        {
            pidl = view.Item(index);
            return true;
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x8000000B))
        {
            pidl = IntPtr.Zero;
            return false;
        }
    }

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
                if (!TryGetItem(view, i, out var pidl))
                {
                    break;
                }
                if (pidl == IntPtr.Zero)
                {
                    continue;
                }
                try
                {
                    var path = GetPath(pidl);
                    if (path is null)
                    {
                        // 虚拟项没有文件系统路径
                        if (!includeVirtual)
                        {
                            continue;
                        }
                        var (canonicalKey, _) = ResolveVirtualKeys(pidl);
                        if (canonicalKey is null)
                        {
                            continue;
                        }
                        view.GetItemPosition(pidl, out var vpt);
                        result[canonicalKey] = vpt;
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
                finally
                {
                    // IFolderView::Item 返回的 PIDL 必须由调用方用 CoTaskMemFree 释放，防止非托管堆泄漏
                    NativeMethods.CoTaskMemFree(pidl);
                }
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
                if (!TryGetItem(view, i, out var pidl))
                {
                    break;
                }
                if (pidl == IntPtr.Zero)
                {
                    continue;
                }
                try
                {
                    var path = GetPath(pidl);
                    if (path is null || !string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    var pt = new NativeMethods.POINT(x, y);
                    view.SelectAndPositionItems(1, new[] { pidl }, new[] { pt }, POSITION_FLAGS);
                    return true;
                }
                finally
                {
                    NativeMethods.CoTaskMemFree(pidl);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"设置图标位置失败：{ex.Message}");
        }
        return false;
    }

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
                if (!TryGetItem(view, i, out var pidl))
                {
                    break;
                }
                if (pidl == IntPtr.Zero)
                {
                    continue;
                }
                try
                {
                    // 解析当前项的 key：真实文件用文件名，虚拟项优先匹配规范 CLSID key，兼容旧版显示名 key。
                    string? matchedKey = null;
                    string? aliasLegacyKey = null;
                    var path = GetPath(pidl);
                    if (path is null)
                    {
                        var (canonicalKey, legacyKey) = ResolveVirtualKeys(pidl);
                        if (canonicalKey is not null && wanted.ContainsKey(canonicalKey))
                        {
                            matchedKey = canonicalKey;
                            if (legacyKey is not null &&
                                !string.Equals(legacyKey, canonicalKey, StringComparison.OrdinalIgnoreCase) &&
                                wanted.ContainsKey(legacyKey))
                            {
                                aliasLegacyKey = legacyKey;
                            }
                        }
                        else if (legacyKey is not null && wanted.ContainsKey(legacyKey))
                        {
                            matchedKey = legacyKey;
                        }
                    }
                    else
                    {
                        var fileName = Path.GetFileName(path);
                        if (wanted.ContainsKey(fileName))
                        {
                            matchedKey = fileName;
                        }
                    }

                    if (matchedKey is null)
                    {
                        continue;
                    }
                    var target = wanted[matchedKey];

                    // 已在目标位置则跳过
                    view.GetItemPosition(pidl, out var now);
                    if (now.X == target.X && now.Y == target.Y)
                    {
                        observed[matchedKey] = (now.X, now.Y);
                        if (aliasLegacyKey is not null) observed[aliasLegacyKey] = (now.X, now.Y);
                        continue;
                    }

                    // 逐项定位（不缓存 PIDL，每轮重新枚举），带 NOSTATECHANGE 避免改变选中/焦点
                    var pt = new NativeMethods.POINT(target.X, target.Y);
                    view.SelectAndPositionItems(1, new[] { pidl }, new[] { pt }, POSITION_FLAGS);

                    // 回读校验（无论成功与否都记录观测值）
                    view.GetItemPosition(pidl, out var after);
                    observed[matchedKey] = (after.X, after.Y);
                    if (aliasLegacyKey is not null) observed[aliasLegacyKey] = (after.X, after.Y);
                }
                finally
                {
                    NativeMethods.CoTaskMemFree(pidl);
                }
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

    /// <summary>通知 Explorer 刷新用户桌面和公共桌面目录，确保空桌面和批量文件变更及时更新。</summary>
    public static void Refresh()
    {
        RefreshDirectory(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        RefreshDirectory(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
    }

    private static void RefreshDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var pathPointer = Marshal.StringToHGlobalUni(path);
        try
        {
            NativeMethods.SHChangeNotify(
                NativeMethods.SHCNE_UPDATEDIR, NativeMethods.SHCNF_PATHW, pathPointer, IntPtr.Zero);
        }
        finally
        {
            Marshal.FreeHGlobal(pathPointer);
        }
    }
}
