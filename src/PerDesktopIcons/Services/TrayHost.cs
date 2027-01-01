using System.Runtime.InteropServices;
using PerDesktopIcons.Models;
using PerDesktopIcons.Native;

namespace PerDesktopIcons.Services;

/// <summary>
/// 隐藏 Win32 窗口：承载托盘图标、全局热键、单实例唤醒、Explorer 重启重建托盘与关机/注销归位。
/// WinUI 3 没有原生托盘/全局热键 API，因此走 Win32 互操作。
/// </summary>
public sealed class TrayHost : IDisposable
{
    public const string WindowClass = "PerDesktopIcons.Tray.Window";
    private const int WM_RBUTTONUP = 0x0205;
    private const uint IDI_APPLICATION = 32512;

    private readonly DesktopService _desktops;
    private readonly Func<bool>? _iconsVisibleProvider;
    private readonly NativeMethods.WndProc _wndProc;
    private static NativeMethods.WndProc? s_rootedProc;
    private readonly uint _taskbarCreatedMsg;
    private readonly uint _showSettingsMsg;

    private readonly object _trayLock = new();
    private IntPtr _hwnd;
    private IntPtr _customIcon = IntPtr.Zero;
    private volatile bool _disposed;
    private Timer? _trayRetryTimer;
    private int _trayRetryAttempts;
    private readonly object _hotkeyLock = new();
    private readonly Dictionary<string, HotkeyBinding> _bindings;
    private readonly Dictionary<string, string> _failedHotkeyLabels = new(StringComparer.OrdinalIgnoreCase);
    private bool _hotkeysSuspended;
    private int _desktopActionCount;
    private const int PrevHotkeyId = 1001;
    private const int NextHotkeyId = 1002;
    private const int ToggleHotkeyId = 1003;

    /// <summary>当前按桌面数量动态生成的全局热键槽位：桌面 1..N 使用 ID 1..N，其余动作使用固定高位 ID。</summary>
    private IEnumerable<(int Id, string ActionKey)> HotkeySlots()
    {
        for (var i = 1; i <= _desktopActionCount; i++)
        {
            yield return (i, $"desktop{i}");
        }
        yield return (PrevHotkeyId, "prev");
        yield return (NextHotkeyId, "next");
        yield return (ToggleHotkeyId, "toggle");
    }

    /// <summary>注册失败的全局热键标签（供设置窗口展示冲突提醒）。</summary>
    public IReadOnlyList<string> FailedHotkeys
    {
        get
        {
            lock (_hotkeyLock)
            {
                return _failedHotkeyLabels.Values.ToArray();
            }
        }
    }

    public event Action? HotkeysChanged;
    public event Action? RequestSettings;
    public event Action? RequestToggleOverlay;
    public event Action? RequestExit;
    public event Action<string>? RequestOpenDesktopFolder;

