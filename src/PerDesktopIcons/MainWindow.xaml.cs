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
using PerDesktopIcons.Views;
using Windows.UI;
using WinRT.Interop;

namespace PerDesktopIcons;

/// <summary>
/// 设置窗口壳层：Win11 Mica BaseAlt 材质 + 交互式虚拟桌面快切标题栏 + NavigationView + 动效协调。
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly AppHost _host = App.Host;
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly DispatcherQueueTimer _statusTimer;
    private (bool Available, int Count, string Error)? _supportProbe;
    private List<DesktopSummaryItem> _desktopSummaries = new();
    private CancellationTokenSource? _switchRefreshCts;
    private uint _lastDpi;
    private int _toastVersion;
    private bool _suppressQuickSwitch;
    private bool _navInitialized;
    private int _activeNavIndex;
    private bool _closed;
    private bool _undoing;
    private bool _applyingIcons;
    private bool _syncingDesktop;
    private string _stateCurrentKey = string.Empty;
    private string _stateDesktopLabel = string.Empty;
    private string _stateDisplaySig = "default";
    private bool _stateProbeAvailable = true;
    private string _stateProbeError = string.Empty;
    private string _stateVersionLabel = string.Empty;
    private int _stateOsBuild;

    public MainWindow()
    {
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        ConfigureWindowChrome(_hwnd);

        _statusTimer = DispatcherQueue.CreateTimer();
        _statusTimer.Interval = TimeSpan.FromSeconds(3.2);
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            if (_closed) return;
            var closingVersion = _toastVersion;
            MotionHelper.AnimateToastOut(StatusToastBorder, () =>
            {
                if (_closed || closingVersion != _toastVersion) return;
                StatusToastBorder.Visibility = Visibility.Collapsed;
                ActionStatusText.Text = string.Empty;
            });
        };

        WallpaperView.Initialize(_hwnd);

        DesktopIconsView.StateRefreshRequested += LoadState;
        DesktopIconsView.StatusMessage += ShowStatus;
        DesktopIconsView.UndoRequested += () => _ = UndoRemoveAsync();
        DesktopIconsView.DesktopSwitchRequested += index => _ = SwitchDesktopAsync(index);

        DesktopIconsView.DesktopActionRequested += ApplyIconAction;
        DesktopIconsView.BrowseLibraryRequested += NavigateToIconLibrary;
        IconLibraryView.DesktopActionRequested += ApplyIconAction;

        WallpaperView.StatusMessage += ShowStatus;

        SettingsView.ThemeChanged += ApplyTheme;
        SettingsView.CheckUpdateRequested += () => _ = _host.CheckUpdateAsync(silent: false);
        SettingsView.InstallUpdateRequested += () => _ = _host.InstallUpdateAsync();
        SettingsView.StatusMessage += ShowStatus;
        SettingsView.HotkeysChanged += OnHotkeysChanged;

        ApplyTheme(UiStateMath.NormalizeAppTheme(_host.Config.Current.AppTheme));
        LoadState();
        _navInitialized = true;

        if (_host.Icons is not null)
        {
            _host.Icons.IconsChanged += OnIconsChanged;
        }
        _host.UpdateStateChanged += OnUpdateStateChanged;
        _host.Desktops.DesktopsChanged += OnDesktopsChanged;
        LocalizationService.LanguageChanged += OnLanguageChanged;
        Closed += OnWindowClosed;

        ApplyLocalization();
        if (_host.Icons?.IsOneDriveDesktop == true)
        {
            OneDriveWarningBar.IsOpen = true;
        }
        if (_host.Icons is null)
        {
            ServiceErrorBar.IsOpen = true;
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
        CancelPendingSwitchRefresh();
        if (_host.Icons is not null)
        {
            _host.Icons.IconsChanged -= OnIconsChanged;
        }
        _host.UpdateStateChanged -= OnUpdateStateChanged;
        _host.Desktops.DesktopsChanged -= OnDesktopsChanged;
        LocalizationService.LanguageChanged -= OnLanguageChanged;
        SettingsView.HotkeysChanged -= OnHotkeysChanged;

        DesktopIconsView.OnHostClosed();
        IconLibraryView.OnHostClosed();
        WallpaperView.OnHostClosed();
        SettingsView.OnHostClosed();
        // 窗口关闭后释放全局静态位图缓存，托盘常驻期间不再保留壁纸缩略图与文件图标。
        WallpaperService.ClearThumbnailCache();
        FileIconService.ClearIconCache();
    }

    private void CancelPendingSwitchRefresh()
    {
        var previous = _switchRefreshCts;
        _switchRefreshCts = null;
        if (previous is not null)
        {
            try
            {
                previous.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 已被其所属 SwitchDesktopAsync 的 finally 释放
            }
        }
    }

    private void BringMainWindowToDesktop(Guid targetDesktopId)
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        if (targetDesktopId != Guid.Empty)
        {
            _host.Desktops.MoveWindowToDesktop(_hwnd, targetDesktopId);
        }
        else
        {
            _host.Desktops.MoveWindowToCurrentDesktop(_hwnd);
        }
        Activate();
        NativeMethods.SetForegroundWindow(_hwnd);
    }

    /// <summary>统一协调虚拟桌面切换、主窗口跟随与两段式延迟刷新（供标题栏快切胶囊与桌面列表共用）。</summary>
    private async Task SwitchDesktopAsync(int index)
    {
        if (_closed || _applyingIcons || index < 0 || index >= _desktopSummaries.Count)
        {
            return;
        }
        Guid.TryParse(_desktopSummaries[index].Key, out var targetDesktopId);

        CancelPendingSwitchRefresh();
        var cts = new CancellationTokenSource();
        _switchRefreshCts = cts;
        var token = cts.Token;

        SetDesktopSyncing(true, LocalizationService.Format("Main.SwitchingDesktop", index + 1));
        try
        {
            _host.Desktops.SwitchTo(index);
            // 立刻用目标桌面 GUID 移动窗口，不依赖系统切换动画是否已结束
            BringMainWindowToDesktop(targetDesktopId);

            // 等待系统切换动画落定后二次校验，防止焦点被新桌面其他窗口抢走或初次移动被动画吞掉
            await Task.Delay(150, token);
            if (!_closed)
            {
                if (!_host.Desktops.IsWindowOnCurrentDesktop(_hwnd))
                {
                    BringMainWindowToDesktop(targetDesktopId);
                }
                else
                {
                    Activate();
                    NativeMethods.SetForegroundWindow(_hwnd);
                }
            }

            await Task.Delay(750, token);
            if (!_closed)
            {
                LoadState();
                if (ReferenceEquals(_switchRefreshCts, cts))
                {
                    SetDesktopSyncing(false);
                }
            }
            await Task.Delay(3500, token);
            if (!_closed) LoadState();
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭或用户发起下一次切桌面时安全取消延迟刷新
        }
        catch (Exception ex)
        {
            // SwitchTo / 移动窗口等同步步骤此前在 try 之外，一旦抛异常会跳过 finally，
            // 让界面永久停留在“切换中”的禁用状态。现在统一兜底并记录日志。
            AppLogger.Warn($"切换桌面异常：{ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_switchRefreshCts, cts))
            {
                _switchRefreshCts = null;
                if (!_closed)
                {
                    SetDesktopSyncing(false);
                }
            }
            cts.Dispose();
        }
    }

    private void SetDesktopSyncing(bool syncing, string? message = null)
    {
        _syncingDesktop = syncing;
        DesktopIconsView.SetBusy(syncing, _applyingIcons, message);
        IconLibraryView.SetBusy(syncing, _applyingIcons);
        DesktopQuickSwitchButton.IsEnabled = !_applyingIcons;
    }

    private async void ApplyIconAction(IconDesktopRequest request)
    {
        if (_closed || _applyingIcons || _syncingDesktop || _undoing) return;
        _applyingIcons = true;
        try
        {
            SetDesktopSyncing(false);
            var result = await IconDesktopActions.ApplyAsync(RootGrid, _host, request, () => _closed);
            if (!_closed && result is not null)
            {
                LoadState();
                ShowStatus(result);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"整理图标异常：{ex.Message}");
            ShowStatus(LocalizationService.T("Main.OrganizeInterrupted"));
        }
        finally
        {
            _applyingIcons = false;
            if (!_closed) SetDesktopSyncing(false);
        }
    }

    private void OnIconsChanged()
    {
        if (_closed) return;
        try { DispatcherQueue.TryEnqueue(LoadState); } catch { /* 窗口关闭过程中队列可能已不可用 */ }
    }

    private void OnUpdateStateChanged()
    {
        if (_closed) return;
        try { DispatcherQueue.TryEnqueue(SyncUpdateUi); } catch { /* 窗口关闭过程中队列可能已不可用 */ }
    }

    /// <summary>供 AppHost 在重新打开设置窗口时强制刷新状态。</summary>
    public void RefreshFromHost() => LoadState();

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var tag = (args.SelectedItem as NavigationViewItem)?.Tag as string ?? "desktop";
        // 顺序与侧栏一致，底部的“设置与关于”排在最后。
        (int Index, UIElement View) destination = tag switch
        {
            "library" => (1, IconLibraryView),
            "wallpaper" => (2, WallpaperView),
            "settings" => (3, SettingsView),
            _ => (0, DesktopIconsView),
        };
        var previousIndex = _activeNavIndex;
        _activeNavIndex = destination.Index;

        DesktopIconsView.Visibility = tag == "desktop" ? Visibility.Visible : Visibility.Collapsed;
        IconLibraryView.Visibility = tag == "library" ? Visibility.Visible : Visibility.Collapsed;
        WallpaperView.Visibility = tag == "wallpaper" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;

        if (_navInitialized && destination.Index != previousIndex)
        {
            // 隐藏页签不再随每次图标/桌面变化做全量扫描；切到该页签时再按最新共享状态刷新一次。
            RefreshActiveView();
            MotionHelper.AnimatePeerEnter(destination.View, forward: destination.Index > previousIndex);
        }
    }

    private void NavigateToSettings()
    {
        NavView.SelectedItem = SettingsNavItem;
    }

    private void NavigateToIconLibrary()
    {
        NavView.SelectedItem = LibraryNavItem;
    }

    private void TitleUpdateButton_Click(object sender, RoutedEventArgs e) => NavigateToSettings();

    private void OpenHotkeySettingsButton_Click(object sender, RoutedEventArgs e)
    {
        NavigateToSettings();
        // 等待导航完成布局后把“全局快捷键”列表滚入视口，用户不必手动寻找
        DispatcherQueue.TryEnqueue(() => SettingsView.BringHotkeysIntoView());
    }

    private void DesktopQuickSwitchFlyout_Opening(object sender, object e)
    {
        if (_closed) return;
        _suppressQuickSwitch = true;
        QuickSwitchDesktopList.ItemsSource = _desktopSummaries;
        QuickSwitchDesktopList.SelectedItem = _desktopSummaries.FirstOrDefault(d => d.IsCurrent);
        QuickOverlayToggle.IsOn = _host.Icons?.IsVisible ?? true;
        _suppressQuickSwitch = false;
    }

    private void QuickSwitchDesktopList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressQuickSwitch || _closed) return;
        if (QuickSwitchDesktopList.SelectedItem is not DesktopSummaryItem item || item.IsCurrent)
        {
            return;
        }
        DesktopQuickSwitchFlyout.Hide();
        _ = SwitchDesktopAsync(item.Index - 1);
    }

    private void QuickOverlayToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressQuickSwitch || _closed) return;
        _host.Icons?.SetVisible(QuickOverlayToggle.IsOn);
        DesktopIconsView.SyncOverlayToggleFromShell(QuickOverlayToggle.IsOn);
        ShowStatus(LocalizationService.T(QuickOverlayToggle.IsOn ? "Main.Status.IconsShown" : "Main.Status.IconsHidden"));
    }

    private void OnLanguageChanged()
    {
        if (_closed) return;
        ApplyLocalization();
        _host.Tray?.RefreshTooltip();
        LoadState();
        _host.RefreshUpdateStatusForLanguage();
        SyncUpdateUi();
    }

    private void OnDesktopsChanged(object? sender, EventArgs e)
    {
        if (_closed) return;
        try
        {
            if (DispatcherQueue.HasThreadAccess)
            {
                LoadState();
            }
            else
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_closed) LoadState();
                });
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"处理虚拟桌面数量变化失败：{ex.Message}");
        }
    }

    private void ApplyLocalization()
    {
        // 阿拉伯语等从右到左语言同步翻转整个窗口布局，其余语言恢复从左到右
        var flow = LocalizationService.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        if (RootGrid.FlowDirection != flow)
        {
            RootGrid.FlowDirection = flow;
        }
        DesktopNavItem.Content = LocalizationService.T("Main.Nav.Desktop");
        LibraryNavItem.Content = LocalizationService.T("Main.Nav.Library");
        WallpaperNavItem.Content = LocalizationService.T("Main.Nav.Wallpaper");
        SettingsNavItem.Content = LocalizationService.T("Main.Nav.Settings");

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            DesktopQuickSwitchButton, LocalizationService.T("Main.QuickSwitch.AutoName"));
        ToolTipService.SetToolTip(DesktopQuickSwitchButton, LocalizationService.T("Main.QuickSwitch.Tooltip"));
        FlyoutSwitchHeaderText.Text = LocalizationService.T("Main.QuickSwitch.Header");
        FlyoutShowIconsTitle.Text = LocalizationService.T("Main.QuickSwitch.ShowIcons");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            QuickOverlayToggle, LocalizationService.T("Main.QuickSwitch.ShowIcons"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            TitleUpdateButton, LocalizationService.T("Main.TitleUpdate.AutoName"));

        SupportErrorBar.Title = LocalizationService.T("Main.SupportError.Title");
        ServiceErrorBar.Title = LocalizationService.T("Main.ServiceError.Title");
        ServiceErrorBar.Message = LocalizationService.T("Main.ServiceError.Message");
        OneDriveWarningBar.Title = LocalizationService.T("Main.OneDrive.Title");
        OneDriveWarningBar.Message = LocalizationService.T("Main.OneDrive.Message");
        HotkeyWarningBar.Title = LocalizationService.T("Main.HotkeyWarning.Title");
        ViewHotkeysButton.Content = LocalizationService.T("Main.HotkeyWarning.Action");
        ApplyHotkeyIndicators();
    }

    private void OnHotkeysChanged()
    {
        if (_closed) return;
        ApplyHotkeyIndicators();
    }

    /// <summary>刷新依赖当前快捷键绑定的提示文案、右下角键帽与热键占用警告条。</summary>
    private int CurrentDesktopActionCount() =>
        HotkeyMath.NormalizeDesktopActionCount(
            _desktopSummaries.Count > 0 ? _desktopSummaries.Count : _host.Desktops.GetDesktopIds().Count);

    private void ApplyHotkeyIndicators()
    {
        if (_closed) return;
        var desktopCount = CurrentDesktopActionCount();
        var bindings = HotkeyMath.ResolveBindings(
            _host.Config.Current.HotkeyBindings, _host.Config.Current.Hotkeys, desktopCount);
        if (bindings.TryGetValue("toggle", out var toggleBinding))
        {
            FlyoutShowIconsHint.Text = LocalizationService.Format(
                "Main.QuickSwitch.ShowIconsHint", HotkeyMath.FormatBinding(toggleBinding));
        }
        FlyoutSwitchShortcutText.Text = HotkeyMath.FormatDesktopSwitchSummary(
            bindings, LocalizationService.T("Desktop.ShortcutCustom"), desktopCount);
        var switchLines = new List<string>(desktopCount);
        foreach (var action in HotkeyMath.GetActions(desktopCount))
        {
            if (action.DesktopIndex <= 0) continue;
            if (bindings.TryGetValue(action.ActionKey, out var switchBinding))
            {
                switchLines.Add($"{HotkeyMath.DescribeAction(action)}: {HotkeyMath.FormatBinding(switchBinding)}");
            }
        }
        ToolTipService.SetToolTip(FlyoutSwitchShortcutText, string.Join("\n", switchLines));
        DesktopIconsView.UpdateHotkeyLabels(bindings, desktopCount);

        var failed = _host.Tray?.FailedHotkeys;
        if (failed is { Count: > 0 })
        {
            HotkeyWarningBar.Message = LocalizationService.Format(
                "Main.HotkeyWarning.Message",
                string.Join(LocalizationService.ListSeparator, failed));
            HotkeyWarningBar.IsOpen = true;
        }
        else
        {
            HotkeyWarningBar.IsOpen = false;
        }
    }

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
        _desktopSummaries = desktopSummaries.ToList();

        var currentDesktop = _desktopSummaries.FirstOrDefault(d => d.IsCurrent);
        var desktopLabel = currentDesktop?.Name ?? LocalizationService.T("Common.UnknownDesktop");
        var displaySig = _host.Icons?.CurrentDisplaySignature ?? "default";

        TitleDesktopStatusText.Text = probe.Available
            ? desktopLabel
            : LocalizationService.Format("Main.QuickSwitch.StatusRestricted", desktopLabel);
        FlyoutDisplaySigText.Text = LocalizationService.Format("Main.QuickSwitch.DisplayProfile", displaySig);

        DesktopStatusOkDot.Visibility = probe.Available ? Visibility.Visible : Visibility.Collapsed;
        DesktopStatusErrorDot.Visibility = probe.Available ? Visibility.Collapsed : Visibility.Visible;

        if (probe.Available)
        {
            SupportErrorBar.IsOpen = false;
        }
        else
        {
            SupportErrorBar.Message = LocalizationService.Format("Main.SupportError.Message", versionLabel, build, probe.Error);
            SupportErrorBar.IsOpen = true;
        }

        _stateCurrentKey = currentKey;
        _stateDesktopLabel = desktopLabel;
        _stateDisplaySig = displaySig;
        _stateProbeAvailable = probe.Available;
        _stateProbeError = probe.Error;
        _stateVersionLabel = versionLabel;
        _stateOsBuild = build;
        // 虚拟桌面数量变化（新建/销毁）时无需等待用户切换，首页列表、快捷键速查与设置页动作立即同步
        ApplyHotkeyIndicators();
        RefreshActiveView();
    }

    /// <summary>
    /// 只刷新当前可见页签。此前每次 LoadState（桌面切换、图标增删、窗口刷新）都会同时刷新
    /// 图标库、壁纸库与设置页：图标库会扫描全部分组目录，壁纸页会重扫系统/WE/Lively/frame-rust 壁纸库，
    /// 设置页会遍历全部备份目录，即使这些页面当时完全隐藏也会造成明显的后台 IO 与 UI 卡顿。
    /// </summary>
    private void RefreshActiveView()
    {
        if (_closed) return;
        switch (_activeNavIndex)
        {
            case 1:
                IconLibraryView.RefreshState(_desktopSummaries, _stateCurrentKey);
                break;
            case 2:
                WallpaperView.RefreshState(_stateCurrentKey, _stateDesktopLabel);
                break;
            case 3:
                SettingsView.RefreshState(_stateDisplaySig, _stateProbeAvailable, _stateVersionLabel, _stateOsBuild, _stateProbeError);
                break;
            default:
                DesktopIconsView.RefreshState(_desktopSummaries, _stateCurrentKey);
                break;
        }
    }

    private void ShowStatus(string message)
    {
        if (_closed || string.IsNullOrWhiteSpace(message))
        {
            return;
        }
        Interlocked.Increment(ref _toastVersion);
        ActionStatusText.Text = message;
        // 倒计时期间只替换文字。若已开始淡出，则从当前画面恢复。
        if (!_statusTimer.IsRunning)
        {
            MotionHelper.AnimateToastIn(StatusToastBorder);
        }
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    /// <summary>Ctrl+F：在带搜索框的页签（桌面管理 / 图标库）把焦点移到搜索框。</summary>
    private void FocusSearchAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_closed)
        {
            args.Handled = true;
            return;
        }
        if (_activeNavIndex == 0)
        {
            args.Handled = DesktopIconsView.FocusSearch();
        }
        else if (_activeNavIndex == 1)
        {
            args.Handled = IconLibraryView.FocusSearch();
        }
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
        if (_closed || _undoing || _syncingDesktop || _applyingIcons)
        {
            return;
        }
        _undoing = true;
        try
        {
            var hadUndoable = _host.Icons?.CanUndo == true;
            var ok = await _host.UndoRemoveAsync();
            if (_closed) return;
            var stillUndoable = _host.Icons?.CanUndo == true;
            DesktopIconsView.UpdateUndoEnabled(stillUndoable);
            LoadState();
            if (ok)
            {
                ShowStatus(LocalizationService.T("Main.Status.UndoSuccess"));
            }
            else if (hadUndoable && stillUndoable)
            {
                // 存在可撤销批次但本次未成功（如文件冲突/被占用）：明确提示，而不是静默无反应
                ShowStatus(LocalizationService.T("Main.Status.UndoFailed"));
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
        finally
        {
            _undoing = false;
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
                ? LocalizationService.Format("Main.TitleUpdate.Updating", _host.UpdateProgress)
                : LocalizationService.Format("Main.TitleUpdate.NewVersion", available!.Version);
        }
        SettingsView.ApplyUpdateState(
            available,
            _host.UpdateStatusText,
            _host.IsCheckingUpdate,
            _host.IsInstallingUpdate,
            _host.UpdateProgress);
    }
}
