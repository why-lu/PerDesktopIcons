using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PerDesktopIcons.Models;
using PerDesktopIcons.Native;
using PerDesktopIcons.Services;
using Windows.Foundation;

namespace PerDesktopIcons.Views;

/// <summary>桌面壁纸页：顶部 16:9 沉浸式英雄预览卡 + 四源 SelectorBar 淡入切换 + 带悬停放大与生效角标的响应壁纸墙。</summary>
public sealed partial class WallpaperTab : UserControl
{
    private readonly AppHost _host = App.Host;
    private IntPtr _ownerHwnd;
    private bool _bingCacheLoaded;
    private string _currentKey = string.Empty;
    private string _desktopDisplayName = "当前桌面";
    private List<WallpaperItem> _systemItems = new();
    private List<WallpaperItem> _weItems = new();
    private List<WallpaperItem> _livelyItems = new();
    private List<WallpaperItem> _frameRustItems = new();
    private List<WallpaperItem> _bingItems = new();
    private ActiveWallpaperHero _currentHero = new(WallpaperHeroSource.None, "系统默认", "未设置独立壁纸", string.Empty, string.Empty);

    private bool _suppressStaticToggle;
    private bool _suppressWeToggle;
    private bool _suppressLivelyToggle;
    private bool _suppressFrameRustToggle;
    private bool _suppressSystemSelection;
    private bool _suppressWeSelection;
    private bool _suppressLivelySelection;
    private bool _suppressFrameRustSelection;
    private bool _suppressBingSelection;

    private int _heroVersion;
    private int _systemVersion;
    private int _weVersion;
    private int _livelyVersion;
    private int _frameRustVersion;
    private int _bingVersion;
    private bool _closed;

    private string ActiveDesktopKey => string.IsNullOrEmpty(_currentKey) ? _host.Desktops.CurrentKey : _currentKey;

    public event Action<string>? StatusMessage;

    public WallpaperTab()
    {
        InitializeComponent();
        LocalizationService.LanguageChanged += OnLanguageChanged;
        ApplyLocalization();
    }

    public void OnHostClosed()
    {
        _closed = true;
        LocalizationService.LanguageChanged -= OnLanguageChanged;
        Interlocked.Increment(ref _heroVersion);
        Interlocked.Increment(ref _systemVersion);
        Interlocked.Increment(ref _weVersion);
        Interlocked.Increment(ref _livelyVersion);
        Interlocked.Increment(ref _frameRustVersion);
        Interlocked.Increment(ref _bingVersion);
    }

    private void OnLanguageChanged()
    {
        if (_closed) return;
        // 静态文案立即刷新；当前页签完整刷新由 MainWindow 的 LoadState 统一触发，
        // 隐藏时避免重复扫描系统/WE/Lively/frame-rust 壁纸库。
        ApplyLocalization();
    }

    public void ApplyLocalization()
    {
        WallpaperPageTitle.Text = LocalizationService.T("Wallpaper.Title");
        WallpaperPageSubtitle.Text = LocalizationService.T("Wallpaper.Subtitle");
        WallpaperSwitchLabel.Text = LocalizationService.T("Wallpaper.SwitchWithDesktop");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(WallpaperToggle, LocalizationService.T("Wallpaper.SwitchWithDesktopName"));

        PickWallpaperText.Text = LocalizationService.T("Wallpaper.PickLocal");
        ClearWallpaperButton.Content = LocalizationService.T("Wallpaper.ClearCurrent");

        SystemSourceItem.Text = LocalizationService.T("Wallpaper.SourceSystem");
        WeSourceItem.Text = LocalizationService.T("Wallpaper.SourceWe");
        LivelySourceItem.Text = LocalizationService.T("Wallpaper.SourceLively");
        FrameRustSourceItem.Text = LocalizationService.T("Wallpaper.SourceFrameRust");
        BingSourceItem.Text = LocalizationService.T("Wallpaper.SourceBing");

        SystemHintText.Text = LocalizationService.T("Wallpaper.SystemHint");
        SystemScanningText.Text = LocalizationService.T("Wallpaper.SystemScanning");
        SystemEmptyTitleText.Text = LocalizationService.T("Wallpaper.SystemEmptyTitle");
        SystemEmptySubtitleText.Text = LocalizationService.T("Wallpaper.SystemEmptySubtitle");

        WeSyncTitleText.Text = LocalizationService.T("Wallpaper.WeSyncTitle");
        WeClearButton.Content = LocalizationService.T("Wallpaper.WeClear");
        WeSyncToggle.OnContent = LocalizationService.T("Common.Enabled");
        WeSyncToggle.OffContent = LocalizationService.T("Common.Disabled");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(WeSyncToggle, LocalizationService.T("Wallpaper.WeSyncName"));
        WeScanningText.Text = LocalizationService.T("Wallpaper.WeScanning");

        LivelySyncTitleText.Text = LocalizationService.T("Wallpaper.LivelySyncTitle");
        LivelyClearButton.Content = LocalizationService.T("Wallpaper.LivelyClear");
        LivelySyncToggle.OnContent = LocalizationService.T("Common.Enabled");
        LivelySyncToggle.OffContent = LocalizationService.T("Common.Disabled");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LivelySyncToggle, LocalizationService.T("Wallpaper.LivelySyncName"));
        LivelyScanningText.Text = LocalizationService.T("Wallpaper.LivelyScanning");

