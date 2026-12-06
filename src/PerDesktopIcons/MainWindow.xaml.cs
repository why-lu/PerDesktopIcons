using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using PerDesktopIcons.Models;
using PerDesktopIcons.Native;
using PerDesktopIcons.Services;
using Windows.UI;
using WinRT.Interop;

namespace PerDesktopIcons;

/// <summary>
/// 设置窗口壳层：Win11 Mica 云母材质 + 自定义延伸标题栏 + 左侧 NavigationView + 主题/更新协调。
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly AppHost _host = App.Host;
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly DispatcherQueueTimer _statusTimer;
    private (bool Available, int Count, string Error)? _supportProbe;
    private uint _lastDpi;
    private bool _closed;

    public MainWindow()
    {
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        ConfigureWindowChrome(_hwnd);

        _statusTimer = DispatcherQueue.CreateTimer();
        _statusTimer.Interval = TimeSpan.FromSeconds(3.5);
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            if (_closed) return;
            StatusToastBorder.Visibility = Visibility.Collapsed;
            ActionStatusText.Text = string.Empty;
        };

        WallpaperView.Initialize(_hwnd);

        DesktopIconsView.StateRefreshRequested += LoadState;
        DesktopIconsView.StatusMessage += ShowStatus;
        DesktopIconsView.UndoRequested += () => _ = UndoRemoveAsync();

        IconLibraryView.StateRefreshRequested += LoadState;
        IconLibraryView.StatusMessage += ShowStatus;

        WallpaperView.StatusMessage += ShowStatus;

        SettingsView.ThemeChanged += ApplyTheme;
        SettingsView.CheckUpdateRequested += () => _ = _host.CheckUpdateAsync(silent: false);
        SettingsView.InstallUpdateRequested += () => _ = _host.InstallUpdateAsync();
        SettingsView.StatusMessage += ShowStatus;

        ApplyTheme(UiStateMath.NormalizeAppTheme(_host.Config.Current.AppTheme));
        LoadState();

        if (_host.Icons is not null)
        {
            _host.Icons.IconsChanged += OnIconsChanged;
        }
        _host.UpdateStateChanged += OnUpdateStateChanged;
        Closed += OnWindowClosed;

        if (_host.Icons?.IsOneDriveDesktop == true)
        {
            OneDriveWarningBar.IsOpen = true;
        }
        if (_host.Tray is { FailedHotkeys.Count: > 0 })
        {
            HotkeyWarningBar.Message = $"注册失败的热键：{string.Join("、", _host.Tray.FailedHotkeys)}";
            HotkeyWarningBar.IsOpen = true;
        }

        SyncUpdateUi();
        if (!_host.IsCheckingUpdate && !_host.IsInstallingUpdate && _host.AvailableUpdate is null)
        {
            _ = _host.CheckUpdateAsync(silent: true);
        }
    }

    private void ConfigureWindowChrome(IntPtr hwnd)
    {
        var dpi = NativeMethods.GetDpiForWindow(hwnd);
        _lastDpi = dpi;
        _appWindow.Resize(new Windows.Graphics.SizeInt32(
            UiStateMath.ScaleByDpi(1040, dpi),
            UiStateMath.ScaleByDpi(720, dpi)));
        UpdateMinWindowSize(dpi);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBarDragArea);

        var iconPath = Path.Combine(AppContext.BaseDirectory, "app-icon.ico");
        if (File.Exists(iconPath))
        {
            try
            {
                _appWindow.SetIcon(iconPath);
                TitleBarIcon.Source = new BitmapImage(new Uri(iconPath));
            }
            catch (Exception ex)
            {
                AppLogger.Info($"加载窗口图标失败：{ex.Message}");
            }
        }

        UpdateTitleBarInset();
        UpdateTitleBarButtonColors();
    }

    private void UpdateMinWindowSize(uint dpi)
    {
        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = UiStateMath.ScaleByDpi(860, dpi);
            presenter.PreferredMinimumHeight = UiStateMath.ScaleByDpi(620, dpi);
        }
    }

    private void RootGrid_Loaded(object sender, RoutedEventArgs e) => UpdateWindowDpiMetrics();

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateWindowDpiMetrics();

    private void UpdateWindowDpiMetrics()
    {
        if (_closed) return;
        var dpi = NativeMethods.GetDpiForWindow(_hwnd);
        if (dpi != _lastDpi)
        {
            _lastDpi = dpi;
            UpdateMinWindowSize(dpi);
        }
        UpdateTitleBarInset(dpi);
    }

    private void UpdateTitleBarInset(uint? dpiOverride = null)
    {
        if (_closed || !AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }
        var dpi = dpiOverride ?? NativeMethods.GetDpiForWindow(_hwnd);
        var insetDip = UiStateMath.ComputeTitleBarInsetDip(_appWindow.TitleBar.RightInset, dpi);
        TitleBarRightSpacer.Width = new GridLength(insetDip);
    }

    private void ApplyTheme(string theme)
    {
        if (_closed) return;
        var normalized = UiStateMath.NormalizeAppTheme(theme);
        RootGrid.RequestedTheme = normalized switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        UpdateTitleBarButtonColors();
    }

    private void RootGrid_ActualThemeChanged(FrameworkElement sender, object args)
    {
        if (_closed) return;
        UpdateTitleBarButtonColors();
    }

    private void UpdateTitleBarButtonColors()
    {
        if (_closed || !AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }
        var titleBar = _appWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        var isDark = RootGrid.ActualTheme == ElementTheme.Dark;
        if (isDark)
        {
            titleBar.ButtonForegroundColor = Colors.White;
            titleBar.ButtonHoverForegroundColor = Colors.White;
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(24, 255, 255, 255);
            titleBar.ButtonPressedForegroundColor = Colors.White;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(40, 255, 255, 255);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(140, 255, 255, 255);
        }
        else
        {
            titleBar.ButtonForegroundColor = Color.FromArgb(255, 24, 24, 24);
            titleBar.ButtonHoverForegroundColor = Colors.Black;
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(18, 0, 0, 0);
            titleBar.ButtonPressedForegroundColor = Colors.Black;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(32, 0, 0, 0);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(128, 0, 0, 0);
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs e)
    {
        _closed = true;
        _statusTimer.Stop();
        if (_host.Icons is not null)
        {
            _host.Icons.IconsChanged -= OnIconsChanged;
        }
        _host.UpdateStateChanged -= OnUpdateStateChanged;

        DesktopIconsView.OnHostClosed();
        IconLibraryView.OnHostClosed();
        WallpaperView.OnHostClosed();
        SettingsView.OnHostClosed();
    }

    private void OnIconsChanged()
    {
        if (_closed) return;
        DispatcherQueue.TryEnqueue(LoadState);
    }

    private void OnUpdateStateChanged()
    {
        if (_closed) return;
        DispatcherQueue.TryEnqueue(SyncUpdateUi);
    }

    /// <summary>供 AppHost 在重新打开设置窗口时强制刷新状态。</summary>
    public void RefreshFromHost() => LoadState();

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var tag = (args.SelectedItem as NavigationViewItem)?.Tag as string ?? "desktop";
        DesktopIconsView.Visibility = tag == "desktop" ? Visibility.Visible : Visibility.Collapsed;
        IconLibraryView.Visibility = tag == "library" ? Visibility.Visible : Visibility.Collapsed;
        WallpaperView.Visibility = tag == "wallpaper" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void NavigateToSettings()
    {
        NavView.SelectedItem = SettingsNavItem;
    }

    private void TitleUpdateButton_Click(object sender, RoutedEventArgs e) => NavigateToSettings();

    private void OpenHotkeySettingsButton_Click(object sender, RoutedEventArgs e) => NavigateToSettings();

    private void LoadState()
    {
        if (_closed) return;

        var build = DesktopService.OSBuild;
        var versionLabel = DesktopService.GetVersionLabel(build);
        // 探测成功才长期缓存；若因 Explorer 重启暂不可用，下次刷新时重新探测以自动自愈
        if (_supportProbe is not { Available: true })
        {
            _supportProbe = _host.Desktops.ProbeSupport();
        }
        var probe = _supportProbe.Value;

        var currentKey = _host.Desktops.CurrentKey;
        var desktopIds = _host.Desktops.GetDesktopIds();

        var desktopSummaries = UiStateMath.BuildDesktopSummaries(
            desktopIds,
            currentKey,
            k => _host.Icons?.GetIconCount(k) ?? 0);

        var currentDesktop = desktopSummaries.FirstOrDefault(d => d.IsCurrent);
        var desktopLabel = currentDesktop?.Name ?? "未知桌面";
        var displaySig = _host.Icons?.CurrentDisplaySignature ?? "default";

        TitleDesktopStatusText.Text = probe.Available
            ? $"{desktopLabel} · {displaySig}"
            : $"{desktopLabel} · 虚拟桌面受限";

        DesktopStatusOkDot.Visibility = probe.Available ? Visibility.Visible : Visibility.Collapsed;
        DesktopStatusErrorDot.Visibility = probe.Available ? Visibility.Collapsed : Visibility.Visible;

        if (probe.Available)
        {
            SupportErrorBar.IsOpen = false;
        }
        else
        {
            SupportErrorBar.Message = $"系统：{versionLabel}（Build {build}）| {probe.Error}。当前系统版本下分桌面功能受限。";
            SupportErrorBar.IsOpen = true;
        }

        DesktopIconsView.RefreshState(desktopSummaries, currentKey);
        IconLibraryView.RefreshState(desktopSummaries, currentKey);
        WallpaperView.RefreshState(currentKey, desktopLabel);
        SettingsView.RefreshState(displaySig, probe.Available, versionLabel, build, probe.Error);
    }

    private void ShowStatus(string message)
    {
        if (_closed || string.IsNullOrWhiteSpace(message))
        {
            return;
        }
        ActionStatusText.Text = message;
        StatusToastBorder.Visibility = Visibility.Visible;
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    private async void UndoAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_closed) return;
        // 焦点位于文本输入框（如搜索框）时放行给原生文字撤销，不劫持为撤销删除桌面图标
        if (RootGrid.XamlRoot is not null && FocusManager.GetFocusedElement(RootGrid.XamlRoot) is TextBox)
        {
            args.Handled = false;
            return;
        }
        args.Handled = true;
        await UndoRemoveAsync();
    }

    private async Task UndoRemoveAsync()
    {
        try
        {
            var ok = await _host.UndoRemoveAsync();
            if (_closed) return;
            DesktopIconsView.UpdateUndoEnabled(_host.Icons?.CanUndo ?? false);
            LoadState();
            if (ok)
            {
                ShowStatus("已撤销上一次删除");
            }
            else
            {
                AppLogger.Info("无操作可撤销");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"撤销删除异常：{ex.Message}");
        }
    }

    private void SyncUpdateUi()
    {
        if (_closed) return;
        var available = _host.AvailableUpdate;
        var hasUpdate = available is not null;
        SettingsUpdateBadge.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
        TitleUpdateButton.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
        if (hasUpdate)
        {
            TitleUpdateButtonText.Text = _host.IsInstallingUpdate
                ? $"正在更新 {_host.UpdateProgress}%"
                : $"新版本 v{available!.Version}";
        }
        SettingsView.ApplyUpdateState(
            available,
            _host.UpdateStatusText,
            _host.IsCheckingUpdate,
            _host.IsInstallingUpdate,
            _host.UpdateProgress);
    }
}