    public TrayHost(
        DesktopService desktops,
        IReadOnlyDictionary<string, HotkeyBinding>? customBindings = null,
        IReadOnlyDictionary<string, int>? legacyHotkeys = null,
        Func<bool>? iconsVisibleProvider = null,
        int desktopActionCount = HotkeyMath.DefaultDesktopActionCount)
    {
        _desktops = desktops;
        _iconsVisibleProvider = iconsVisibleProvider;
        _desktopActionCount = HotkeyMath.NormalizeDesktopActionCount(desktopActionCount);
        _bindings = HotkeyMath.ResolveBindings(customBindings, legacyHotkeys, _desktopActionCount);
        _wndProc = WndProc;
        s_rootedProc = _wndProc;
        _taskbarCreatedMsg = NativeMethods.RegisterWindowMessageW("TaskbarCreated");
        _showSettingsMsg = NativeMethods.RegisterWindowMessageW(App.ShowSettingsMessageName);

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

        // 本进程以管理员（High IL）运行，Explorer 为 Medium IL；必须显式放行 UIPI，
        // 否则开机自启时任务栏刚创建或 Explorer 重启后广播的 TaskbarCreated 会被系统丢弃。
        AllowMessageAcrossUipi(_taskbarCreatedMsg);
        AllowMessageAcrossUipi(_showSettingsMsg);

        if (!AddTrayIcon())
        {
            // 登录早期 Explorer 任务栏可能尚未就绪，最多延迟重试 10 次（30 秒），成功后自动停止
            lock (_trayLock)
            {
                if (!_disposed && _hwnd != IntPtr.Zero)
                {
                    _trayRetryTimer = new Timer(_ =>
                    {
                        if (_disposed) return;
                        if (AddTrayIcon())
                        {
                            return;
                        }
                        if (Interlocked.Increment(ref _trayRetryAttempts) >= 10)
                        {
                            lock (_trayLock)
                            {
                                _trayRetryTimer?.Dispose();
                                _trayRetryTimer = null;
                            }
                        }
                    }, null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
                }
            }
        }
        RegisterHotKeys();
    }

    private void AllowMessageAcrossUipi(uint message)
    {
        if (message == 0 || _hwnd == IntPtr.Zero)
        {
            return;
        }
        try
        {
            NativeMethods.ChangeWindowMessageFilterEx(_hwnd, message, NativeMethods.MSGFLT_ALLOW, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"放行窗口消息 0x{message:X} 失败：{ex.Message}");
        }
    }

    private bool AddTrayIcon()
    {
        lock (_trayLock)
        {
            if (_disposed || _hwnd == IntPtr.Zero)
            {
                return false;
            }
            // 优先加载 exe 旁的自定义图标（Release 发布时随包携带），失败则用系统默认
            if (_customIcon == IntPtr.Zero)
            {
                var iconPath = Path.Combine(AppContext.BaseDirectory, "app-icon.ico");
                if (File.Exists(iconPath))
                {
                    _customIcon = NativeMethods.LoadImageW(IntPtr.Zero, iconPath,
                        NativeMethods.IMAGE_ICON, 32, 32, NativeMethods.LR_LOADFROMFILE);
                }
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
                szTip = LocalizationService.T("Tray.Tooltip"),
            };
            var added = NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_ADD, ref data);
            if (added && _trayRetryTimer is not null)
            {
                _trayRetryTimer.Dispose();
                _trayRetryTimer = null;
            }
            return added;
        }
    }

    private void RegisterHotKeys()
    {
        lock (_hotkeyLock)
        {
            RegisterHotKeysLocked();
        }
    }

    /// <summary>在已持有 _hotkeyLock 的前提下注册全部全局热键并重建失败清单。</summary>
    private void RegisterHotKeysLocked()
    {
        _failedHotkeyLabels.Clear();
        foreach (var (id, actionKey) in HotkeySlots())
        {
            if (!_bindings.TryGetValue(actionKey, out var binding))
            {
                binding = HotkeyMath.CreateDefault(actionKey);
                _bindings[actionKey] = binding;
            }
            if (!NativeMethods.RegisterHotKey(_hwnd, id, (uint)binding.Modifiers, (uint)binding.VirtualKey))
            {
                var label = HotkeyMath.FormatBinding(binding);
                _failedHotkeyLabels[actionKey] = label;
                AppLogger.Warn($"全局热键 {label} 注册失败（可能已被其他软件占用）");
            }
        }
    }

    /// <summary>
    /// 录制新快捷键期间临时注销全部全局热键：否则用户在对话框里按下当前已注册的组合键时，
    /// 系统会直接触发对应动作（如切换桌面）而不会把按键送进录制框。
    /// </summary>
    public void SuspendHotKeys()
    {
        lock (_hotkeyLock)
        {
            if (_disposed || _hwnd == IntPtr.Zero || _hotkeysSuspended)
            {
                return;
            }
            UnregisterAllLocked();
            _hotkeysSuspended = true;
        }
    }

    /// <summary>注销全部可能的桌面与固定动作热键（含刚被移除的桌面槽位）。</summary>
    private void UnregisterAllLocked()
    {
        for (var id = 1; id <= HotkeyMath.MaxDesktopActionCount; id++)
        {
            NativeMethods.UnregisterHotKey(_hwnd, id);
        }
        NativeMethods.UnregisterHotKey(_hwnd, PrevHotkeyId);
        NativeMethods.UnregisterHotKey(_hwnd, NextHotkeyId);
        NativeMethods.UnregisterHotKey(_hwnd, ToggleHotkeyId);
    }