        FrameRustSyncTitleText.Text = LocalizationService.T("Wallpaper.FrameRustSyncTitle");
        FrameRustClearButton.Content = LocalizationService.T("Wallpaper.FrameRustClear");
        FrameRustSyncToggle.OnContent = LocalizationService.T("Common.Enabled");
        FrameRustSyncToggle.OffContent = LocalizationService.T("Common.Disabled");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(FrameRustSyncToggle, LocalizationService.T("Wallpaper.FrameRustSyncName"));
        FrameRustScanningText.Text = LocalizationService.T("Wallpaper.FrameRustScanning");

        BingFetchButtonText.Text = LocalizationService.T("Wallpaper.BingFetch");
        BingCacheHintText.Text = LocalizationService.Format("Wallpaper.BingCacheHint", AppPaths.BingWallpapers);
        BingErrorBar.Title = LocalizationService.T("Wallpaper.BingErrorTitle");
        BingRetryButton.Content = LocalizationService.T("Common.Retry");
        BingEmptyTitleText.Text = LocalizationService.T("Wallpaper.BingEmptyTitle");
        BingEmptySubtitleText.Text = LocalizationService.T("Wallpaper.BingEmptySubtitle");
    }

    public void Initialize(IntPtr ownerHwnd) => _ownerHwnd = ownerHwnd;

    public void RefreshState(string currentKey, string? desktopDisplayName = null)
    {
        _currentKey = currentKey;
        _desktopDisplayName = string.IsNullOrWhiteSpace(desktopDisplayName)
            ? LocalizationService.T("Desktop.CurrentDesktop")
            : desktopDisplayName;

        _suppressStaticToggle = true;
        WallpaperToggle.IsOn = _host.Config.Current.EnableDesktopWallpaper;
        _suppressStaticToggle = false;

        HeroDesktopLabel.Text = LocalizationService.Format("Wallpaper.HeroDesktopLabel", _desktopDisplayName);

        _ = RefreshHeroAsync();
        _ = LoadSystemWallpapersAsync(currentKey);
        _ = LoadWeStatusAsync(currentKey);
        _ = LoadLivelyStatusAsync(currentKey);
        _ = LoadFrameRustStatusAsync(currentKey);
        if (_bingCacheLoaded)
        {
            _ = LoadBingCachedAsync();
        }
    }

    private void SourceSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var selected = sender.SelectedItem;
        SystemPanel.Visibility = ReferenceEquals(selected, SystemSourceItem) ? Visibility.Visible : Visibility.Collapsed;
        WePanel.Visibility = ReferenceEquals(selected, WeSourceItem) ? Visibility.Visible : Visibility.Collapsed;
        LivelyPanel.Visibility = ReferenceEquals(selected, LivelySourceItem) ? Visibility.Visible : Visibility.Collapsed;
        FrameRustPanel.Visibility = ReferenceEquals(selected, FrameRustSourceItem) ? Visibility.Visible : Visibility.Collapsed;
        BingPanel.Visibility = ReferenceEquals(selected, BingSourceItem) ? Visibility.Visible : Visibility.Collapsed;

        UIElement activePanel = ReferenceEquals(selected, WeSourceItem) ? WePanel
            : ReferenceEquals(selected, LivelySourceItem) ? LivelyPanel
            : ReferenceEquals(selected, FrameRustSourceItem) ? FrameRustPanel
            : ReferenceEquals(selected, BingSourceItem) ? BingPanel
            : SystemPanel;
        MotionHelper.AnimateFadeIn(activePanel, MotionHelper.MicroMs);

        if (ReferenceEquals(selected, BingSourceItem) && !_bingCacheLoaded)
        {
            _bingCacheLoaded = true;
            _ = LoadBingCachedAsync();
        }
    }

    // ---------------------------------------------------------------- 壁纸卡片微交互

    private void TileClipHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement fe)
        {
            fe.Clip = new RectangleGeometry
            {
                Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height)
            };
        }
    }

    private void TileZoomTarget_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe)
        {
            MotionHelper.BindCenterPoint(fe);
        }
    }

    private void WallpaperTile_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject root && FindNamedDescendant<FrameworkElement>(root, "TileZoomTarget") is FrameworkElement target)
        {
            MotionHelper.AnimateScale(target, 1.035f, MotionHelper.HoverZoomMs);
        }
    }

    private void WallpaperTile_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject root && FindNamedDescendant<FrameworkElement>(root, "TileZoomTarget") is FrameworkElement target)
        {
            MotionHelper.AnimateScale(target, 1.0f, MotionHelper.HoverZoomMs);
        }
    }

    private static T? FindNamedDescendant<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && match.Name == name)
            {
                return match;
            }
            var nested = FindNamedDescendant<T>(child, name);
            if (nested is not null)
            {
                return nested;
            }
        }
        return null;
    }

    private static void MarkAppliedItems(IEnumerable<WallpaperItem> items, string? activePath)
    {
        foreach (var item in items)
        {
            item.IsApplied = !string.IsNullOrEmpty(activePath) &&
                             string.Equals(item.Path, activePath, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------------------------------------------------------------- Hero 预览卡

    private async Task RefreshHeroAsync()
    {
        var version = Interlocked.Increment(ref _heroVersion);
        var key = ActiveDesktopKey;
        var cfg = _host.Config.Current;

        var rawWePath = _host.Icons?.GetWeWallpaper(key);
        var wePath = !string.IsNullOrEmpty(rawWePath) && File.Exists(rawWePath) ? rawWePath : null;
        var weMatch = wePath is not null
            ? _weItems.FirstOrDefault(i => string.Equals(i.Path, wePath, StringComparison.OrdinalIgnoreCase))
            : null;

        var rawLivelyPath = _host.Icons?.GetLivelyWallpaper(key);
        var livelyPath = !string.IsNullOrEmpty(rawLivelyPath) && (Directory.Exists(rawLivelyPath) || File.Exists(rawLivelyPath))
            ? rawLivelyPath
            : null;
        var livelyMatch = livelyPath is not null
            ? _livelyItems.FirstOrDefault(i => string.Equals(i.Path, livelyPath, StringComparison.OrdinalIgnoreCase))
            : null;

        var rawFrameRustPath = _host.Icons?.GetFrameRustWallpaper(key);
        var frameRustPath = !string.IsNullOrEmpty(rawFrameRustPath) &&
                            (Directory.Exists(rawFrameRustPath) || File.Exists(rawFrameRustPath))
            ? rawFrameRustPath
            : null;
        var frameRustMatch = frameRustPath is not null
            ? _frameRustItems.FirstOrDefault(i => string.Equals(i.Path, frameRustPath, StringComparison.OrdinalIgnoreCase))
            : null;

        var rawStaticPath = _host.Icons?.GetWallpaper(key);
        var staticPath = !string.IsNullOrEmpty(rawStaticPath) && WallpaperService.IsValidImage(rawStaticPath)
            ? rawStaticPath
            : null;

        var hero = UiStateMath.ResolveActiveWallpaperHero(
            enableWe: cfg.EnableWallpaperEngineSync,
            wePath: wePath,
            weName: weMatch?.FileName,
            wePreviewPath: weMatch is null ? null : (string.IsNullOrEmpty(weMatch.PreviewPath) ? weMatch.Path : weMatch.PreviewPath),
            enableLively: cfg.EnableLivelySync,
            livelyPath: livelyPath,
            livelyName: livelyMatch?.FileName,
            livelyPreviewPath: livelyMatch is null ? null : (string.IsNullOrEmpty(livelyMatch.PreviewPath) ? livelyMatch.Path : livelyMatch.PreviewPath),
            enableStatic: cfg.EnableDesktopWallpaper,
            staticPath: staticPath,
            bingCacheDir: AppPaths.BingWallpapers,
            enableFrameRust: cfg.EnableFrameRustSync,
            frameRustPath: frameRustPath,
            frameRustName: frameRustMatch?.FileName,
            frameRustPreviewPath: frameRustMatch is null ? null : (string.IsNullOrEmpty(frameRustMatch.PreviewPath) ? frameRustMatch.Path : frameRustMatch.PreviewPath));

        _currentHero = hero;
        HeroDesktopLabel.Text = UiStateMath.FormatHeroDesktopLabel(_desktopDisplayName, hero.Source, cfg.EnableDesktopWallpaper);
        HeroSourceBadgeText.Text = hero.SourceBadge;
        HeroTitleText.Text = hero.DisplayName;
        HeroPlaceholderText.Text = UiStateMath.ResolveHeroPlaceholderText(hero.Source);
        HeroPathText.Text = string.IsNullOrEmpty(hero.FilePath)
            ? LocalizationService.T("Wallpaper.HeroDefaultPath")
            : hero.FilePath;
        ToolTipService.SetToolTip(HeroPathText, string.IsNullOrEmpty(hero.FilePath) ? null : hero.FilePath);
        ClearWallpaperButton.IsEnabled = hero.Source != WallpaperHeroSource.None;

        if (string.IsNullOrEmpty(hero.PreviewPath))
        {
            HeroPreviewBrush.ImageSource = null;
            HeroPreviewRect.Visibility = Visibility.Collapsed;
            HeroBackdropBrush.ImageSource = null;
            HeroBackdropRect.Visibility = Visibility.Collapsed;
            HeroPlaceholder.Visibility = Visibility.Visible;
            return;
        }

        var thumb = await WallpaperService.GetThumbnailAsync(hero.PreviewPath, 432, 243);
        if (_closed || version != _heroVersion)
        {
            return;
        }

        if (thumb is not null)
        {
            HeroPreviewBrush.ImageSource = thumb;
            HeroPreviewRect.Visibility = Visibility.Visible;
            HeroBackdropBrush.ImageSource = thumb;
            HeroBackdropRect.Visibility = Visibility.Visible;
            HeroPlaceholder.Visibility = Visibility.Collapsed;
            MotionHelper.AnimateFadeIn(HeroPreviewRect, MotionHelper.PanelMs);
        }
        else
        {
            HeroPreviewBrush.ImageSource = null;
            HeroPreviewRect.Visibility = Visibility.Collapsed;
            HeroBackdropBrush.ImageSource = null;
            HeroBackdropRect.Visibility = Visibility.Collapsed;
            HeroPlaceholder.Visibility = Visibility.Visible;
        }
    }

    private void WallpaperToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressStaticToggle) return;
        _host.Config.Current.EnableDesktopWallpaper = WallpaperToggle.IsOn;
        _host.Config.Save();
        if (WallpaperToggle.IsOn)
        {
            _host.Icons?.ApplyCurrentWallpaper(forceCloseDynamic: true);
        }
        else
        {
            var original = _host.Config.Current.OriginalWallpaper;
            if (!string.IsNullOrEmpty(original))
            {
                WallpaperService.Set(original);
            }
            _host.Icons?.ApplyCurrentWallpaper();
        }
        _ = RefreshHeroAsync();
    }

    private void PickWallpaperButton_Click(object sender, RoutedEventArgs e)
    {
        var filter = LocalizationService.T("Wallpaper.OpenDialogFilter");
        var path = NativeMethods.ShowOpenFileDialog(_ownerHwnd, LocalizationService.T("Wallpaper.OpenDialogTitle"), filter);
        if (string.IsNullOrWhiteSpace(path) || !WallpaperService.IsValidImage(path))
        {
            return;
        }
        ApplyStaticWallpaperSelection(path);
    }

    private void ClearWallpaperButton_Click(object sender, RoutedEventArgs e)
    {
        var key = ActiveDesktopKey;
        switch (_currentHero.Source)
        {
            case WallpaperHeroSource.WallpaperEngine:
                _host.Icons?.SetWeWallpaper(key, null);
                _suppressWeSelection = true;
                WeWallpaperGrid.SelectedItem = null;
                _suppressWeSelection = false;
                MarkAppliedItems(_weItems, null);
                StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.WeCleared"));
                break;

            case WallpaperHeroSource.LivelyWallpaper:
                _host.Icons?.SetLivelyWallpaper(key, null);
                _suppressLivelySelection = true;
                LivelyWallpaperGrid.SelectedItem = null;
                _suppressLivelySelection = false;
                MarkAppliedItems(_livelyItems, null);
                StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.LivelyCleared"));
                break;

            case WallpaperHeroSource.FrameRust:
                _host.Icons?.SetFrameRustWallpaper(key, null);
                _suppressFrameRustSelection = true;
                FrameRustWallpaperGrid.SelectedItem = null;
                _suppressFrameRustSelection = false;
                MarkAppliedItems(_frameRustItems, null);
                StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.FrameRustCleared"));
                break;

            case WallpaperHeroSource.StaticImage:
            case WallpaperHeroSource.BingDaily:
                _host.Icons?.SetWallpaper(key, null);
                SyncStaticGridSelections(null);
                StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.StaticCleared"));
                break;

            default:
                return;
        }
        _ = RefreshHeroAsync();
    }

    private void ApplyStaticWallpaperSelection(string path)
    {
        var key = ActiveDesktopKey;
        var wasEnabled = _host.Config.Current.EnableDesktopWallpaper;
        if (!wasEnabled)
        {
            _host.Config.Current.EnableDesktopWallpaper = true;
        }
        if (_host.Icons?.SetWallpaper(key, path) == true)
        {
            SyncStaticGridSelections(path);
            ClearWeGridSelection();
            ClearLivelyGridSelection();
            ClearFrameRustGridSelection();
            if (!wasEnabled)
            {
                _suppressStaticToggle = true;
                WallpaperToggle.IsOn = true;
                _suppressStaticToggle = false;
            }
            _ = RefreshHeroAsync();
            StatusMessage?.Invoke(LocalizationService.Format("Wallpaper.Status.StaticSet", Path.GetFileName(path)));
        }
        else if (!wasEnabled)
        {
            _host.Config.Current.EnableDesktopWallpaper = false;
        }
    }

    /// <summary>同步系统壁纸与 Bing 网格的选中项和生效角标。</summary>
    private void SyncStaticGridSelections(string? path)
    {
        MarkAppliedItems(_systemItems, path);
        MarkAppliedItems(_bingItems, path);

        _suppressSystemSelection = true;
        SystemWallpaperGrid.SelectedItem = string.IsNullOrEmpty(path)
            ? null
            : _systemItems.FirstOrDefault(w => string.Equals(w.Path, path, StringComparison.OrdinalIgnoreCase));
        _suppressSystemSelection = false;

        _suppressBingSelection = true;
        BingWallpaperGrid.SelectedItem = string.IsNullOrEmpty(path)
            ? null
            : _bingItems.FirstOrDefault(w => string.Equals(w.Path, path, StringComparison.OrdinalIgnoreCase));
        _suppressBingSelection = false;
    }

    private void ClearWeGridSelection()
    {
        MarkAppliedItems(_weItems, null);
        _suppressWeSelection = true;
        WeWallpaperGrid.SelectedItem = null;
        _suppressWeSelection = false;
    }

    private void ClearLivelyGridSelection()
    {
        MarkAppliedItems(_livelyItems, null);
        _suppressLivelySelection = true;
        LivelyWallpaperGrid.SelectedItem = null;
        _suppressLivelySelection = false;
    }

    private void ClearFrameRustGridSelection()
    {
        MarkAppliedItems(_frameRustItems, null);
        _suppressFrameRustSelection = true;
        FrameRustWallpaperGrid.SelectedItem = null;
        _suppressFrameRustSelection = false;
    }

    // ---------------------------------------------------------------- 系统自带壁纸

    private void SystemWallpaperGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSystemSelection || SystemWallpaperGrid.SelectedItem is not WallpaperItem item) return;
        ApplyStaticWallpaperSelection(item.Path);
    }

    private async Task LoadSystemWallpapersAsync(string currentKey)
    {
        var version = Interlocked.Increment(ref _systemVersion);
        if (_systemItems.Count == 0)
        {
            SystemLoadingPanel.Visibility = Visibility.Visible;
            SystemEmptyPanel.Visibility = Visibility.Collapsed;
        }

        try
        {
            var items = await Task.Run(() => WallpaperService.GetSystemWallpapers()
                .Select(p => new WallpaperItem
                {
                    Path = p,
                    FileName = Path.GetFileName(p),
                })
                .ToList());
            if (_closed || version != _systemVersion) return;

            SystemLoadingPanel.Visibility = Visibility.Collapsed;
            _systemItems = items;

            var current = _host.Icons?.GetWallpaper(currentKey);
            MarkAppliedItems(_systemItems, current);

            _suppressSystemSelection = true;
            SystemWallpaperGrid.ItemsSource = items;
            SystemWallpaperGrid.SelectedItem = string.IsNullOrEmpty(current)
                ? null
                : items.FirstOrDefault(w => string.Equals(w.Path, current, StringComparison.OrdinalIgnoreCase));
            _suppressSystemSelection = false;

            var hasItems = items.Count > 0;
            SystemWallpaperGrid.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
            SystemEmptyPanel.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;

            foreach (var item in items)
            {
                if (_closed || version != _systemVersion) return;
                var thumb = await WallpaperService.GetThumbnailAsync(item.Path, 240, 135);
                if (_closed || version != _systemVersion) return;
                item.Preview = thumb;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"加载系统壁纸列表失败：{ex.Message}");
            if (!_closed && version == _systemVersion)
            {
                SystemLoadingPanel.Visibility = Visibility.Collapsed;
                SystemEmptyPanel.Visibility = _systemItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    // ---------------------------------------------------------------- Wallpaper Engine

    private async Task LoadWeStatusAsync(string currentKey)
    {
        var version = Interlocked.Increment(ref _weVersion);
        if (_weItems.Count == 0)
        {
            WeLoadingPanel.Visibility = Visibility.Visible;
            WeEmptyPanel.Visibility = Visibility.Collapsed;
            WeWallpaperGrid.Visibility = Visibility.Collapsed;
        }

        try
        {
            var (installed, items) = await Task.Run(() =>
            {
                var dir = WallpaperEngineService.FindInstallDir();
                var list = dir is null ? new List<WallpaperItem>() : WallpaperEngineService.ListWallpaperItems().ToList();
                return (dir, list);
            });
            if (_closed || version != _weVersion) return;

            WeLoadingPanel.Visibility = Visibility.Collapsed;

            if (installed is null)
            {
                _weItems = new List<WallpaperItem>();
                WeStatusText.Text = LocalizationService.T("Wallpaper.WeNotDetected");
                WeSyncToggle.IsEnabled = false;
                WeClearButton.IsEnabled = false;
                WeWallpaperGrid.Visibility = Visibility.Collapsed;
                WeEmptyTitle.Text = LocalizationService.T("Wallpaper.WeEmptyTitle");
                WeEmptySubtitle.Text = LocalizationService.T("Wallpaper.WeEmptySubtitle");
                WeEmptyPanel.Visibility = Visibility.Visible;
                return;
            }

            WeStatusText.Text = LocalizationService.Format("Wallpaper.WeInstalled", installed);
            WeSyncToggle.IsEnabled = true;
            WeClearButton.IsEnabled = true;

            _suppressWeToggle = true;
            WeSyncToggle.IsOn = _host.Config.Current.EnableWallpaperEngineSync;
            _suppressWeToggle = false;

            _weItems = items;
            var selected = _host.Icons?.GetWeWallpaper(currentKey);
            MarkAppliedItems(_weItems, selected);

            _suppressWeSelection = true;
            WeWallpaperGrid.ItemsSource = items;

            var hasItems = items.Count > 0;
            WeWallpaperGrid.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
            WeEmptyPanel.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
            if (!hasItems)
            {
                WeEmptyTitle.Text = LocalizationService.T("Wallpaper.WeNoItemsTitle");
                WeEmptySubtitle.Text = LocalizationService.T("Wallpaper.WeNoItemsSubtitle");
            }

            WeWallpaperGrid.SelectedItem = string.IsNullOrEmpty(selected)
                ? null
                : items.FirstOrDefault(d => string.Equals(d.Path, selected, StringComparison.OrdinalIgnoreCase));
            _suppressWeSelection = false;

            _ = RefreshHeroAsync();

            foreach (var item in items)
            {
                if (_closed || version != _weVersion) return;
                var previewFile = string.IsNullOrEmpty(item.PreviewPath) ? item.Path : item.PreviewPath;
                var thumb = await WallpaperService.GetThumbnailAsync(previewFile, 240, 135);
                if (_closed || version != _weVersion) return;
                item.Preview = thumb;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"加载 Wallpaper Engine 状态失败：{ex.Message}");
            if (!_closed && version == _weVersion)
            {
                WeLoadingPanel.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void WeSyncToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressWeToggle) return;
        _host.Config.Current.EnableWallpaperEngineSync = WeSyncToggle.IsOn;
        _host.Config.Save();
        _host.Icons?.ApplyCurrentWallpaper(forceCloseDynamic: WeSyncToggle.IsOn);
        _ = RefreshHeroAsync();
    }

    private void WeWallpaperGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressWeSelection || WeWallpaperGrid.SelectedItem is not WallpaperItem item) return;
        var key = ActiveDesktopKey;
        var wasEnabled = _host.Config.Current.EnableWallpaperEngineSync;
        if (!wasEnabled)
        {
            _host.Config.Current.EnableWallpaperEngineSync = true;
        }
        if (_host.Icons?.SetWeWallpaper(key, item.Path) == true)
        {
            MarkAppliedItems(_weItems, item.Path);
            SyncStaticGridSelections(null);
            ClearLivelyGridSelection();
            ClearFrameRustGridSelection();
            if (!wasEnabled)
            {
                _suppressWeToggle = true;
                WeSyncToggle.IsOn = true;
                _suppressWeToggle = false;
            }
            _ = RefreshHeroAsync();
            StatusMessage?.Invoke(LocalizationService.Format("Wallpaper.Status.WeSet", item.FileName));
        }
        else if (!wasEnabled)
        {
            _host.Config.Current.EnableWallpaperEngineSync = false;
        }
    }

    private void WeClearButton_Click(object sender, RoutedEventArgs e)
    {
        var key = ActiveDesktopKey;
        _host.Icons?.SetWeWallpaper(key, null);
        _suppressWeSelection = true;
        WeWallpaperGrid.SelectedItem = null;
        _suppressWeSelection = false;
        MarkAppliedItems(_weItems, null);
        _ = RefreshHeroAsync();
        StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.WeCleared"));
    }

    // ---------------------------------------------------------------- Lively Wallpaper

    private async Task LoadLivelyStatusAsync(string currentKey)
    {
        var version = Interlocked.Increment(ref _livelyVersion);
        if (_livelyItems.Count == 0)
        {
            LivelyLoadingPanel.Visibility = Visibility.Visible;
            LivelyEmptyPanel.Visibility = Visibility.Collapsed;
            LivelyWallpaperGrid.Visibility = Visibility.Collapsed;
        }

        try
        {
            var (installed, items) = await Task.Run(() =>
            {
                var dir = LivelyWallpaperService.FindInstallDir();
                var list = dir is null ? new List<WallpaperItem>() : LivelyWallpaperService.ListWallpaperItems().ToList();
                return (dir, list);
            });
            if (_closed || version != _livelyVersion) return;

            LivelyLoadingPanel.Visibility = Visibility.Collapsed;

            if (installed is null)
            {
                _livelyItems = new List<WallpaperItem>();
                LivelyStatusText.Text = LocalizationService.T("Wallpaper.LivelyNotDetected");
                LivelySyncToggle.IsEnabled = false;
                LivelyClearButton.IsEnabled = false;
                LivelyWallpaperGrid.Visibility = Visibility.Collapsed;
                LivelyEmptyTitle.Text = LocalizationService.T("Wallpaper.LivelyEmptyTitle");
                LivelyEmptySubtitle.Text = LocalizationService.T("Wallpaper.LivelyEmptySubtitle");
                LivelyEmptyPanel.Visibility = Visibility.Visible;
                return;
            }

            LivelyStatusText.Text = LocalizationService.Format("Wallpaper.LivelyInstalled", installed);
            LivelySyncToggle.IsEnabled = true;
            LivelyClearButton.IsEnabled = true;

            _suppressLivelyToggle = true;
            LivelySyncToggle.IsOn = _host.Config.Current.EnableLivelySync;
            _suppressLivelyToggle = false;

            _livelyItems = items;
            var selected = _host.Icons?.GetLivelyWallpaper(currentKey);
            MarkAppliedItems(_livelyItems, selected);

            _suppressLivelySelection = true;
            LivelyWallpaperGrid.ItemsSource = items;

            var hasItems = items.Count > 0;
            LivelyWallpaperGrid.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
            LivelyEmptyPanel.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
            if (!hasItems)
            {
                LivelyEmptyTitle.Text = LocalizationService.T("Wallpaper.LivelyNoItemsTitle");
                LivelyEmptySubtitle.Text = LocalizationService.T("Wallpaper.LivelyNoItemsSubtitle");
            }

            LivelyWallpaperGrid.SelectedItem = string.IsNullOrEmpty(selected)
                ? null
                : items.FirstOrDefault(d => string.Equals(d.Path, selected, StringComparison.OrdinalIgnoreCase));
            _suppressLivelySelection = false;

            _ = RefreshHeroAsync();

            foreach (var item in items)
            {
                if (_closed || version != _livelyVersion) return;
                var previewFile = string.IsNullOrEmpty(item.PreviewPath) ? item.Path : item.PreviewPath;
                var thumb = await WallpaperService.GetThumbnailAsync(previewFile, 240, 135);
                if (_closed || version != _livelyVersion) return;
                item.Preview = thumb;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"加载 Lively 状态失败：{ex.Message}");
            if (!_closed && version == _livelyVersion)
            {
                LivelyLoadingPanel.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void LivelySyncToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressLivelyToggle) return;
        _host.Config.Current.EnableLivelySync = LivelySyncToggle.IsOn;
        _host.Config.Save();
        _host.Icons?.ApplyCurrentWallpaper(forceCloseDynamic: LivelySyncToggle.IsOn);
        _ = RefreshHeroAsync();
    }

    private void LivelyWallpaperGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLivelySelection || LivelyWallpaperGrid.SelectedItem is not WallpaperItem item) return;
        var key = ActiveDesktopKey;
        var wasEnabled = _host.Config.Current.EnableLivelySync;
        if (!wasEnabled)
        {
            _host.Config.Current.EnableLivelySync = true;
        }
        if (_host.Icons?.SetLivelyWallpaper(key, item.Path) == true)
        {
            MarkAppliedItems(_livelyItems, item.Path);
            SyncStaticGridSelections(null);
            ClearWeGridSelection();
            ClearFrameRustGridSelection();
            if (!wasEnabled)
            {
                _suppressLivelyToggle = true;
                LivelySyncToggle.IsOn = true;
                _suppressLivelyToggle = false;
            }
            _ = RefreshHeroAsync();
            StatusMessage?.Invoke(LocalizationService.Format("Wallpaper.Status.LivelySet", item.FileName));
        }
        else if (!wasEnabled)
        {
            _host.Config.Current.EnableLivelySync = false;
        }
    }

    private void LivelyClearButton_Click(object sender, RoutedEventArgs e)
    {
        var key = ActiveDesktopKey;
        _host.Icons?.SetLivelyWallpaper(key, null);
        _suppressLivelySelection = true;
        LivelyWallpaperGrid.SelectedItem = null;
        _suppressLivelySelection = false;
        MarkAppliedItems(_livelyItems, null);
        _ = RefreshHeroAsync();
        StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.LivelyCleared"));
    }


    // ---------------------------------------------------------------- frame-rust

    private async Task LoadFrameRustStatusAsync(string currentKey)
    {
        var version = Interlocked.Increment(ref _frameRustVersion);
        if (_frameRustItems.Count == 0)
        {
            FrameRustLoadingPanel.Visibility = Visibility.Visible;
            FrameRustEmptyPanel.Visibility = Visibility.Collapsed;
            FrameRustWallpaperGrid.Visibility = Visibility.Collapsed;
        }

        try
        {
            var (installed, items) = await Task.Run(() =>
            {
                var dir = FrameRustWallpaperService.FindInstallDir();
                var list = dir is null ? new List<WallpaperItem>() : FrameRustWallpaperService.ListWallpaperItems().ToList();
                return (dir, list);
            });
            if (_closed || version != _frameRustVersion) return;

            FrameRustLoadingPanel.Visibility = Visibility.Collapsed;

            if (installed is null)
            {
                _frameRustItems = new List<WallpaperItem>();
                FrameRustStatusText.Text = LocalizationService.T("Wallpaper.FrameRustNotDetected");
                FrameRustSyncToggle.IsEnabled = false;
                FrameRustClearButton.IsEnabled = false;
                FrameRustWallpaperGrid.Visibility = Visibility.Collapsed;
                FrameRustEmptyTitle.Text = LocalizationService.T("Wallpaper.FrameRustEmptyTitle");
                FrameRustEmptySubtitle.Text = LocalizationService.T("Wallpaper.FrameRustEmptySubtitle");
                FrameRustEmptyPanel.Visibility = Visibility.Visible;
                return;
            }

            FrameRustStatusText.Text = LocalizationService.Format("Wallpaper.FrameRustInstalled", installed);
            FrameRustSyncToggle.IsEnabled = true;
            FrameRustClearButton.IsEnabled = true;

            _suppressFrameRustToggle = true;
            FrameRustSyncToggle.IsOn = _host.Config.Current.EnableFrameRustSync;
            _suppressFrameRustToggle = false;

            _frameRustItems = items;
            var selected = _host.Icons?.GetFrameRustWallpaper(currentKey);
            MarkAppliedItems(_frameRustItems, selected);

            _suppressFrameRustSelection = true;
            FrameRustWallpaperGrid.ItemsSource = items;

            var hasItems = items.Count > 0;
            FrameRustWallpaperGrid.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
            FrameRustEmptyPanel.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
            if (!hasItems)
            {
                FrameRustEmptyTitle.Text = LocalizationService.T("Wallpaper.FrameRustNoItemsTitle");
                FrameRustEmptySubtitle.Text = LocalizationService.T("Wallpaper.FrameRustNoItemsSubtitle");
            }

            FrameRustWallpaperGrid.SelectedItem = string.IsNullOrEmpty(selected)
                ? null
                : items.FirstOrDefault(d => string.Equals(d.Path, selected, StringComparison.OrdinalIgnoreCase));
            _suppressFrameRustSelection = false;

            _ = RefreshHeroAsync();

            foreach (var item in items)
            {
                if (_closed || version != _frameRustVersion) return;
                var previewFile = string.IsNullOrEmpty(item.PreviewPath) ? item.Path : item.PreviewPath;
                var thumb = await WallpaperService.GetThumbnailAsync(previewFile, 240, 135);
                if (_closed || version != _frameRustVersion) return;
                item.Preview = thumb;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"加载 frame-rust 状态失败：{ex.Message}");
            if (!_closed && version == _frameRustVersion)
            {
                FrameRustLoadingPanel.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void FrameRustSyncToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressFrameRustToggle) return;
        _host.Config.Current.EnableFrameRustSync = FrameRustSyncToggle.IsOn;
        _host.Config.Save();
        _host.Icons?.ApplyCurrentWallpaper(forceCloseDynamic: FrameRustSyncToggle.IsOn);
        _ = RefreshHeroAsync();
    }

    private void FrameRustWallpaperGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressFrameRustSelection || FrameRustWallpaperGrid.SelectedItem is not WallpaperItem item) return;
        var key = ActiveDesktopKey;
        var wasEnabled = _host.Config.Current.EnableFrameRustSync;
        if (!wasEnabled)
        {
            _host.Config.Current.EnableFrameRustSync = true;
        }
        if (_host.Icons?.SetFrameRustWallpaper(key, item.Path) == true)
        {
            MarkAppliedItems(_frameRustItems, item.Path);
            SyncStaticGridSelections(null);
            ClearWeGridSelection();
            ClearLivelyGridSelection();
            if (!wasEnabled)
            {
                _suppressFrameRustToggle = true;
                FrameRustSyncToggle.IsOn = true;
                _suppressFrameRustToggle = false;
            }
            _ = RefreshHeroAsync();
            StatusMessage?.Invoke(LocalizationService.Format("Wallpaper.Status.FrameRustSet", item.FileName));
        }
        else if (!wasEnabled)
        {
            _host.Config.Current.EnableFrameRustSync = false;
        }
    }

    private void FrameRustClearButton_Click(object sender, RoutedEventArgs e)
    {
        var key = ActiveDesktopKey;
        _host.Icons?.SetFrameRustWallpaper(key, null);
        _suppressFrameRustSelection = true;
        FrameRustWallpaperGrid.SelectedItem = null;
        _suppressFrameRustSelection = false;
        MarkAppliedItems(_frameRustItems, null);
        _ = RefreshHeroAsync();
        StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.FrameRustCleared"));
    }

    // ---------------------------------------------------------------- Bing 每日壁纸

    private async void BingRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        BingRefreshButton.IsEnabled = false;
        BingErrorBar.IsOpen = false;
        BingLoadingRing.Visibility = Visibility.Visible;
        BingLoadingRing.IsActive = true;
        BingStatusText.Text = LocalizationService.T("Wallpaper.BingFetching");
        try
        {
            var protectedPaths = _host.Config.Current.DesktopWallpapers.Values.ToList();
            // 启动时记录的原始系统壁纸也可能来自 Bing 缓存（用户原本就用 Bing 壁纸）：
            // 不加入保护会在缓存超过 40 张时被清理，退出恢复原壁纸时路径已失效。
            var originalWallpaper = _host.Config.Current.OriginalWallpaper;
            if (!string.IsNullOrEmpty(originalWallpaper))
            {
                protectedPaths.Add(originalWallpaper);
            }
            var (fresh, error) = await BingWallpaperService.FetchResultAsync(8, protectedPaths);
            if (_closed) return;
            await LoadBingCachedAsync(fresh: fresh);
            if (_closed) return;
            if (!string.IsNullOrEmpty(error))
            {
                BingStatusText.Text = LocalizationService.T("Wallpaper.BingCachedFallback");
                BingErrorBar.Message = LocalizationService.Format("Wallpaper.BingErrorMessage", error);
                BingErrorBar.IsOpen = true;
                StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.BingFailed"));
            }
            else
            {
                StatusMessage?.Invoke(LocalizationService.Format("Wallpaper.Status.BingFetched", fresh.Count));
            }
        }
        catch (Exception ex)
        {
            if (_closed) return;
            BingStatusText.Text = LocalizationService.T("Wallpaper.BingFetchFailed");
            BingErrorBar.Message = LocalizationService.Format("Wallpaper.BingErrorMessage", ex.Message);
            BingErrorBar.IsOpen = true;
            StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.BingFailed"));
        }
        finally
        {
            if (!_closed)
            {
                BingLoadingRing.IsActive = false;
                BingLoadingRing.Visibility = Visibility.Collapsed;
                BingRefreshButton.IsEnabled = true;
            }
        }
    }

    private async Task LoadBingCachedAsync(IEnumerable<WallpaperItem>? fresh = null)
    {
        try
        {
            await LoadBingCachedCoreAsync(fresh);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"加载 Bing 壁纸缓存失败：{ex.Message}");
        }
    }

    private async Task LoadBingCachedCoreAsync(IEnumerable<WallpaperItem>? fresh = null)
    {
        var version = Interlocked.Increment(ref _bingVersion);
        var freshList = fresh?.ToList();
        var all = await Task.Run(() =>
        {
            var cache = new List<WallpaperItem>();
            if (Directory.Exists(BingWallpaperService.CacheDirectory))
            {
                foreach (var f in Directory.GetFiles(BingWallpaperService.CacheDirectory, "bing_*.jpg")
                             .OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    cache.Add(new WallpaperItem
                    {
                        Path = f,
                        FileName = Path.GetFileNameWithoutExtension(f),
                        PreviewPath = f,
                    });
                }
            }
            return (freshList ?? Enumerable.Empty<WallpaperItem>())
                .Concat(cache)
                .GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
        });
        if (_closed || version != _bingVersion) return;

        _bingItems = all;
        var current = _host.Icons?.GetWallpaper(ActiveDesktopKey);
        MarkAppliedItems(_bingItems, current);

        _suppressBingSelection = true;
        BingWallpaperGrid.ItemsSource = all;
        BingWallpaperGrid.SelectedItem = string.IsNullOrEmpty(current)
            ? null
            : all.FirstOrDefault(w => string.Equals(w.Path, current, StringComparison.OrdinalIgnoreCase));
        _suppressBingSelection = false;

        var hasItems = all.Count > 0;
        BingWallpaperGrid.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        BingEmptyPanel.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        BingStatusText.Text = hasItems
            ? LocalizationService.Format("Wallpaper.BingCachedCount", all.Count)
            : LocalizationService.T("Wallpaper.BingNoCache");

        foreach (var item in all)
        {
            if (_closed || version != _bingVersion) return;
            var thumb = await WallpaperService.GetThumbnailAsync(item.PreviewPath, 240, 135);
            if (_closed || version != _bingVersion) return;
            item.Preview = thumb;
        }
    }

    private void BingWallpaperGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressBingSelection || BingWallpaperGrid.SelectedItem is not WallpaperItem item) return;
        ApplyStaticWallpaperSelection(item.Path);
    }
}
