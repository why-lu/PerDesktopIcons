using System.Runtime.InteropServices;
using PerDesktopIcons.Native;

namespace PerDesktopIcons.Services;

/// <summary>
/// 隐藏 Win32 窗口：承载托盘图标和全局热键。
/// WinUI 3 没有原生托盘/全局热键 API，因此走 Win32 互操作。
/// </summary>
public sealed class TrayHost : IDisposable
{
    private const string WindowClass = "PerDesktopIcons.Tray.Window";
    private const int WM_RBUTTONUP = 0x0205;
    private const uint IDI_APPLICATION = 32512;

    private readonly DesktopService _desktops;
    private readonly NativeMethods.WndProc _wndProc;
    private static NativeMethods.WndProc? s_rootedProc;

    private IntPtr _hwnd;
    private bool _disposed;

    public event Action? RequestSettings;
    public event Action? RequestToggleOverlay;
    public event Action? RequestExit;

    public TrayHost(DesktopService desktops)
    {
        _desktops = desktops;
        _wndProc = WndProc;
        s_rootedProc = _wndProc;

        var wc = new NativeMethods.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = NativeMethods.GetModuleHandleW(null),
            lpszClassName = WindowClass,
        };
        NativeMethods.RegisterClassExW(ref wc);

        _hwnd = NativeMethods.CreateWindowExW(
            0, WindowClass, "PerDesktopIcons Tray", 0,
            0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero,
            NativeMethods.GetModuleHandleW(null), IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            throw new InvalidOperationException("创建托盘宿主窗口失败。");
        }

        AddTrayIcon();
        RegisterHotKeys();
    }

    private IntPtr _customIcon = IntPtr.Zero;

    private void AddTrayIcon()
    {
        // 优先加载 exe 旁的自定义图标（Release 发布时随包携带），失败则用系统默认
        var iconPath = Path.Combine(AppContext.BaseDirectory, "app-icon.ico");
        if (File.Exists(iconPath))
        {
            _customIcon = NativeMethods.LoadImageW(IntPtr.Zero, iconPath,
                NativeMethods.IMAGE_ICON, 32, 32, NativeMethods.LR_LOADFROMFILE);
        }
        var data = new NativeMethods.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP,
            uCallbackMessage = NativeMethods.WM_TRAYICON,
            hIcon = _customIcon != IntPtr.Zero
                ? _customIcon
                : NativeMethods.LoadIconW(IntPtr.Zero, new IntPtr(IDI_APPLICATION)),
            szTip = "PerDesktopIcons - 分桌面图标",
        };
        NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_ADD, ref data);
    }

    private void RegisterHotKeys()
    {
        // Ctrl+Alt+1~4
        for (var i = 0; i < 4; i++)
        {
            NativeMethods.RegisterHotKey(_hwnd, i + 1,
                NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT, (uint)(0x31 + i));
        }
        // Ctrl+Alt+Left / Right
        NativeMethods.RegisterHotKey(_hwnd, 5, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT, 0x25);
        NativeMethods.RegisterHotKey(_hwnd, 6, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT, 0x27);
        // Ctrl+Alt+S
        NativeMethods.RegisterHotKey(_hwnd, 7, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT, 0x53);
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case NativeMethods.WM_HOTKEY:
            {
                var id = wParam.ToInt32();
                if (id >= 1 && id <= 4)
                {
                    _desktops.SwitchTo(id - 1);
                }
                else if (id == 5)
                {
                    _desktops.SwitchRelative(-1);
                }
                else if (id == 6)
                {
                    _desktops.SwitchRelative(1);
                }
                else if (id == 7)
                {
                    RequestToggleOverlay?.Invoke();
                }
                return IntPtr.Zero;
            }

            case NativeMethods.WM_TRAYICON:
            {
                if ((int)lParam == WM_RBUTTONUP)
                {
                    ShowTrayMenu();
                }
                else if ((int)lParam == NativeMethods.WM_LBUTTONDBLCLK)
                {
                    RequestSettings?.Invoke();
                }
                return IntPtr.Zero;
            }

            case NativeMethods.WM_COMMAND:
            {
                switch ((int)(wParam.ToInt64() & 0xFFFF))
                {
                    case 1: RequestSettings?.Invoke(); break;
                    case 2: RequestToggleOverlay?.Invoke(); break;
                    case 3: RequestExit?.Invoke(); break;
                }
                return IntPtr.Zero;
            }

            default:
                return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
        }
    }

    private void ShowTrayMenu()
    {
        var menu = NativeMethods.CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return;
        }
        NativeMethods.AppendMenuW(menu, NativeMethods.MF_STRING, new UIntPtr(1), "设置…");
        NativeMethods.AppendMenuW(menu, NativeMethods.MF_STRING, new UIntPtr(2), "显示/隐藏图标层");

        // “切换桌面”子菜单：列出当前所有虚拟桌面
        var desktopMenu = NativeMethods.CreatePopupMenu();
        if (desktopMenu != IntPtr.Zero)
        {
            var ids = _desktops.GetDesktopIds();
            var currentId = _desktops.CurrentKey;
            for (var i = 0; i < ids.Count; i++)
            {
                var flags = NativeMethods.MF_STRING |
                    (ids[i].ToString("N") == currentId ? NativeMethods.MF_CHECKED : 0);
                NativeMethods.AppendMenuW(desktopMenu, flags,
                    new UIntPtr((uint)(100 + i)), $"桌面 {i + 1}");
            }
            NativeMethods.AppendMenuW(menu, NativeMethods.MF_POPUP,
                new UIntPtr((ulong)desktopMenu), "切换桌面");
        }

        NativeMethods.AppendMenuW(menu, NativeMethods.MF_SEPARATOR, UIntPtr.Zero, null);
        NativeMethods.AppendMenuW(menu, NativeMethods.MF_STRING, new UIntPtr(3), "退出");

        NativeMethods.GetCursorPos(out var point);
        NativeMethods.SetForegroundWindow(_hwnd);
        var command = NativeMethods.TrackPopupMenu(
            menu,
            NativeMethods.TPM_RETURNCMD | NativeMethods.TPM_RIGHTBUTTON | NativeMethods.TPM_NONOTIFY,
            point.X, point.Y, 0, _hwnd, IntPtr.Zero);
        NativeMethods.DestroyMenu(menu);

        if (command != 0)
        {
            if (command >= 100)
            {
                _desktops.SwitchTo((int)(command - 100));
            }
            else
            {
                switch ((int)command)
                {
                    case 1: RequestSettings?.Invoke(); break;
                    case 2: RequestToggleOverlay?.Invoke(); break;
                    case 3: RequestExit?.Invoke(); break;
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        var data = new NativeMethods.NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1,
        };
        NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_DELETE, ref data);
        if (_customIcon != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_customIcon);
        }

        for (var id = 1; id <= 7; id++)
        {
            NativeMethods.UnregisterHotKey(_hwnd, id);
        }
        NativeMethods.DestroyWindow(_hwnd);
    }
}
