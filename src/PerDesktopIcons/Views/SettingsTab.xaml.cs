using System.Diagnostics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PerDesktopIcons.Models;
using PerDesktopIcons.Services;
using Windows.System;
using Windows.UI.Core;
using Microsoft.UI.Text;

namespace PerDesktopIcons.Views;

/// <summary>设置与关于页：SettingsCard 质感行、三段式主题即时切换、全局快捷键、折叠诊断存储与应用更新。</summary>
public sealed partial class SettingsTab : UserControl
{
    private readonly AppHost _host = App.Host;
    private bool _loading = true;
    private bool _closed;
    private bool _autostartInitialized;
    private int _autostartQueryVersion;
    private bool _hotkeyDialogOpen;
    private ContentDialog? _hotkeyDialog;
    private bool _backupRunning;
    private string _autostartCaptionKey = "Settings.AutoStartCaption";
    private IReadOnlyList<HotkeyDisplayItem> _hotkeyItems = Array.Empty<HotkeyDisplayItem>();

    public event Action<string>? ThemeChanged;
    public event Action? HotkeysChanged;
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
        ToolTipService.SetToolTip(StoragePathText, AppPaths.DesktopIcons);
        LocalizationService.LanguageChanged += OnLanguageChanged;
        ApplyLocalization();
    }

    public void OnHostClosed()
    {
        _closed = true;
        LocalizationService.LanguageChanged -= OnLanguageChanged;
        Interlocked.Increment(ref _autostartQueryVersion);
        var dialog = _hotkeyDialog;
        _hotkeyDialog = null;
        _hotkeyDialogOpen = false;
        if (dialog is not null)
        {
            try { dialog.Hide(); } catch { }
        }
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
        AutoStartCaptionText.Text = LocalizationService.T(_autostartCaptionKey);
        AutoStartToggle.OnContent = LocalizationService.T("Common.On");
        AutoStartToggle.OffContent = LocalizationService.T("Common.Off");

        ThemeTitleText.Text = LocalizationService.T("Settings.Theme");
        ThemeCaptionText.Text = LocalizationService.T("Settings.ThemeCaption");
        ThemeSystemText.Text = LocalizationService.T("Settings.ThemeSystem");
        ThemeLightText.Text = LocalizationService.T("Settings.ThemeLight");
        ThemeDarkText.Text = LocalizationService.T("Settings.ThemeDark");

        LanguageTitleText.Text = LocalizationService.T("Settings.Language");
        LanguageCaptionText.Text = LocalizationService.T("Settings.LanguageCaption");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LanguageComboBox, LocalizationService.T("Settings.Language"));
        RefreshLanguageOptions();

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
        BackupNowButton.Content = LocalizationService.T(_backupRunning ? "Settings.BackupRunning" : "Settings.BackupNow");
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

        RefreshLanguageOptions();

        RefreshHotkeysList();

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

    private int CurrentDesktopActionCount() =>
        HotkeyMath.NormalizeDesktopActionCount(_host.Desktops.GetDesktopIds().Count);

    private void RefreshHotkeysList()
    {
        var desktopCount = CurrentDesktopActionCount();
        var items = UiStateMath.BuildHotkeyDisplayItems(
            _host.Config.Current.HotkeyBindings,
            _host.Tray?.FailedHotkeys,
            _host.Config.Current.Hotkeys,
            desktopCount);
        // 每次状态刷新都重建 ItemsSource 会让正在用键盘浏览的焦点与悬停高亮丢失；
        // 仅在显示内容真的变化时才替换列表。
        if (HotkeyItemsEqual(_hotkeyItems, items))
        {
            return;
        }
        _hotkeyItems = items;
        HotkeysList.ItemsSource = items;
    }

    private static bool HotkeyItemsEqual(IReadOnlyList<HotkeyDisplayItem> a, IReadOnlyList<HotkeyDisplayItem> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i].ActionKey, b[i].ActionKey, StringComparison.Ordinal) ||
                !string.Equals(a[i].Description, b[i].Description, StringComparison.Ordinal) ||
                !string.Equals(a[i].ShortcutLabel, b[i].ShortcutLabel, StringComparison.Ordinal) ||
                a[i].IsConflicted != b[i].IsConflicted ||
                a[i].IsCustomized != b[i].IsCustomized)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>从全局警告条跳转到设置页时，把“全局快捷键”列表滚动到可见区域。</summary>
    public void BringHotkeysIntoView()
    {
        if (_closed) return;
        try
        {
            HotkeysList.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true });
        }
        catch (Exception ex)
        {
            AppLogger.Info($"滚动到快捷键区域失败：{ex.Message}");
        }
    }

    private async void HotkeyEditButton_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _hotkeyDialogOpen) return;
        if ((sender as FrameworkElement)?.DataContext is not HotkeyDisplayItem item) return;
        var action = HotkeyMath.FindAction(item.ActionKey);
        if (action is null || XamlRoot is null) return;
        try
        {
            await ShowHotkeyEditorAsync(action);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"打开快捷键编辑器失败：{ex.Message}");
            StatusMessage?.Invoke(LocalizationService.T("Settings.HotkeyUnavailable"));
        }
    }

    /// <summary>
    /// 快捷键录制对话框：捕获新组合键 → 检查合法性与冲突 → 在 TrayHost 中即时重新注册 →
    /// 注册成功后才写入配置；注册失败保留原快捷键并允许用户重试或取消。
    /// </summary>
    private async Task ShowHotkeyEditorAsync(HotkeyActionDefinition action)
    {
        var desktopCount = CurrentDesktopActionCount();
        var effective = HotkeyMath.ResolveBindings(
            _host.Config.Current.HotkeyBindings, _host.Config.Current.Hotkeys, desktopCount);
        if (!effective.TryGetValue(action.ActionKey, out var original))
        {
            original = HotkeyMath.CreateDefault(action.ActionKey);
        }
        var defaultBinding = HotkeyMath.CreateDefault(action.ActionKey);
        var description = HotkeyMath.DescribeAction(action);
        HotkeyBinding? candidate = original;
        HotkeyBinding? applied = null;

        var captureBox = new TextBox
        {
            IsReadOnly = true,
            IsSpellCheckEnabled = false,
            AcceptsReturn = false,
            Text = HotkeyMath.FormatBinding(original),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 15,
            TextAlignment = TextAlignment.Center,
            MinHeight = 44,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var hintBlock = new TextBlock
        {
            Text = LocalizationService.T("Settings.HotkeyDialog.Hint"),
            Opacity = 0.72,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        var errorBar = new InfoBar
        {
            Severity = InfoBarSeverity.Error,
            IsClosable = false,
            IsOpen = false,
        };
        var resetButton = new Button
        {
            Content = LocalizationService.T("Settings.HotkeyRestoreDefault"),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var panel = new StackPanel { Spacing = 10, MinWidth = 360 };
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.Format("Settings.HotkeyDialog.Header", description),
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(captureBox);
        panel.Children.Add(hintBlock);
        panel.Children.Add(errorBar);
        panel.Children.Add(resetButton);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            FlowDirection = LocalizationService.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Title = LocalizationService.T("Settings.HotkeyDialog.Title"),
            Content = panel,
            PrimaryButtonText = LocalizationService.T("Settings.HotkeySave"),
            CloseButtonText = LocalizationService.T("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };

        void ShowError(string? message)
        {
            errorBar.IsOpen = !string.IsNullOrEmpty(message);
            errorBar.Message = message ?? string.Empty;
        }

        void SetCandidate(HotkeyBinding? binding, string? error)
        {
            candidate = binding is not null && HotkeyMath.IsAcceptableGlobalBinding(binding)
                ? HotkeyMath.Normalize(binding)
                : null;
            if (binding is not null)
            {
                captureBox.Text = HotkeyMath.FormatBinding(binding);
            }
            ShowError(error);
            dialog.IsPrimaryButtonEnabled = candidate is not null;
        }

        // 校验并应用当前候选绑定；返回 true 表示可以关闭对话框（未修改也视为成功）。
        bool SaveCandidate()
        {
            var chosen = candidate;
            if (chosen is null || !HotkeyMath.IsAcceptableGlobalBinding(chosen))
            {
                return false;
            }
            var conflictKey = HotkeyMath.FindConflict(effective, action.ActionKey, chosen);
            if (conflictKey is not null)
            {
                ShowError(DuplicateMessage(conflictKey));
                return false;
            }
            if (HotkeyMath.AreEqual(chosen, original))
            {
                return true; // 未修改，直接关闭
            }
            var tray = _host.Tray;
            var reason = string.Empty;
            if (tray is null || !tray.TryChangeHotkey(action.ActionKey, chosen, out reason))
            {
                ShowError(reason == "occupied"
                    ? LocalizationService.Format("Settings.HotkeyDialog.RegisterFailed", HotkeyMath.FormatBinding(chosen))
                    : LocalizationService.T("Settings.HotkeyUnavailable"));
                return false;
            }

            // 注册成功后才写入配置：与默认一致则删除自定义项，保持配置整洁；
            // 同时清理旧版 Hotkeys 中该动作的条目，避免旧值继续参与解析。
            if (HotkeyMath.AreEqual(chosen, defaultBinding))
            {
                _host.Config.Current.HotkeyBindings.Remove(action.ActionKey);
            }
            else
            {
                _host.Config.Current.HotkeyBindings[action.ActionKey] = chosen;
            }
            _host.Config.Current.Hotkeys.Remove(action.ActionKey);
            _host.Config.Save();
            applied = chosen;
            return true;
        }

        captureBox.PreviewKeyDown += (_, args) =>
        {
            if (_closed) return;
            var key = (int)args.Key;
            if (key == 0) return;
            var modifiers = GetCurrentHotkeyModifiers();
            if (key == 0x1B && modifiers == 0)
            {
                // 未按修饰键的 Esc：取消对话框
                args.Handled = true;
                dialog.Hide();
                return;
            }
            if (key == 0x0D && modifiers == 0)
            {
                // 未按修饰键的 Enter：候选有效时等同点击“保存”（带修饰键的 Ctrl+Enter 等仍按组合键录制）
                args.Handled = true;
                if (candidate is not null && SaveCandidate())
                {
                    dialog.Hide();
                }
                return;
            }
            if (key == 0x09 && (modifiers & ~HotkeyMath.ModShift) == 0)
            {
                // 不按其它修饰键的 Tab / Shift+Tab 保留焦点导航，键盘用户可切到“恢复默认 / 保存 / 取消”
                return;
            }
            args.Handled = true;

            if (HotkeyMath.IsModifierKey(key))
            {
                // 只按下了修饰键：预览修饰键，等待主键
                var preview = HotkeyMath.FormatModifiers(modifiers);
                captureBox.Text = string.IsNullOrEmpty(preview)
                    ? LocalizationService.T("Settings.HotkeyDialog.PressKeys")
                    : preview + "+…";
                candidate = null;
                dialog.IsPrimaryButtonEnabled = false;
                ShowError(null);
                return;
            }

            var pressed = new HotkeyBinding { Modifiers = modifiers, VirtualKey = key };
            if (!HotkeyMath.IsSupportedVirtualKey(key))
            {
                SetCandidate(null, LocalizationService.T("Settings.HotkeyDialog.UnsupportedKey"));
                captureBox.Text = HotkeyMath.FormatBinding(pressed);
                return;
            }
            if (!HotkeyMath.IsAcceptableGlobalBinding(pressed))
            {
                SetCandidate(null, LocalizationService.T("Settings.HotkeyDialog.NeedModifier"));
                captureBox.Text = HotkeyMath.FormatBinding(pressed);
                return;
            }
            var normalized = HotkeyMath.Normalize(pressed)!;
            var conflictKey = HotkeyMath.FindConflict(effective, action.ActionKey, normalized);
            if (conflictKey is not null)
            {
                SetCandidate(null, DuplicateMessage(conflictKey));
                captureBox.Text = HotkeyMath.FormatBinding(normalized);
                return;
            }
            SetCandidate(normalized, null);
        };

        resetButton.Click += (_, _) =>
        {
            // 恢复默认但暂不关闭对话框；点击“保存”后才会应用。按钮会抢走焦点，处理完要还给录制框。
            var conflictKey = HotkeyMath.FindConflict(effective, action.ActionKey, defaultBinding);
            if (conflictKey is not null)
            {
                SetCandidate(null, DuplicateMessage(conflictKey));
                captureBox.Text = HotkeyMath.FormatBinding(defaultBinding);
            }
            else
            {
                SetCandidate(defaultBinding, null);
            }
            try { captureBox.Focus(FocusState.Programmatic); } catch { }
        };

        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (!SaveCandidate())
            {
                args.Cancel = true;
            }
        };

        dialog.Opened += (_, _) =>
        {
            // 录制期间挂起全局热键，保证按下已注册组合时按键进入录制框而不是直接触发动作
            try
            {
                _host.Tray?.SuspendHotKeys();
            }
            catch (Exception ex)
            {
                AppLogger.Info($"挂起全局热键失败：{ex.Message}");
            }
            try
            {
                captureBox.Focus(FocusState.Programmatic);
                captureBox.SelectAll();
            }
            catch
            {
                // 聚焦失败不影响按键捕获
            }
        };

        _hotkeyDialogOpen = true;
        _hotkeyDialog = dialog;
        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"显示快捷键编辑对话框失败：{ex.Message}");
        }
        finally
        {
            _hotkeyDialog = null;
            _hotkeyDialogOpen = false;
            // 无论正常保存、取消还是窗口被关闭，都必须恢复全局热键注册
            try
            {
                _host.Tray?.ResumeHotKeys();
            }
            catch (Exception ex)
            {
                AppLogger.Info($"恢复全局热键失败：{ex.Message}");
            }
        }

        if (_closed)
        {
            return;
        }
        RefreshHotkeysList();
        // 恢复热键后“被占用”清单可能变化（例如探测通过但恢复瞬间被其他程序抢占），
        // 因此即使未修改也通知主窗口重新读取失败清单以刷新提示条与快捷键标签。
        HotkeysChanged?.Invoke();
        if (applied is not null)
        {
            StatusMessage?.Invoke(LocalizationService.Format(
                "Settings.HotkeyChanged", description, HotkeyMath.FormatBinding(applied)));
        }
    }

    private static string DuplicateMessage(string conflictActionKey)
    {
        var other = HotkeyMath.FindAction(conflictActionKey);
        return LocalizationService.Format(
            "Settings.HotkeyDialog.Duplicate",
            other is not null ? HotkeyMath.DescribeAction(other) : conflictActionKey);
    }

    private static int GetCurrentHotkeyModifiers()
    {
        var modifiers = 0;
        if (IsAnyHotkeyKeyDown(VirtualKey.Control, VirtualKey.LeftControl, VirtualKey.RightControl))
        {
            modifiers |= HotkeyMath.ModControl;
        }
        if (IsAnyHotkeyKeyDown(VirtualKey.Menu, VirtualKey.LeftMenu, VirtualKey.RightMenu))
        {
            modifiers |= HotkeyMath.ModAlt;
        }
        if (IsAnyHotkeyKeyDown(VirtualKey.Shift, VirtualKey.LeftShift, VirtualKey.RightShift))
        {
            modifiers |= HotkeyMath.ModShift;
        }
        if (IsAnyHotkeyKeyDown(VirtualKey.LeftWindows, VirtualKey.RightWindows))
        {
            modifiers |= HotkeyMath.ModWin;
        }
        return modifiers;
    }

    private static bool IsAnyHotkeyKeyDown(params VirtualKey[] keys)
    {
        foreach (var key in keys)
        {
            var state = InputKeyboardSource.GetKeyStateForCurrentThread(key);
            if ((state & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down)
            {
                return true;
            }
        }
        return false;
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
        // 尚无恢复快照时禁用“打开最新操作快照”，避免点击后毫无反馈
        OpenLatestAutoBackupButton.IsEnabled = manifest is not null;
    }

    private async Task LoadAutostartStateAsync()
    {
        var version = Interlocked.Increment(ref _autostartQueryVersion);
        AutoStartLoadingRing.Visibility = Visibility.Visible;
        AutoStartLoadingRing.IsActive = true;
        AutoStartToggle.IsEnabled = false;
        SetAutoStartCaption("Settings.AutoStartQuerying");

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
            SetAutoStartCaption("Settings.AutoStartCaption");
        }
        catch (Exception ex)
        {
            AppLogger.Info($"查询开机自启状态失败：{ex.Message}");
            if (!_closed && version == _autostartQueryVersion)
            {
                SetAutoStartCaption("Settings.AutoStartQueryFailed");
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

    /// <summary>记录开机自启说明当前所处的状态（查询中/正常/失败），语言切换后按状态重新本地化。</summary>
    private void SetAutoStartCaption(string localizationKey)
    {
        _autostartCaptionKey = localizationKey;
        AutoStartCaptionText.Text = LocalizationService.T(localizationKey);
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

    private bool _updatingLanguageCombo;

    /// <summary>重建语言下拉框选项（系统语言 + 全部内置语言，使用各语言母语名称）。</summary>
    private void RefreshLanguageOptions()
    {
        if (_closed) return;
        var normalized = LocalizationService.NormalizeAppLanguage(_host.Config.Current.AppLanguage);
        _updatingLanguageCombo = true;
        try
        {
            var items = new List<ComboBoxItem>
            {
                new() { Content = LocalizationService.T("Settings.LanguageSystem"), Tag = LocalizationService.LanguageSystem },
            };
            foreach (var language in LocalizationService.SupportedLanguages)
            {
                items.Add(new ComboBoxItem { Content = language.NativeName, Tag = language.Code });
            }
            LanguageComboBox.ItemsSource = items;
            LanguageComboBox.SelectedItem = items.FirstOrDefault(item =>
                string.Equals(item.Tag as string, normalized, StringComparison.OrdinalIgnoreCase)) ?? items[0];
        }
        finally
        {
            _updatingLanguageCombo = false;
        }
    }

    private void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _closed || _updatingLanguageCombo) return;
        if (LanguageComboBox.SelectedItem is not ComboBoxItem item || item.Tag is not string code) return;
        var language = LocalizationService.NormalizeAppLanguage(code);
        _host.Config.Current.AppLanguage = language;
        _host.Config.Save();
        // 延后到当前 SelectionChanged 返回后再切换语言并重建列表，避免在下拉框自身事件中重置 ItemsSource
        try
        {
            if (DispatcherQueue.TryEnqueue(() => LocalizationService.SetLanguage(language)))
            {
                return;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"调度语言切换失败：{ex.Message}");
        }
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
        // 日志与配置同目录：优先在资源管理器中选中 app.log，方便直接打开排障
        var logPath = Path.Combine(_host.Config.ConfigDirectory, "app.log");
        if (File.Exists(logPath))
        {
            OpenDirectoryWithSelection(logPath);
            return;
        }
        OpenDirectory(_host.Config.ConfigDirectory);
    }

    private async void BackupNowButton_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || !BackupNowButton.IsEnabled || _backupRunning) return;
        _backupRunning = true;
        BackupNowButton.IsEnabled = false;
        BackupNowButton.Content = LocalizationService.T("Settings.BackupRunning");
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
            _backupRunning = false;
            if (!_closed)
            {
                BackupNowButton.Content = LocalizationService.T("Settings.BackupNow");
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
        if (string.IsNullOrWhiteSpace(path))
        {
            StatusMessage?.Invoke(LocalizationService.T("Settings.NoAutoBackupYet"));
            return;
        }
        OpenDirectory(path);
    }

    private void OpenDirectoryWithSelection(string filePath)
    {
        try
        {
            var psi = new ProcessStartInfo("explorer.exe")
            {
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("/select,");
            psi.ArgumentList.Add(filePath);
            using var _ = Process.Start(psi);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"定位文件失败：{ex.Message}");
            OpenDirectory(Path.GetDirectoryName(filePath) ?? _host.Config.ConfigDirectory);
        }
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