    /// <summary>
    /// 虚拟桌面新建或销毁后同步桌面切换热键动作：按最新桌面数量重建绑定并重新注册，
    /// 移除多余桌面的热键、为新桌面注册默认或用户自定义组合。
    /// </summary>
    public void SyncDesktopActions(
        int desktopCount,
        IReadOnlyDictionary<string, HotkeyBinding>? customBindings,
        IReadOnlyDictionary<string, int>? legacyHotkeys = null)
    {
        var normalized = HotkeyMath.NormalizeDesktopActionCount(desktopCount);
        var changed = false;
        lock (_hotkeyLock)
        {
            if (_disposed || _hwnd == IntPtr.Zero)
            {
                return;
            }
            if (normalized == _desktopActionCount && customBindings is null && legacyHotkeys is null)
            {
                return;
            }
            var before = SnapshotFailuresLocked();
            _desktopActionCount = normalized;
            _bindings.Clear();
            foreach (var (key, binding) in HotkeyMath.ResolveBindings(customBindings, legacyHotkeys, normalized))
            {
                _bindings[key] = binding;
            }
            if (!_hotkeysSuspended)
            {
                UnregisterAllLocked();
                RegisterHotKeysLocked();
            }
            changed = !string.Equals(before, SnapshotFailuresLocked(), StringComparison.Ordinal);
        }
        if (changed)
        {
            HotkeysChanged?.Invoke();
        }
    }

    /// <summary>录制结束后按当前绑定统一重新注册全部全局热键，并刷新失败清单。</summary>
    public void ResumeHotKeys()
    {
        var changed = false;
        lock (_hotkeyLock)
        {
            if (_disposed || _hwnd == IntPtr.Zero || !_hotkeysSuspended)
            {
                return;
            }
            _hotkeysSuspended = false;
            var before = SnapshotFailuresLocked();
            RegisterHotKeysLocked();
            changed = !string.Equals(before, SnapshotFailuresLocked(), StringComparison.Ordinal);
        }
        if (changed)
        {
            HotkeysChanged?.Invoke();
        }
    }

    private string SnapshotFailuresLocked()
    {
        if (_failedHotkeyLabels.Count == 0)
        {
            return string.Empty;
        }
        var parts = new List<string>(_failedHotkeyLabels.Count);
        foreach (var (key, label) in _failedHotkeyLabels.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            parts.Add(key + "=" + label);
        }
        return string.Join("|", parts);
    }

