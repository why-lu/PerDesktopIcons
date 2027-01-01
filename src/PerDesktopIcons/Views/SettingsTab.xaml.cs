using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PerDesktopIcons.Models;
using PerDesktopIcons.Services;

namespace PerDesktopIcons.Views;

/// <summary>设置与关于页：SettingsCard 质感行、三段式主题即时切换、全局快捷键、折叠诊断存储与应用更新。</summary>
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

    private string _lastDisplaySignature = string.Empty;
    private bool _lastVirtualDesktopAvailable = true;
    private string _lastOsVersionLabel = string.Empty;
    private int _lastOsBuild;
    private string? _lastProbeError;
    private bool _hasRefreshed;

    public SettingsTab()
    {
        InitializeComponent();
        VersionBadgeText.Text = $"v{UpdateService.CurrentVersion}";
        StoragePathText.Text = AppPaths.DesktopIcons;
        LocalizationService.LanguageChanged += OnLanguageChanged;
        ApplyLocalization();
    }

    public void OnHostClosed()
    {
        _closed = true;
        LocalizationService.LanguageChanged -= OnLanguageChanged;
        Interlocked.Increment(ref _autostartQueryVersion);
    }

    private void OnLanguageChanged()
    {
        if (_closed) return;
        // 静态文案立即刷新；当前页签的动态数据由 MainWindow 在语言变更后的 LoadState 中统一刷新，
        // 隐藏时不再遍历备份目录/读取清单，等切回设置页时再刷新。
        ApplyLocalization();
    }

    public void ApplyLocalization()
    {
        SettingsPageTitle.Text = LocalizationService.T("Settings.Title");
        StatusSectionTitle.Text = LocalizationService.T("Settings.Section.Status");
        VdInterfaceTitle.Text = LocalizationService.T("Settings.VdInterface");
        SupportOkPillText.Text = LocalizationService.T("Settings.VdOkPill");
        SupportErrorPillText.Text = LocalizationService.T("Settings.VdErrorPill");
        if (!_hasRefreshed)
        {
            SystemSupportText.Text = LocalizationService.T("Settings.VdProbing");
        }

        GeneralSectionTitle.Text = LocalizationService.T("Settings.Section.General");
        AutoStartTitleText.Text = LocalizationService.T("Settings.AutoStart");
        AutoStartCaptionText.Text = LocalizationService.T("Settings.AutoStartCaption");
        AutoStartToggle.OnContent = LocalizationService.T("Common.On");
        AutoStartToggle.OffContent = LocalizationService.T("Common.Off");

        ThemeTitleText.Text = LocalizationService.T("Settings.Theme");
        ThemeCaptionText.Text = LocalizationService.T("Settings.ThemeCaption");
        ThemeSystemText.Text = LocalizationService.T("Settings.ThemeSystem");
        ThemeLightText.Text = LocalizationService.T("Settings.ThemeLight");
        ThemeDarkText.Text = LocalizationService.T("Settings.ThemeDark");

        LanguageTitleText.Text = LocalizationService.T("Settings.Language");
        LanguageCaptionText.Text = LocalizationService.T("Settings.LanguageCaption");
        LanguageSystemText.Text = LocalizationService.T("Settings.LanguageSystem");
        LanguageZhText.Text = LocalizationService.T("Settings.LanguageZh");
        LanguageEnText.Text = LocalizationService.T("Settings.LanguageEn");

        HotkeysSectionTitle.Text = LocalizationService.T("Settings.Section.Hotkeys");
        OpenConfigFolderText.Text = LocalizationService.T("Settings.OpenConfigFolder");
        HotkeysHintText.Text = LocalizationService.T("Settings.HotkeysHint");

        DiagnosticsSectionTitle.Text = LocalizationService.T("Settings.Section.Diagnostics");
        LoggingTitleText.Text = LocalizationService.T("Settings.Logging");
        LoggingCaptionText.Text = LocalizationService.T("Settings.LoggingCaption");
        OpenLogFolderButton.Content = LocalizationService.T("Settings.OpenLogFolder");
        LogToggle.OnContent = LocalizationService.T("Common.On");
        LogToggle.OffContent = LocalizationService.T("Common.Off");

        BackupTitleText.Text = LocalizationService.T("Settings.Backup");
        BackupNowButton.Content = LocalizationService.T("Settings.BackupNow");
        OpenBackupFolderButton.Content = LocalizationService.T("Settings.OpenBackupFolder");
        OpenLatestAutoBackupButton.Content = LocalizationService.T("Settings.OpenLatestAutoBackup");
        EnvExpanderTitle.Text = LocalizationService.T("Settings.EnvExpander");
        DisplayProfileLabel.Text = LocalizationService.T("Settings.DisplayProfile");
        IconStorageLabel.Text = LocalizationService.T("Settings.IconStorage");

        AboutSectionTitle.Text = LocalizationService.T("Settings.Section.About");
        AboutCaptionText.Text = LocalizationService.T("Settings.AboutCaption");
        CheckUpdateButton.Content = LocalizationService.T("Settings.CheckUpdate");
        InstallUpdateButton.Content = LocalizationService.T("Settings.InstallUpdate");
    }

    public void RefreshState(
        string displaySignature,
        bool virtualDesktopAvailable,
        string osVersionLabel,
        int osBuild,
        string? probeError)
    {
        if (_closed) return;
        _hasRefreshed = true;
        _lastDisplaySignature = displaySignature;
        _lastVirtualDesktopAvailable = virtualDesktopAvailable;
        _lastOsVersionLabel = osVersionLabel;
        _lastOsBuild = osBuild;
        _lastProbeError = probeError;

        _loading = true;

        LogToggle.IsOn = _host.Config.Current.EnableLog;

        var normalizedTheme = UiStateMath.NormalizeAppTheme(_host.Config.Current.AppTheme);
        SelectThemeOption(normalizedTheme);

        var normalizedLanguage = LocalizationService.NormalizeAppLanguage(_host.Config.Current.AppLanguage);
        SelectLanguageOption(normalizedLanguage);

        HotkeysList.ItemsSource = UiStateMath.BuildHotkeyDisplayItems(
            _host.Config.Current.Hotkeys,
            _host.Tray?.FailedHotkeys);

        DisplaySignatureText.Text = string.IsNullOrWhiteSpace(displaySignature) ? "default" : displaySignature;
        StoragePathText.Text = AppPaths.DesktopIcons;

        SupportOkPill.Visibility = virtualDesktopAvailable ? Visibility.Visible : Visibility.Collapsed;
        SupportErrorPill.Visibility = virtualDesktopAvailable ? Visibility.Collapsed : Visibility.Visible;

        SystemSupportText.Text = virtualDesktopAvailable
            ? LocalizationService.Format("Settings.VdOkDetail", osVersionLabel, osBuild)
            : LocalizationService.Format("Settings.VdErrorDetail", osVersionLabel, osBuild, probeError ?? string.Empty);

        _loading = false;

        if (!_autostartInitialized)
        {
            _autostartInitialized = true;
            _ = LoadAutostartStateAsync();
        }
        RefreshBackupSummary();
        RefreshAutoBackupSummary();
    }

    private void SettingsCard_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject root && FindHoverLayer(root) is UIElement layer)
        {
            MotionHelper.AnimateOpacity(layer, 0.55f, MotionHelper.MicroMs);
        }
    }

    private void SettingsCard_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject root && FindHoverLayer(root) is UIElement layer)
        {
            MotionHelper.AnimateOpacity(layer, 0f, MotionHelper.MicroMs);
        }
    }

    private static UIElement? FindHoverLayer(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Border hoverLayer && hoverLayer.Tag as string == "CardHoverLayer")
            {
                return hoverLayer;
            }
            if (child is Grid innerGrid && FindHoverLayer(innerGrid) is UIElement nested)
            {
                return nested;
            }
        }
        return null;
    }

    private void RefreshBackupSummary()
    {
        var (latest, count) = InitialBackupService.GetBackupSummary(AppPaths.Backups);
        if (latest is null)
        {
            BackupStatusText.Text = LocalizationService.T("Settings.BackupDefault");
        }
        else
        {
            var localTime = latest.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            var kindLabel = latest.Kind == "Initial"
                ? LocalizationService.T("Settings.BackupKindInitial")
                : LocalizationService.T("Settings.BackupKindManual");
            var skippedSuffix = latest.SkippedLargeFiles.Count > 0
                ? LocalizationService.Format("Settings.BackupSkippedSuffix", latest.SkippedLargeFiles.Count)
                : string.Empty;
            BackupStatusText.Text = LocalizationService.Format("Settings.BackupSummary", kindLabel, localTime, latest.CopiedCount, skippedSuffix, count);
        }
    }

    private void RefreshAutoBackupSummary()
    {
        var manifest = _host.Icons?.GetLatestChangeBackupManifest();
        AutoBackupStatusText.Text = manifest is null
            ? LocalizationService.T("Settings.AutoBackupDefault")
            : LocalizationService.Format("Settings.AutoBackupSummary", manifest.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), manifest.Files.Count);
    }

    private async Task LoadAutostartStateAsync()
    {
        var version = Interlocked.Increment(ref _autostartQueryVersion);
        AutoStartLoadingRing.Visibility = Visibility.Visible;
        AutoStartLoadingRing.IsActive = true;
        AutoStartToggle.IsEnabled = false;
        AutoStartCaptionText.Text = LocalizationService.T("Settings.AutoStartQuerying");

        try
        {
            var enabled = await Task.Run(AutostartService.IsEnabled);
            if (_closed || version != _autostartQueryVersion)
            {
                return;
            }
            _loading = true;
            AutoStartToggle.IsOn = enabled;
            _loading = false;
            AutoStartCaptionText.Text = LocalizationService.T("Settings.AutoStartCaption");
        }
        catch (Exception ex)
        {
            AppLogger.Info($"查询开机自启状态失败：{ex.Message}");
            if (!_closed && version == _autostartQueryVersion)
            {
                AutoStartCaptionText.Text = LocalizationService.T("Settings.AutoStartQueryFailed");
            }
        }
        finally
        {
            if (!_closed && version == _autostartQueryVersion)
            {
                AutoStartLoadingRing.IsActive = false;
                AutoStartLoadingRing.Visibility = Visibility.Collapsed;
                AutoStartToggle.IsEnabled = true;
            }
        }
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
        ThemeSystemButton.IsChecked = string.Equals(normalizedTheme, "System", StringComparison.OrdinalIgnoreCase);
        ThemeLightButton.IsChecked = string.Equals(normalizedTheme, "Light", StringComparison.OrdinalIgnoreCase);
        ThemeDarkButton.IsChecked = string.Equals(normalizedTheme, "Dark", StringComparison.OrdinalIgnoreCase);
    }

    private void ThemeSegmentButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _closed) return;
        var tag = (sender as ToggleButton)?.Tag as string;
        var theme = UiStateMath.NormalizeAppTheme(tag);
        SelectThemeOption(theme);

        _host.Config.Current.AppTheme = theme;
        _host.Config.Save();
        ThemeChanged?.Invoke(theme);
    }

    private void SelectLanguageOption(string normalizedLanguage)
    {
        LanguageSystemButton.IsChecked = string.Equals(normalizedLanguage, LocalizationService.LanguageSystem, StringComparison.OrdinalIgnoreCase);
        LanguageZhButton.IsChecked = string.Equals(normalizedLanguage, LocalizationService.LanguageZhCn, StringComparison.OrdinalIgnoreCase);
        LanguageEnButton.IsChecked = string.Equals(normalizedLanguage, LocalizationService.LanguageEnUs, StringComparison.OrdinalIgnoreCase);
    }

    private void LanguageSegmentButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _closed) return;
        var tag = (sender as ToggleButton)?.Tag as string;
        var language = LocalizationService.NormalizeAppLanguage(tag);
        SelectLanguageOption(language);

        _host.Config.Current.AppLanguage = language;
        _host.Config.Save();
        LocalizationService.SetLanguage(language);
    }

    private async void AutoStartToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _closed) return;

        var opVersion = Interlocked.Increment(ref _autostartQueryVersion);
        var desired = AutoStartToggle.IsOn;
        AutoStartToggle.IsEnabled = false;
        AutoStartLoadingRing.Visibility = Visibility.Visible;
        AutoStartLoadingRing.IsActive = true;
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
                StatusMessage?.Invoke(LocalizationService.T("Settings.AutoStartToggleFailed"));
            }
            else
            {
                _host.Config.Current.AutoStart = desired;
                _host.Config.Save();
                StatusMessage?.Invoke(LocalizationService.T(desired ? "Settings.AutoStartEnabled" : "Settings.AutoStartDisabled"));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"设置开机自启失败：{ex.Message}");
            if (!_closed && opVersion == _autostartQueryVersion)
            {
                _loading = true;
                AutoStartToggle.IsOn = !desired;
                _loading = false;
                StatusMessage?.Invoke(LocalizationService.T("Settings.AutoStartToggleFailed"));
            }
        }
        finally
        {
            if (!_closed && opVersion == _autostartQueryVersion)
            {
                AutoStartLoadingRing.IsActive = false;
                AutoStartLoadingRing.Visibility = Visibility.Collapsed;
                AutoStartToggle.IsEnabled = true;
            }
        }
    }

    private void LogToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _closed) return;
        _host.Config.Current.EnableLog = LogToggle.IsOn;
        _host.Config.Save();
        AppLogger.SetEnabled(LogToggle.IsOn);
        StatusMessage?.Invoke(LocalizationService.T(LogToggle.IsOn ? "Settings.LogEnabled" : "Settings.LogDisabled"));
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
                ? LocalizationService.Format("Settings.BackupSuccessSkipped", manifest.SkippedLargeFiles.Count)
                : string.Empty;
            StatusMessage?.Invoke(LocalizationService.Format("Settings.BackupSuccess", manifest.CopiedCount, skipped));
        }
        catch (Exception ex)
        {
            AppLogger.Info($"手动备份桌面失败：{ex.Message}");
            if (!_closed)
            {
                StatusMessage?.Invoke(LocalizationService.T("Settings.BackupFailed"));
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
            // 备份目录被替换成目录联接时不在链接目标里创建目录
            if (IconFileMover.IsPathChainFreeOfLinks(AppPaths.Backups))
            {
                Directory.CreateDirectory(AppPaths.Backups);
            }
        }
        catch
        {
            // 目录创建失败交由 OpenDirectory 提示
        }
        OpenDirectory(AppPaths.Backups);
    }

    private void OpenLatestAutoBackupButton_Click(object sender, RoutedEventArgs e)
    {
        var path = _host.Icons?.LatestChangeBackupDirectory;
        if (!string.IsNullOrWhiteSpace(path)) OpenDirectory(path);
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
                StatusMessage?.Invoke(LocalizationService.Format("Settings.DirNotFound", path));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"打开目录失败：{ex.Message}");
            StatusMessage?.Invoke(LocalizationService.T("Settings.OpenDirFailed"));
        }
    }

    private void CheckUpdateButton_Click(object sender, RoutedEventArgs e) => CheckUpdateRequested?.Invoke();

    private void InstallUpdateButton_Click(object sender, RoutedEventArgs e) => InstallUpdateRequested?.Invoke();
}
