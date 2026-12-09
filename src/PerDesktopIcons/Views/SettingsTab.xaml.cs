using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PerDesktopIcons.Models;
using PerDesktopIcons.Services;

namespace PerDesktopIcons.Views;

/// <summary>设置与关于页：集中管理开机自启、深浅主题、全局快捷键、排障日志、存储信息与应用更新。</summary>
public sealed partial class SettingsTab : UserControl
{
    private readonly AppHost _host = App.Host;
    private bool _loading = true;
    private bool _closed;
    private bool _autostartInitialized;
    private int _autostartQueryVersion;

    public event Action<string>? ThemeChanged;
    public event Action? CheckUpdateRequested;
    public event Action? InstallUpdateRequested;
    public event Action<string>? StatusMessage;

    public SettingsTab()
    {
        InitializeComponent();
        VersionBadgeText.Text = $"v{UpdateService.CurrentVersion}";
        StoragePathText.Text = AppPaths.DesktopIcons;
    }

    public void OnHostClosed()
    {
        _closed = true;
        Interlocked.Increment(ref _autostartQueryVersion);
    }

    public void RefreshState(
        string displaySignature,
        bool virtualDesktopAvailable,
        string osVersionLabel,
        int osBuild,
        string? probeError)
    {
        if (_closed) return;
        _loading = true;

        LogToggle.IsOn = _host.Config.Current.EnableLog;

        var normalizedTheme = UiStateMath.NormalizeAppTheme(_host.Config.Current.AppTheme);
        SelectThemeOption(normalizedTheme);

        HotkeysList.ItemsSource = UiStateMath.BuildHotkeyDisplayItems(
            _host.Config.Current.Hotkeys,
            _host.Tray?.FailedHotkeys);

        DisplaySignatureText.Text = string.IsNullOrWhiteSpace(displaySignature) ? "default" : displaySignature;
        StoragePathText.Text = AppPaths.DesktopIcons;

        SystemSupportText.Text = virtualDesktopAvailable
            ? $"{osVersionLabel}（Build {osBuild}）· 虚拟桌面接口支持正常"
            : $"{osVersionLabel}（Build {osBuild}）· 虚拟桌面不可用：{probeError}";

        _loading = false;

        if (!_autostartInitialized)
        {
            _autostartInitialized = true;
            _ = LoadAutostartStateAsync();
        }
        RefreshBackupSummary();
    }

    private void RefreshBackupSummary()
    {
        var (latest, count) = InitialBackupService.GetBackupSummary(AppPaths.Backups);
        if (latest is null)
        {
            BackupStatusText.Text = "首次运行会自动备份原始桌面（单文件限 50 MB），也可随时点击“立即备份”";
        }
        else
        {
            var localTime = latest.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            var kindLabel = latest.Kind == "Initial" ? "首次自动备份" : "手动备份";
            var skippedSuffix = latest.SkippedLargeFiles.Count > 0
                ? $"，跳过 {latest.SkippedLargeFiles.Count} 个大文件"
                : string.Empty;
            BackupStatusText.Text = $"最近备份：{kindLabel}（{localTime}，{latest.CopiedCount} 个文件{skippedSuffix} · 共 {count} 份）";
        }
    }

    private async Task LoadAutostartStateAsync()
    {
        var version = Interlocked.Increment(ref _autostartQueryVersion);
        var enabled = await Task.Run(AutostartService.IsEnabled);
        if (_closed || version != _autostartQueryVersion)
        {
            return;
        }
        _loading = true;
        AutoStartToggle.IsOn = enabled;
        _loading = false;
    }

    public void ApplyUpdateState(
        UpdateInfo? availableUpdate,
        string statusText,
        bool checking,
        bool installing,
        int progressPercent)
    {
        if (_closed) return;
        CheckUpdateButton.IsEnabled = !checking && !installing;

        var hasUpdate = availableUpdate is not null;
        InstallUpdateButton.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
        InstallUpdateButton.IsEnabled = hasUpdate && !checking && !installing;

        UpdateStatusText.Text = statusText;
        UpdateStatusText.Visibility = string.IsNullOrWhiteSpace(statusText) ? Visibility.Collapsed : Visibility.Visible;

        UpdateProgressBar.Visibility = installing ? Visibility.Visible : Visibility.Collapsed;
        UpdateProgressBar.Value = Math.Clamp(progressPercent, 0, 100);
    }

