using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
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
    private UpdateInfo? _availableUpdate;
    private string _updateStatusText = string.Empty;
    private bool _checkingUpdate;
    private bool _installingUpdate;
    private int _updateProgress;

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
        SettingsView.CheckUpdateRequested += () => _ = CheckUpdateAsync(silent: false);
        SettingsView.InstallUpdateRequested += () => _ = InstallUpdateAsync();
        SettingsView.StatusMessage += ShowStatus;

        ApplyTheme(UiStateMath.NormalizeAppTheme(_host.Config.Current.AppTheme));
        LoadState();

        if (_host.Icons is not null)
        {
            _host.Icons.IconsChanged += OnIconsChanged;
        }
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
        _ = CheckUpdateAsync(silent: true);
    }

    private void ConfigureWindowChrome(IntPtr hwnd)
    {
        var dpi = NativeMethods.GetDpiForWindow(hwnd);
        _appWindow.Resize(new Windows.Graphics.SizeInt32(
            UiStateMath.ScaleByDpi(1040, dpi),
            UiStateMath.ScaleByDpi(720, dpi)));
        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = UiStateMath.ScaleByDpi(860, dpi);
            presenter.PreferredMinimumHeight = UiStateMath.ScaleByDpi(620, dpi);
        }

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

    private void RootGrid_Loaded(object sender, RoutedEventArgs e) => UpdateTitleBarInset();

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateTitleBarInset();

    private void UpdateTitleBarInset()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }
        var dpi = NativeMethods.GetDpiForWindow(_hwnd);
        var insetDip = UiStateMath.ComputeTitleBarInsetDip(_appWindow.TitleBar.RightInset, dpi);
        TitleBarRightSpacer.Width = new GridLength(insetDip);
    }

    private void ApplyTheme(string theme)
    {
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
        UpdateTitleBarButtonColors();
    }

    private void UpdateTitleBarButtonColors()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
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
        if (_host.Icons is not null)
        {
            _host.Icons.IconsChanged -= OnIconsChanged;
        }
    }

    private void OnIconsChanged() => DispatcherQueue.TryEnqueue(LoadState);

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
        var build = DesktopService.OSBuild;
        var versionLabel = DesktopService.GetVersionLabel(build);
        _supportProbe ??= _host.Desktops.ProbeSupport();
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
        if (string.IsNullOrWhiteSpace(message))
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
        args.Handled = true;
        await UndoRemoveAsync();
    }

    private async Task UndoRemoveAsync()
    {
        try
        {
            var ok = await _host.UndoRemoveAsync();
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

    // ---------------------------------------------------------------- 更新

    private void SyncUpdateUi()
    {
        var hasUpdate = _availableUpdate is not null;
        SettingsUpdateBadge.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
        TitleUpdateButton.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
        if (hasUpdate)
        {
            TitleUpdateButtonText.Text = $"新版本 v{_availableUpdate!.Version}";
        }
        SettingsView.ApplyUpdateState(
            _availableUpdate,
            _updateStatusText,
            _checkingUpdate,
            _installingUpdate,
            _updateProgress);
    }

    private async Task CheckUpdateAsync(bool silent)
    {
        _checkingUpdate = true;
        if (!silent)
        {
            _updateStatusText = "正在检查更新…";
        }
        SyncUpdateUi();

        try
        {
            var info = await _host.Update.CheckAsync();
            if (info is null)
            {
                _availableUpdate = null;
                _updateStatusText = silent ? string.Empty : "检查失败或已是最新，请稍后重试";
                return;
            }
            if (UpdateMath.IsNewer(info.Version, UpdateService.CurrentVersion))
            {
                _availableUpdate = info;
                _updateStatusText = $"发现新版本 v{info.Version}，可立即下载并安装";
            }
            else
            {
                _availableUpdate = null;
                _updateStatusText = silent ? string.Empty : "当前已是最新版本";
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"检查更新异常：{ex.Message}");
            if (!silent)
            {
                _updateStatusText = "检查失败，请稍后重试";
            }
        }
        finally
        {
            _checkingUpdate = false;
            SyncUpdateUi();
        }
    }

    private async Task InstallUpdateAsync()
    {
        if (_availableUpdate is null || _installingUpdate)
        {
            return;
        }
        _installingUpdate = true;
        _updateProgress = 0;
        _updateStatusText = "正在下载更新包…";
        SyncUpdateUi();

        var progress = new Progress<int>(p =>
        {
            _updateProgress = p;
            SyncUpdateUi();
        });

        try
        {
            if (!await _host.Update.PrepareAsync(_availableUpdate, progress))
            {
                _updateStatusText = "下载或校验失败，请稍后重试";
                return;
            }
            _updateStatusText = "下载完成，正在安装并重启…";
            SyncUpdateUi();
            _host.Update.LaunchUpdater();
            _host.Exit();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"安装更新失败：{ex.Message}");
            _updateStatusText = "安装失败，请稍后重试";
        }
        finally
        {
            _installingUpdate = false;
            SyncUpdateUi();
        }
    }
}
