using System.Runtime.InteropServices;
using WindowsDesktop;

namespace PerDesktopIcons.Services;

/// <summary>
/// 虚拟桌面服务的薄封装。
/// 枚举/切换依赖 MIT 库 Slions.VirtualDesktop（内部 COM，带版本探测）；
/// 把本进程窗口移到新桌面只用微软有文档的 IVirtualDesktopManager。
/// </summary>
public sealed class DesktopService : IDisposable
{
    [ComImport]
    [Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig]
        int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, [MarshalAs(UnmanagedType.Bool)] out bool onCurrentDesktop);

        [PreserveSig]
        int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);

        [PreserveSig]
        int MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
    }

    private static readonly Guid CLSID_VirtualDesktopManager =
        new("aa509086-5ca9-4c25-8f95-589d3c07b48a");

    private readonly IVirtualDesktopManager? _manager;

    public event EventHandler? CurrentChanged;

    /// <summary>虚拟桌面数量/集合发生变化（新建或销毁桌面）时触发，用于同步首页列表、设置页快捷键动作与全局热键注册。</summary>
    public event EventHandler? DesktopsChanged;

    public DesktopService()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(CLSID_VirtualDesktopManager);
            _manager = type is null ? null : (IVirtualDesktopManager?)Activator.CreateInstance(type);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"无法创建 IVirtualDesktopManager：{ex.Message}");
            _manager = null;
        }

        try
        {
            VirtualDesktop.CurrentChanged += OnCurrentChanged;
            VirtualDesktop.Created += OnDesktopCreated;
            VirtualDesktop.Destroyed += OnDesktopDestroyed;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"订阅虚拟桌面事件失败：{ex.Message}");
        }
    }

    private void OnCurrentChanged(object? sender, VirtualDesktopChangedEventArgs e)
    {
        CurrentChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnDesktopCreated(object? sender, VirtualDesktop desktop)
    {
        DesktopsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnDesktopDestroyed(object? sender, VirtualDesktopDestroyEventArgs e)
    {
        DesktopsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>当前桌面稳定 key（用于配置字典）。</summary>
    public string CurrentKey
    {
        get
        {
            try
            {
                return VirtualDesktop.Current.Id.ToString("N");
            }
            catch (Exception ex)
            {
                AppLogger.Info($"读取当前桌面失败：{ex.Message}");
                return "unknown";
            }
        }
    }

    /// <summary>系统 build 号（如 22621、26100、26200）。</summary>
    public static int OSBuild => Environment.OSVersion.Version.Build;

    /// <summary>
    /// 探测虚拟桌面支持是否可用：Slions 库用未公开 COM 接口，
    /// 若当前 build 的接口 IID/vtable 不匹配，枚举会抛异常。
    /// 返回 (是否可用, 桌面数, 错误信息)。
    /// </summary>
    public (bool Available, int Count, string Error) ProbeSupport()
    {
        try
        {
            var desktops = VirtualDesktop.GetDesktops();
            return (true, desktops.Length, string.Empty);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"虚拟桌面探测失败：{ex.GetType().Name} {ex.Message}");
            return (false, 0, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>把 build 号转成可读的 Win11 版本名。</summary>
    public static string GetVersionLabel(int build) => build switch
    {
        >= 26000 => "Windows 11 24H2/25H2",
        >= 22631 => "Windows 11 23H2",
        >= 22621 => "Windows 11 22H2",
        >= 22000 => "Windows 11 21H2",
        >= 17763 => "Windows 10 / Server",
        _ => "不支持的系统",
    };

    public IReadOnlyList<Guid> GetDesktopIds()
    {
        try
        {
            return VirtualDesktop.GetDesktops().Select(d => d.Id).ToList();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"枚举桌面失败：{ex.Message}");
            return Array.Empty<Guid>();
        }
    }

    /// <summary>切换到第 index 个桌面（0 起）。</summary>
    public void SwitchTo(int index)
    {
        try
        {
            var desktops = VirtualDesktop.GetDesktops();
            if (index >= 0 && index < desktops.Length)
            {
                desktops[index].Switch();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"切换桌面失败：{ex.Message}");
        }
    }

    /// <summary>相对切换：delta = -1 上一个，+1 下一个，循环。</summary>
    public void SwitchRelative(int delta)
    {
        try
        {
            var desktops = VirtualDesktop.GetDesktops();
            if (desktops.Length == 0)
            {
                return;
            }

            var currentId = VirtualDesktop.Current.Id;
            var index = Array.FindIndex(desktops, d => d.Id == currentId);
            if (index < 0)
            {
                index = 0;
            }

            var next = (index + delta + desktops.Length) % desktops.Length;
            desktops[next].Switch();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"相对切换桌面失败：{ex.Message}");
        }
    }

    /// <summary>判断窗口当前是否位于活动虚拟桌面上。</summary>
    public bool IsWindowOnCurrentDesktop(IntPtr hwnd)
    {
        if (_manager is null || hwnd == IntPtr.Zero)
        {
            return true;
        }
        try
        {
            return _manager.IsWindowOnCurrentVirtualDesktop(hwnd, out var onCurrent) == 0 && onCurrent;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>把本进程创建的窗口直接移到指定 GUID 的虚拟桌面（不依赖 Current.Id 切换动画是否结束）。</summary>
    public bool MoveWindowToDesktop(IntPtr hwnd, Guid desktopId)
    {
        if (_manager is null || hwnd == IntPtr.Zero || desktopId == Guid.Empty)
        {
            return false;
        }

        try
        {
            var id = desktopId;
            var hr = _manager.MoveWindowToDesktop(hwnd, ref id);
            if (hr != 0)
            {
                AppLogger.Info($"移动窗口到目标桌面失败：0x{hr:X8}");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"移动窗口到目标桌面异常：{ex.Message}");
            return false;
        }
    }

    /// <summary>把本进程创建的窗口移到当前虚拟桌面，避免切换后被系统隐藏。</summary>
    public void MoveWindowToCurrentDesktop(IntPtr hwnd)
    {
        if (_manager is null || hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            MoveWindowToDesktop(hwnd, VirtualDesktop.Current.Id);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"移动覆盖层异常：{ex.Message}");
        }
    }

    public void Dispose()
    {
        try
        {
            VirtualDesktop.CurrentChanged -= OnCurrentChanged;
            VirtualDesktop.Created -= OnDesktopCreated;
            VirtualDesktop.Destroyed -= OnDesktopDestroyed;
        }
        catch
        {
            // 忽略 COM 未初始化或退出时的退订异常
        }
    }
}
