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

    public DesktopService()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(CLSID_VirtualDesktopManager);
            _manager = type is null ? null : (IVirtualDesktopManager?)Activator.CreateInstance(type);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"无法创建 IVirtualDesktopManager：{ex.Message}");
            _manager = null;
        }

        VirtualDesktop.CurrentChanged += OnCurrentChanged;
    }

    private void OnCurrentChanged(object? sender, VirtualDesktopChangedEventArgs e)
    {
        CurrentChanged?.Invoke(this, EventArgs.Empty);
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
                System.Diagnostics.Debug.WriteLine($"读取当前桌面失败：{ex.Message}");
                return "unknown";
            }
        }
    }

    public IReadOnlyList<Guid> GetDesktopIds()
    {
        try
        {
            return VirtualDesktop.GetDesktops().Select(d => d.Id).ToList();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"枚举桌面失败：{ex.Message}");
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
            System.Diagnostics.Debug.WriteLine($"切换桌面失败：{ex.Message}");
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
            System.Diagnostics.Debug.WriteLine($"相对切换桌面失败：{ex.Message}");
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
            var id = VirtualDesktop.Current.Id;
            var hr = _manager.MoveWindowToDesktop(hwnd, ref id);
            if (hr != 0)
            {
                System.Diagnostics.Debug.WriteLine($"移动覆盖层到当前桌面失败：0x{hr:X8}");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"移动覆盖层异常：{ex.Message}");
        }
    }

    public void Dispose()
    {
        VirtualDesktop.CurrentChanged -= OnCurrentChanged;
    }
}