    private void SelectThemeOption(string normalizedTheme)
    {
        foreach (var item in ThemeComboBox.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag as string, normalizedTheme, StringComparison.OrdinalIgnoreCase))
            {
                ThemeComboBox.SelectedItem = item;
                return;
            }
        }
        ThemeComboBox.SelectedIndex = 0;
    }

    private async void AutoStartToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _closed) return;

        // 递增版本号以作废任何仍在途中的初始查询，防止旧结果回写覆盖用户操作
        var opVersion = Interlocked.Increment(ref _autostartQueryVersion);
        var desired = AutoStartToggle.IsOn;
        AutoStartToggle.IsEnabled = false;
        try
        {
            var ok = await Task.Run(() => AutostartService.SetEnabled(desired));
            if (_closed || opVersion != _autostartQueryVersion)
            {
                return;
            }
            if (!ok)
            {
                _loading = true;
                AutoStartToggle.IsOn = !desired;
                _loading = false;
                StatusMessage?.Invoke("修改开机自启失败，请检查权限");
            }
            else
            {
                _host.Config.Current.AutoStart = desired;
                _host.Config.Save();
                StatusMessage?.Invoke(desired ? "已开启开机自动启动" : "已关闭开机自动启动");
            }
        }
        finally
        {
            if (!_closed)
            {
                AutoStartToggle.IsEnabled = true;
            }
        }
    }

    private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _closed) return;
        var tag = (ThemeComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
        var theme = UiStateMath.NormalizeAppTheme(tag);
        _host.Config.Current.AppTheme = theme;
        _host.Config.Save();
        ThemeChanged?.Invoke(theme);
    }

    private void LogToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _closed) return;
        _host.Config.Current.EnableLog = LogToggle.IsOn;
        _host.Config.Save();
        AppLogger.SetEnabled(LogToggle.IsOn);
        StatusMessage?.Invoke(LogToggle.IsOn ? "已开启运行日志" : "已关闭运行日志");
    }

    private void OpenConfigFolderButton_Click(object sender, RoutedEventArgs e)
    {
        OpenDirectory(_host.Config.ConfigDirectory);
    }

    private void OpenLogFolderButton_Click(object sender, RoutedEventArgs e)
    {
        OpenDirectory(_host.Config.ConfigDirectory);
    }

    private async void BackupNowButton_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || !BackupNowButton.IsEnabled) return;
        BackupNowButton.IsEnabled = false;
        try
        {
            var manifest = await Task.Run(() => _host.Icons is not null
                ? _host.Icons.CreateManualBackup()
                : InitialBackupService.CreateManualBackup(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                    AppPaths.Backups));
            if (_closed) return;
            RefreshBackupSummary();
            var skipped = manifest.SkippedLargeFiles.Count > 0
                ? $"（跳过 {manifest.SkippedLargeFiles.Count} 个超过 50 MB 的文件）"
                : string.Empty;
            StatusMessage?.Invoke($"已备份当前桌面 {manifest.CopiedCount} 个文件{skipped}");
        }
        catch (Exception ex)
        {
            AppLogger.Info($"手动备份桌面失败：{ex.Message}");
            if (!_closed)
            {
                StatusMessage?.Invoke("备份失败，请查看日志");
            }
        }
        finally
        {
            if (!_closed)
            {
                BackupNowButton.IsEnabled = true;
            }
        }
    }

    private void OpenBackupFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Backups);
        }
        catch
        {
            // 目录创建失败交由 OpenDirectory 提示
        }
        OpenDirectory(AppPaths.Backups);
    }

    private void OpenDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                var psi = new ProcessStartInfo("explorer.exe")
                {
                    UseShellExecute = false,
                };
                psi.ArgumentList.Add(path);
                using var _ = Process.Start(psi);
            }
            else
            {
                StatusMessage?.Invoke($"目录不存在：{path}");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"打开目录失败：{ex.Message}");
            StatusMessage?.Invoke("打开目录失败");
        }
    }

    private void CheckUpdateButton_Click(object sender, RoutedEventArgs e) => CheckUpdateRequested?.Invoke();

    private void InstallUpdateButton_Click(object sender, RoutedEventArgs e) => InstallUpdateRequested?.Invoke();
}