    /// <summary>
    /// 尝试把指定动作的全局快捷键改为新组合并立即生效（须在托盘窗口所属 UI 线程调用）。
    /// 注册失败时自动恢复原快捷键；成功更新绑定后触发 HotkeysChanged。
    /// </summary>
    public bool TryChangeHotkey(string actionKey, HotkeyBinding binding, out string failureReason)
    {
        failureReason = string.Empty;
        var normalized = HotkeyMath.Normalize(binding);
        if (normalized is null || !HotkeyMath.IsAcceptableGlobalBinding(normalized))
        {
            failureReason = "invalid";
            return false;
        }

        var slotId = -1;
        var slotActionKey = string.Empty;
        foreach (var slot in HotkeySlots())
        {
            if (string.Equals(slot.ActionKey, actionKey, StringComparison.OrdinalIgnoreCase))
            {
                slotId = slot.Id;
                slotActionKey = slot.ActionKey;
                break;
            }
        }
        if (slotId < 0)
        {
            failureReason = "unknown-action";
            return false;
        }

        var changed = false;
        lock (_hotkeyLock)
        {
            if (_disposed || _hwnd == IntPtr.Zero)
            {
                failureReason = "unavailable";
                return false;
            }
            if (!_bindings.TryGetValue(slotActionKey, out var previous))
            {
                previous = HotkeyMath.CreateDefault(slotActionKey);
                _bindings[slotActionKey] = previous;
            }
            if (_hotkeysSuspended)
            {
                // 录制对话框打开期间全部热键已临时注销：这里只做一次可用性探测并立即注销，
                // 绑定的正式注册统一交给对话框关闭后的 ResumeHotKeys，避免出现半注册状态。
                if (!NativeMethods.RegisterHotKey(_hwnd, slotId, (uint)normalized.Modifiers, (uint)normalized.VirtualKey))
                {
                    failureReason = "occupied";
                    return false;
                }
                NativeMethods.UnregisterHotKey(_hwnd, slotId);
                if (!HotkeyMath.AreEqual(previous, normalized))
                {
                    _bindings[slotActionKey] = normalized;
                    changed = true;
                }
                _failedHotkeyLabels.Remove(slotActionKey);
            }
            else if (HotkeyMath.AreEqual(previous, normalized) && !_failedHotkeyLabels.ContainsKey(slotActionKey))
            {
                // 已在使用该组合且注册正常：视为成功，无需重新注册
                return true;
            }
            else if (HotkeyMath.AreEqual(previous, normalized))
            {
                // 之前因被占用注册失败：再次尝试自愈
                if (NativeMethods.RegisterHotKey(_hwnd, slotId, (uint)normalized.Modifiers, (uint)normalized.VirtualKey))
                {
                    _failedHotkeyLabels.Remove(slotActionKey);
                    changed = true;
                }
                else
                {
                    failureReason = "occupied";
                }
            }
            else
            {
                NativeMethods.UnregisterHotKey(_hwnd, slotId);
                if (NativeMethods.RegisterHotKey(_hwnd, slotId, (uint)normalized.Modifiers, (uint)normalized.VirtualKey))
                {
                    _bindings[slotActionKey] = normalized;
                    _failedHotkeyLabels.Remove(slotActionKey);
                    changed = true;
                }
                else
                {
                    // 回滚为原快捷键，避免该动作失效
                    if (NativeMethods.RegisterHotKey(_hwnd, slotId, (uint)previous.Modifiers, (uint)previous.VirtualKey))
                    {
                        _failedHotkeyLabels.Remove(slotActionKey);
                    }
                    else
                    {
                        _failedHotkeyLabels[slotActionKey] = HotkeyMath.FormatBinding(previous);
                    }
                    failureReason = "occupied";
                    AppLogger.Warn(
                        $"全局热键 {HotkeyMath.FormatBinding(normalized)} 注册失败（可能已被其他软件占用），已保留原快捷键 {HotkeyMath.FormatBinding(previous)}");
                }
            }
        }
        if (changed)
        {
            HotkeysChanged?.Invoke();
            return true;
        }
        return failureReason.Length == 0;
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        // 原生窗口过程回调中抛出的托管异常无法被 WinUI 的 UnhandledException 捕获，
        // 会直接终止进程；这里统一兜底记录并回退默认窗口过程。
        try
        {
            return WndProcCore(hWnd, msg, wParam, lParam);
        }
        catch (Exception ex)
        {
            try { AppLogger.Error($"托盘窗口消息处理异常 msg=0x{msg:X}：{ex.Message}"); } catch { }
            try { return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam); } catch { return IntPtr.Zero; }
        }
    }

    private IntPtr WndProcCore(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        // Explorer 重启后会广播 TaskbarCreated，收到后自动重建托盘图标避免“图标失踪”
        if (_taskbarCreatedMsg != 0 && msg == _taskbarCreatedMsg)
        {
            AppLogger.Info("检测到任务栏重建（TaskbarCreated），正在恢复托盘图标");
            AddTrayIcon();
            return IntPtr.Zero;
        }

        // 单实例保护：第二个进程启动时发来唤醒消息，打开设置窗口
        if (_showSettingsMsg != 0 && msg == _showSettingsMsg)
        {
            RequestSettings?.Invoke();
            return IntPtr.Zero;
        }

        switch (msg)
        {
            case NativeMethods.WM_QUERYENDSESSION:
                return new IntPtr(1);

            case NativeMethods.WM_ENDSESSION:
                if (wParam != IntPtr.Zero)
                {
                    AppLogger.Info("收到系统关机/注销通知（WM_ENDSESSION），执行桌面图标归位退出");
                    RequestExit?.Invoke();
                }
                return IntPtr.Zero;

            case NativeMethods.WM_HOTKEY:
            {
                var id = wParam.ToInt32();
                if (id >= 1 && id <= _desktopActionCount)
                {
                    _desktops.SwitchTo(id - 1);
                }
                else if (id == PrevHotkeyId)
                {
                    _desktops.SwitchRelative(-1);
                }
                else if (id == NextHotkeyId)
                {
                    _desktops.SwitchRelative(1);
                }
                else if (id == ToggleHotkeyId)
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
        NativeMethods.AppendMenuW(menu, NativeMethods.MF_STRING, new UIntPtr(1), LocalizationService.T("Tray.Settings"));
        var iconsVisible = _iconsVisibleProvider?.Invoke() ?? true;
        NativeMethods.AppendMenuW(menu,
            NativeMethods.MF_STRING | (iconsVisible ? NativeMethods.MF_CHECKED : 0),
            new UIntPtr(2), LocalizationService.T("Tray.ToggleIcons"));
        var desktopIds = _desktops.GetDesktopIds();

        // “切换桌面”子菜单：列出当前所有虚拟桌面
        var desktopMenu = NativeMethods.CreatePopupMenu();
        if (desktopMenu != IntPtr.Zero)
        {
            var currentId = _desktops.CurrentKey;
            for (var i = 0; i < desktopIds.Count; i++)
            {
                var flags = NativeMethods.MF_STRING |
                    (string.Equals(desktopIds[i].ToString("N"), currentId, StringComparison.OrdinalIgnoreCase)
                        ? NativeMethods.MF_CHECKED
                        : 0);
                NativeMethods.AppendMenuW(desktopMenu, flags,
                    new UIntPtr((uint)(100 + i)), LocalizationService.Format("Common.DesktopIndex", i + 1));
            }
            NativeMethods.AppendMenuW(menu, NativeMethods.MF_POPUP,
                new UIntPtr((ulong)desktopMenu), LocalizationService.T("Tray.SwitchDesktop"));
        }

        var folderMenu = NativeMethods.CreatePopupMenu();
        if (folderMenu != IntPtr.Zero)
        {
            for (var i = 0; i < desktopIds.Count; i++)
            {
                NativeMethods.AppendMenuW(folderMenu, NativeMethods.MF_STRING,
                    new UIntPtr((uint)(10000 + i)), LocalizationService.Format("Common.DesktopIndex", i + 1));
            }
            NativeMethods.AppendMenuW(menu, NativeMethods.MF_POPUP,
                new UIntPtr((ulong)folderMenu), LocalizationService.T("Tray.OpenFolders"));
        }

        NativeMethods.AppendMenuW(menu, NativeMethods.MF_SEPARATOR, UIntPtr.Zero, null);
        NativeMethods.AppendMenuW(menu, NativeMethods.MF_STRING, new UIntPtr(3), LocalizationService.T("Tray.Exit"));

        NativeMethods.GetCursorPos(out var point);
        NativeMethods.SetForegroundWindow(_hwnd);
        var command = NativeMethods.TrackPopupMenu(
            menu,
            NativeMethods.TPM_RETURNCMD | NativeMethods.TPM_RIGHTBUTTON | NativeMethods.TPM_NONOTIFY,
            point.X, point.Y, 0, _hwnd, IntPtr.Zero);
        NativeMethods.DestroyMenu(menu);
        // 标准托盘菜单收尾：投递空消息让前台窗口归位，避免下一次右键菜单无法弹出。
        try { NativeMethods.PostMessageW(_hwnd, 0, IntPtr.Zero, IntPtr.Zero); } catch { }

        if (command != 0)
        {
            if (command >= 10000)
            {
                var index = (int)command - 10000;
                if (index >= 0 && index < desktopIds.Count) RequestOpenDesktopFolder?.Invoke(desktopIds[index].ToString("N"));
            }
            else if (command >= 100)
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

    /// <summary>语言切换后刷新托盘图标悬停提示文本。</summary>
    public void RefreshTooltip()
    {
        lock (_trayLock)
        {
            if (_disposed || _hwnd == IntPtr.Zero)
            {
                return;
            }
            try
            {
                var data = new NativeMethods.NOTIFYICONDATAW
                {
                    cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
                    hWnd = _hwnd,
                    uID = 1,
                    uFlags = NativeMethods.NIF_TIP,
                    szTip = LocalizationService.T("Tray.Tooltip"),
                };
                NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_MODIFY, ref data);
            }
            catch (Exception ex)
            {
                AppLogger.Info($"刷新托盘提示失败：{ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        lock (_trayLock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _trayRetryTimer?.Dispose();
            _trayRetryTimer = null;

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
                _customIcon = IntPtr.Zero;
            }

            // 与 FailedHotkeys / RegisterHotKeysLocked 共用 _hotkeyLock：避免枚举失败清单时与销毁并发修改字典
            lock (_hotkeyLock)
            {
                UnregisterAllLocked();
                _failedHotkeyLabels.Clear();
            }
            NativeMethods.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }
}
