using System.Runtime.InteropServices;
using System.Text;
using PerDesktopIcons.Models;
using PerDesktopIcons.Native;

namespace PerDesktopIcons.Services;

/// <summary>
/// Win32 分层窗口实现的桌面图标覆盖层。
/// 空白处鼠标穿透，图标本身可点击/拖动；位置按虚拟屏幕坐标保存。
/// </summary>
public sealed class DesktopOverlay : IDisposable
{
    private const string WindowClass = "PerDesktopIcons.Overlay.Window";
    private const int AddTileIndex = -2;

    private readonly ConfigService _config;
    private readonly DesktopService _desktops;
    private readonly NativeMethods.WndProc _wndProc;
    private static NativeMethods.WndProc? s_rootedProc;

    private IntPtr _hwnd;
    private IntPtr _dcScreen;
    private IntPtr _dcMem;
    private IntPtr _bitmap;
    private IntPtr _oldBitmap;
    private IntPtr _bits;
    private int _width;
    private int _height;
    private int _virtualX;
    private int _virtualY;

    private List<DesktopIcon> _icons = new();
    private string _desktopKey = string.Empty;

    private int _dragIndex = -1;
    private bool _dragMoved;
    private int _dragStartX;
    private int _dragStartY;
    private double _dragOriginX;
    private double _dragOriginY;

    public event Action? RequestAddIcon;
    public event Action? RequestSettings;
    public event Action? VisibilityChanged;

    public bool IsVisible { get; private set; } = true;

    public DesktopOverlay(ConfigService config, DesktopService desktops)
    {
        _config = config;
        _desktops = desktops;
        _wndProc = WndProc;
        s_rootedProc = _wndProc; // 防止委托被 GC 回收

        _virtualX = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        _virtualY = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        _width = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        _height = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
        if (_width <= 0 || _height <= 0)
        {
            _width = 1920;
            _height = 1080;
        }

        RegisterWindowClass();
        _hwnd = NativeMethods.CreateWindowExW(
            NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE,
            WindowClass,
            "PerDesktopIcons Overlay",
            NativeMethods.WS_POPUP | NativeMethods.WS_VISIBLE,
            _virtualX, _virtualY, _width, _height,
            IntPtr.Zero, IntPtr.Zero, NativeMethods.GetModuleHandleW(null), IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            throw new InvalidOperationException("创建图标覆盖层窗口失败。");
        }

        NativeMethods.DragAcceptFiles(_hwnd, true);
        _dcScreen = NativeMethods.CreateCompatibleDC(IntPtr.Zero);
        _dcMem = NativeMethods.CreateCompatibleDC(_dcScreen);
        CreateDib(_width, _height);

        _desktops.CurrentChanged += OnDesktopChanged;
        ApplyCurrentDesktop();
    }

