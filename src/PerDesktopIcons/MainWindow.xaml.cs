using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using PerDesktopIcons.Models;
using PerDesktopIcons.Services;
using WinRT.Interop;

namespace PerDesktopIcons;

/// <summary>
/// 设置窗口壳层：承载顶部状态栏、版本检查/更新条、底部状态反馈以及三个独立页签控件。
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly AppHost _host = App.Host;
    private readonly DispatcherQueueTimer _statusTimer;
    private (bool Available, int Count, string Error)? _supportProbe;
    private UpdateInfo? _availableUpdate;

    public MainWindow()
    {
        InitializeComponent();

        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);
        appWindow.Resize(new Windows.Graphics.SizeInt32(960, 680));

        _statusTimer = DispatcherQueue.CreateTimer();
        _statusTimer.Interval = TimeSpan.FromSeconds(3);
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            ActionStatusText.Text = string.Empty;
        };

        WallpaperView.Initialize(hwnd);

        DesktopIconsView.StateRefreshRequested += LoadState;
        DesktopIconsView.StatusMessage += ShowStatus;
        DesktopIconsView.UndoRequested += () => _ = UndoRemoveAsync();

        IconLibraryView.StateRefreshRequested += LoadState;
        IconLibraryView.StatusMessage += ShowStatus;

        WallpaperView.StatusMessage += ShowStatus;

        LoadState();

        if (_host.Icons is not null)
        {
            _host.Icons.IconsChanged += OnIconsChanged;
        }
        Closed += OnWindowClosed;

        VersionText.Text = $"版本 v{UpdateService.CurrentVersion}";
        if (_host.Icons?.IsOneDriveDesktop == true)
        {
            OneDriveWarningBar.IsOpen = true;
        }
        if (_host.Tray is { FailedHotkeys.Count: > 0 })
        {
            HotkeyWarningBar.Message = $"以下热键注册失败：{string.Join("、", _host.Tray.FailedHotkeys)}（可在 config.json 的 Hotkeys 字段自定义键码，或先关闭占用软件）";
            HotkeyWarningBar.IsOpen = true;
        }
        _ = CheckUpdateAsync(silent: true);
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

    private void LoadState()
    {
        var build = DesktopService.OSBuild;
        var versionLabel = DesktopService.GetVersionLabel(build);
        _supportProbe ??= _host.Desktops.ProbeSupport();
        var probe = _supportProbe.Value;

        var currentKey = _host.Desktops.CurrentKey;
        var desktopIds = _host.Desktops.GetDesktopIds();

        var currentIndex = -1;
        for (var i = 0; i < desktopIds.Count; i++)
        {
            if (desktopIds[i].ToString("N") == currentKey)
            {
                currentIndex = i;
                break;
            }
        }
        var desktopLabel = currentIndex >= 0 ? $"桌面 {currentIndex + 1}" : "未知桌面";
        var shortKey = IconSyncMath.ShortKey(currentKey);
        var displaySig = _host.Icons?.CurrentDisplaySignature ?? "default";
        CurrentDesktopText.Text = probe.Available
            ? $"当前桌面：{desktopLabel}（{shortKey}）| 虚拟桌面支持正常（{desktopIds.Count} 个桌面）| 屏幕档位：{displaySig}"
            : $"当前桌面：{desktopLabel}（{shortKey}）| 虚拟桌面不可用 | 屏幕档位：{displaySig}";

        if (probe.Available)
        {
            SupportStatusText.Visibility = Visibility.Collapsed;
        }
        else
        {
            SupportStatusText.Visibility = Visibility.Visible;
            SupportStatusText.Text = $"系统：{versionLabel}（build {build}）| 虚拟桌面不可用：{probe.Error}。本程序依赖虚拟桌面接口，当前系统版本下功能受限。";
            SupportStatusText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 163, 45, 45));
        }

        var desktopLabels = desktopIds
            .Select((id, i) => $"桌面 {i + 1}{(id.ToString("N") == currentKey ? "（当前）" : string.Empty)}")
            .ToList();

        DesktopIconsView.RefreshState(desktopIds, desktopLabels, currentKey);
        IconLibraryView.RefreshState(desktopIds, desktopLabels, currentKey);
        WallpaperView.RefreshState(currentKey);
    }

    private void ShowStatus(string message)
    {
        ActionStatusText.Text = message;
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

    private void CheckUpdateButton_Click(object sender, RoutedEventArgs e) => _ = CheckUpdateAsync(silent: false);

    private async Task CheckUpdateAsync(bool silent)
    {
        if (!silent)
        {
            UpdateStatusText.Text = "正在检查…";
            CheckUpdateButton.IsEnabled = false;
        }
        try
        {
            var info = await _host.Update.CheckAsync();
            if (info is null)
            {
                _availableUpdate = null;
                InstallUpdateButton.IsEnabled = false;
                UpdateStatusText.Text = silent ? string.Empty : "检查失败或已是最新，请稍后重试";
                return;
            }
            if (UpdateMath.IsNewer(info.Version, UpdateService.CurrentVersion))
            {
                _availableUpdate = info;
                InstallUpdateButton.IsEnabled = true;
                UpdateStatusText.Text = $"发现新版本 v{info.Version}";
            }
            else
            {
                _availableUpdate = null;
                InstallUpdateButton.IsEnabled = false;
                UpdateStatusText.Text = silent ? string.Empty : "已是最新版本";
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"检查更新异常：{ex.Message}");
            if (!silent)
            {
                UpdateStatusText.Text = "检查失败，请稍后重试";
            }
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private async void InstallUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null)
        {
            return;
        }
        CheckUpdateButton.IsEnabled = false;
        InstallUpdateButton.IsEnabled = false;
        UpdateProgressBar.Visibility = Visibility.Visible;
        UpdateProgressBar.Value = 0;
        var progress = new Progress<int>(p => UpdateProgressBar.Value = p);
        try
        {
            UpdateStatusText.Text = "正在下载更新…";
            if (!await _host.Update.PrepareAsync(_availableUpdate, progress))
            {
                UpdateStatusText.Text = "下载或校验失败，请稍后重试";
                return;
            }
            UpdateStatusText.Text = "下载完成，正在安装并重启…";
            _host.Update.LaunchUpdater();
            _host.Exit();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"安装更新失败：{ex.Message}");
            UpdateStatusText.Text = "安装失败，请稍后重试";
        }
        finally
        {
            UpdateProgressBar.Visibility = Visibility.Collapsed;
            CheckUpdateButton.IsEnabled = true;
            InstallUpdateButton.IsEnabled = _availableUpdate is not null;
        }
    }
}