    private void RegisterWindowClass()
    {
        var wc = new NativeMethods.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = NativeMethods.GetModuleHandleW(null),
            lpszClassName = WindowClass,
        };
        NativeMethods.RegisterClassExW(ref wc);
    }

    private unsafe void CreateDib(int width, int height)
    {
        if (_bitmap != IntPtr.Zero)
        {
            NativeMethods.SelectObject(_dcMem, _oldBitmap);
            NativeMethods.DeleteObject(_bitmap);
        }

        var bi = new NativeMethods.BITMAPINFO
        {
            bmiHeader = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = height,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0, // BI_RGB
            },
        };

        _bitmap = NativeMethods.CreateDIBSection(_dcMem, ref bi, 0, out _bits, IntPtr.Zero, 0);
        _oldBitmap = NativeMethods.SelectObject(_dcMem, _bitmap);
    }

    private void OnDesktopChanged(object? sender, EventArgs e)
    {
        ApplyCurrentDesktop();
    }

    /// <summary>切换到当前桌面：更新图标集合并把覆盖层窗口移到该桌面。</summary>
    public void ApplyCurrentDesktop()
    {
        _desktopKey = _desktops.CurrentKey;
        _icons = _config.GetIcons(_desktopKey);
        _desktops.MoveWindowToCurrentDesktop(_hwnd);
        Render();
    }

    /// <summary>配置被外部修改后刷新显示。</summary>
    public void Refresh()
    {
        _icons = _config.GetIcons(_desktopKey);
        Render();
    }

    public void SetVisible(bool visible)
    {
        IsVisible = visible;
        _config.Current.ShowOverlay = visible;
        _config.Save();
        NativeMethods.ShowWindow(_hwnd, visible ? 1 : 0);
        VisibilityChanged?.Invoke();
        if (visible)
        {
            Render();
        }
    }

    private unsafe void Render()
    {
        if (_hwnd == IntPtr.Zero || _bits == IntPtr.Zero || !IsVisible)
        {
            return;
        }

        // 清空为全透明
        new Span<byte>((void*)_bits, _width * _height * 4).Clear();

        var iconSize = Math.Clamp(_config.Current.IconSize, 32, 96);
        var cell = iconSize + 32;

        // 常驻“添加”磁贴
        DrawAddTile(24, 24, iconSize);

        foreach (var icon in _icons)
        {
            var x = (int)Math.Round(icon.X) - _virtualX;
            var y = (int)Math.Round(icon.Y) - _virtualY;
            if (x < -cell || y < -cell || x > _width || y > _height)
            {
                continue;
            }

            DrawIconCell(x, y, iconSize, icon);
        }

        var pptDst = new NativeMethods.POINT(_virtualX, _virtualY);
        var psize = new NativeMethods.SIZE(_width, _height);
        var pptSrc = new NativeMethods.POINT(0, 0);
        var blend = new NativeMethods.BLENDFUNCTION
        {
            BlendOp = NativeMethods.AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = 255,
            AlphaFormat = NativeMethods.AC_SRC_ALPHA,
        };

        NativeMethods.UpdateLayeredWindow(
            _hwnd, IntPtr.Zero, ref pptDst, ref psize,
            _dcMem, ref pptSrc, 0, ref blend, NativeMethods.ULW_ALPHA);
    }

    private unsafe void DrawIconCell(int x, int y, int iconSize, DesktopIcon icon)
    {
        // 半透明深灰底，保证该区域不被鼠标穿透
        FillRectAlpha(x, y, iconSize + 16, iconSize + 34, 30, 20, 20, 20);

        var shfi = new NativeMethods.SHFILEINFOW();
        var flags = NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON;
        var result = NativeMethods.SHGetFileInfoW(
            icon.Path, 0, ref shfi, (uint)Marshal.SizeOf<NativeMethods.SHFILEINFOW>(), flags);

        if (result != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
        {
            NativeMethods.DrawIconEx(_dcMem, x + 8, y + 4, shfi.hIcon, iconSize, iconSize, 0, IntPtr.Zero, NativeMethods.DI_NORMAL);
            NativeMethods.DestroyIcon(shfi.hIcon);
        }
        else
        {
            FillRectAlpha(x + 8, y + 4, iconSize, iconSize, 180, 90, 90, 90);
        }

        var text = string.IsNullOrWhiteSpace(icon.DisplayName)
            ? Path.GetFileNameWithoutExtension(icon.Path)
            : icon.DisplayName;
        DrawLabel(text, x + 4, y + iconSize + 6, iconSize + 8);
    }

    private unsafe void DrawAddTile(int x, int y, int iconSize)
    {
        FillRectAlpha(x, y, iconSize + 16, iconSize + 34, 42, 40, 90, 160);
        var font = NativeMethods.CreateFontW(20, 0, 0, 0, 600, 0, 0, 0, 0, 0, 0, 0, 0, "Segoe UI");
        var oldFont = NativeMethods.SelectObject(_dcMem, font);

        var rect = new NativeMethods.RECT
        {
            Left = x + 4,
            Top = y + iconSize + 6,
            Right = x + iconSize + 12,
            Bottom = y + iconSize + 30,
        };
        NativeMethods.SetBkMode(_dcMem, 0 /* TRANSPARENT */);
        NativeMethods.SetTextColor(_dcMem, 0x00FFFFFF);
        NativeMethods.DrawTextW(_dcMem, "＋ 添加", -1, ref rect, NativeMethods.DT_CENTER | NativeMethods.DT_NOCLIP);

        NativeMethods.SelectObject(_dcMem, oldFont);
        NativeMethods.DeleteObject(font);
    }

    private unsafe void FillRectAlpha(int x, int y, int width, int height, byte a, byte r, byte g, byte b)
    {
        var stride = _width * 4;
        var maxX = Math.Min(_width, x + width);
        var maxY = Math.Min(_height, y + height);
        for (var py = Math.Max(0, y); py < maxY; py++)
        {
            var start = (py * stride + Math.Max(0, x) * 4) * 1;
            var span = new Span<byte>((byte*)_bits + start, (maxX - Math.Max(0, x)) * 4);
            for (var i = 0; i < span.Length; i += 4)
            {
                span[i] = b;     // B
                span[i + 1] = g; // G
                span[i + 2] = r; // R
                span[i + 3] = a; // A
            }
        }
    }

    private void DrawLabel(string text, int x, int y, int width)
    {
        var font = NativeMethods.CreateFontW(16, 0, 0, 0, 500, 0, 0, 0, 0, 0, 0, 0, 0, "Segoe UI");
        var oldFont = NativeMethods.SelectObject(_dcMem, font);
        NativeMethods.SetBkMode(_dcMem, 0 /* TRANSPARENT */);

        var rect = new NativeMethods.RECT
        {
            Left = x,
            Top = y,
            Right = x + width,
            Bottom = y + 30,
        };

        NativeMethods.SetTextColor(_dcMem, 0x00000000);
        NativeMethods.DrawTextW(_dcMem, text, -1, ref rect, NativeMethods.DT_CENTER | NativeMethods.DT_WORDBREAK);
        rect.Left--;
        rect.Top--;
        rect.Right--;
        rect.Bottom--;
        NativeMethods.SetTextColor(_dcMem, 0x00FFFFFF);
        NativeMethods.DrawTextW(_dcMem, text, -1, ref rect, NativeMethods.DT_CENTER | NativeMethods.DT_WORDBREAK);

        NativeMethods.SelectObject(_dcMem, oldFont);
        NativeMethods.DeleteObject(font);
    }

    private int HitTest(int screenX, int screenY)
    {
        var iconSize = Math.Clamp(_config.Current.IconSize, 32, 96);
        var addRect = new NativeMethods.RECT
        {
            Left = _virtualX + 24,
            Top = _virtualY + 24,
            Right = _virtualX + 24 + iconSize + 16,
            Bottom = _virtualY + 24 + iconSize + 34,
        };
        if (PointInRect(screenX, screenY, addRect))
        {
            return AddTileIndex;
        }

        for (var i = 0; i < _icons.Count; i++)
        {
            var icon = _icons[i];
            var rect = new NativeMethods.RECT
            {
                Left = (int)icon.X,
                Top = (int)icon.Y,
                Right = (int)icon.X + iconSize + 16,
                Bottom = (int)icon.Y + iconSize + 34,
            };
            if (PointInRect(screenX, screenY, rect))
            {
                return i;
            }
        }
        return -1;
    }

    private static bool PointInRect(int x, int y, NativeMethods.RECT rect) =>
        x >= rect.Left && x <= rect.Right && y >= rect.Top && y <= rect.Bottom;

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case NativeMethods.WM_NCHITTEST:
            {
                var x = (int)(short)(lParam.ToInt64() & 0xFFFF);
                var y = (int)(short)((lParam.ToInt64() >> 16) & 0xFFFF);
                return HitTest(x, y) >= 0
                    ? new IntPtr(NativeMethods.HTCLIENT)
                    : new IntPtr(NativeMethods.HTTRANSPARENT);
            }

            case NativeMethods.WM_MOUSEACTIVATE:
                return new IntPtr(NativeMethods.MA_NOACTIVATE);

            case NativeMethods.WM_LBUTTONDOWN:
            {
                var x = (int)(short)(lParam.ToInt64() & 0xFFFF);
                var y = (int)(short)((lParam.ToInt64() >> 16) & 0xFFFF);
                var index = HitTest(x, y);
                if (index >= -1)
                {
                    _dragIndex = index;
                    _dragMoved = false;
                    _dragStartX = x;
                    _dragStartY = y;
                    if (index >= 0 && index < _icons.Count)
                    {
                        _dragOriginX = _icons[index].X;
                        _dragOriginY = _icons[index].Y;
                    }
                    NativeMethods.SetCapture(hWnd);
                }
                return IntPtr.Zero;
            }

            case NativeMethods.WM_MOUSEMOVE:
            {
                if (_dragIndex < 0)
                {
                    return IntPtr.Zero;
                }
                var x = (int)(short)(lParam.ToInt64() & 0xFFFF);
                var y = (int)(short)((lParam.ToInt64() >> 16) & 0xFFFF);
                var dx = x - _dragStartX;
                var dy = y - _dragStartY;
                if (!_dragMoved && Math.Abs(dx) + Math.Abs(dy) > 3 && _dragIndex >= 0 && _dragIndex < _icons.Count)
                {
                    _dragMoved = true;
                }
                if (_dragMoved && _dragIndex >= 0 && _dragIndex < _icons.Count)
                {
                    var icon = _icons[_dragIndex];
                    icon.X = _dragOriginX + dx;
                    icon.Y = _dragOriginY + dy;
                    Render();
                }
                return IntPtr.Zero;
            }

            case NativeMethods.WM_LBUTTONUP:
            {
                if (_dragIndex >= 0 && _dragMoved && _dragIndex < _icons.Count)
                {
                    var icon = _icons[_dragIndex];
                    if (_config.Current.SnapToGrid)
                    {
                        icon.X = Math.Round(icon.X / 96.0) * 96;
                        icon.Y = Math.Round(icon.Y / 112.0) * 112;
                    }
                    _config.Save();
                }
                else if (_dragIndex == AddTileIndex && !_dragMoved)
                {
                    RequestAddIcon?.Invoke();
                }
                else if (_dragIndex >= 0 && !_dragMoved)
                {
                    Launch(_icons[_dragIndex]);
                }

                NativeMethods.ReleaseCapture();
                _dragIndex = -1;
                _dragMoved = false;
                return IntPtr.Zero;
            }

            case NativeMethods.WM_LBUTTONDBLCLK:
            {
                var x = (int)(short)(lParam.ToInt64() & 0xFFFF);
                var y = (int)(short)((lParam.ToInt64() >> 16) & 0xFFFF);
                var index = HitTest(x, y);
                if (index >= 0 && index < _icons.Count)
                {
                    Launch(_icons[index]);
                }
                return IntPtr.Zero;
            }

            case NativeMethods.WM_RBUTTONDOWN:
            {
                var x = (int)(short)(lParam.ToInt64() & 0xFFFF);
                var y = (int)(short)((lParam.ToInt64() >> 16) & 0xFFFF);
                var index = HitTest(x, y);
                ShowContextMenu(index, x, y);
                return IntPtr.Zero;
            }

            case NativeMethods.WM_DROPFILES:
            {
                HandleDrop(wParam);
                return IntPtr.Zero;
            }

            case NativeMethods.WM_COMMAND:
            {
                var command = (wParam.ToInt64() & 0xFFFF);
                HandleCommand((int)command);
                return IntPtr.Zero;
            }

            default:
                return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
        }
    }

    private void ShowContextMenu(int index, int x, int y)
    {
        var menu = NativeMethods.CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.AppendMenuW(menu, NativeMethods.MF_STRING, new UIntPtr(1), "添加图标…");
        if (index >= 0 && index < _icons.Count)
        {
            NativeMethods.AppendMenuW(menu, NativeMethods.MF_STRING, new UIntPtr(2), "打开");
            NativeMethods.AppendMenuW(menu, NativeMethods.MF_STRING, new UIntPtr(3), "打开文件位置");
            NativeMethods.AppendMenuW(menu, NativeMethods.MF_SEPARATOR, UIntPtr.Zero, null);
            NativeMethods.AppendMenuW(menu, NativeMethods.MF_STRING, new UIntPtr(4), "删除图标");
        }
        NativeMethods.AppendMenuW(menu, NativeMethods.MF_STRING, new UIntPtr(5),
            _config.Current.SnapToGrid ? "关闭网格吸附" : "开启网格吸附");
        NativeMethods.AppendMenuW(menu, NativeMethods.MF_STRING, new UIntPtr(6), IsVisible ? "隐藏图标层" : "显示图标层");
        NativeMethods.AppendMenuW(menu, NativeMethods.MF_STRING, new UIntPtr(7), "设置…");

        var command = NativeMethods.TrackPopupMenu(
            menu,
            NativeMethods.TPM_RETURNCMD | NativeMethods.TPM_RIGHTBUTTON | NativeMethods.TPM_NONOTIFY,
            x, y, 0, _hwnd, IntPtr.Zero);
        NativeMethods.DestroyMenu(menu);

        if (command != 0)
        {
            HandleCommand((int)command, index);
        }
    }

    private void HandleCommand(int command, int index = -2)
    {
        switch (command)
        {
            case 1:
                RequestAddIcon?.Invoke();
                break;
            case 2:
                if (index >= 0 && index < _icons.Count)
                {
                    Launch(_icons[index]);
                }
                break;
            case 3:
                if (index >= 0 && index < _icons.Count)
                {
                    var file = _icons[index].Path;
                    var dir = File.Exists(file) ? Path.GetDirectoryName(file) : null;
                    NativeMethods.ShellExecuteW(_hwnd, "open", "explorer.exe",
                        string.IsNullOrEmpty(dir) ? null : $"/select,\"{file}\"", null, NativeMethods.SW_SHOWNORMAL);
                }
                break;
            case 4:
                if (index >= 0 && index < _icons.Count)
                {
                    _icons.RemoveAt(index);
                    _config.Save();
                    Render();
                }
                break;
            case 5:
                _config.Current.SnapToGrid = !_config.Current.SnapToGrid;
                _config.Save();
                break;
            case 6:
                SetVisible(!IsVisible);
                break;
            case 7:
                RequestSettings?.Invoke();
                break;
        }
    }

    private void HandleDrop(IntPtr hDrop)
    {
        var count = NativeMethods.DragQueryFileW(hDrop, 0xFFFFFFFF, null, 0);
        var added = false;
        for (uint i = 0; i < count; i++)
        {
            var sb = new StringBuilder(1024);
            NativeMethods.DragQueryFileW(hDrop, i, sb, (uint)sb.Capacity);
            var path = sb.ToString();
            if (string.IsNullOrWhiteSpace(path) || (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                                                     && !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            _icons.Add(new DesktopIcon
            {
                Path = path,
                DisplayName = Path.GetFileNameWithoutExtension(path),
                X = 120 + (_icons.Count % 6) * 96,
                Y = 40 + (_icons.Count / 6) * 112,
            });
            added = true;
        }
        NativeMethods.DragFinish(hDrop);
        if (added)
        {
            _config.Save();
            Render();
        }
    }

    private static void Launch(DesktopIcon icon)
    {
        if (string.IsNullOrWhiteSpace(icon.Path) || !File.Exists(icon.Path))
        {
            return;
        }
        NativeMethods.ShellExecuteW(IntPtr.Zero, "open", icon.Path, null, null, NativeMethods.SW_SHOWNORMAL);
    }

    public void Dispose()
    {
        _desktops.CurrentChanged -= OnDesktopChanged;
        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.DestroyWindow(_hwnd);
        }
        if (_bitmap != IntPtr.Zero)
        {
            NativeMethods.SelectObject(_dcMem, _oldBitmap);
            NativeMethods.DeleteObject(_bitmap);
        }
        if (_dcMem != IntPtr.Zero)
        {
            NativeMethods.DeleteDC(_dcMem);
        }
        if (_dcScreen != IntPtr.Zero)
        {
            NativeMethods.DeleteDC(_dcScreen);
        }
    }
}
