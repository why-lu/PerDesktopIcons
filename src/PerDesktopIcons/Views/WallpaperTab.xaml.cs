using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PerDesktopIcons.Models;
using PerDesktopIcons.Native;
using PerDesktopIcons.Services;
using Windows.Foundation;

namespace PerDesktopIcons.Views;

/// <summary>桌面壁纸页：顶部 16:9 沉浸式英雄预览卡 + 多源 SelectorBar 淡入切换 + 带悬停放大与生效角标的响应壁纸墙。</summary>
public sealed partial class WallpaperTab : UserControl
{
    private readonly AppHost _host = App.Host;
    private IntPtr _ownerHwnd;
    private bool _bingCacheLoaded;
    private bool _bingFetching;
    private string _currentKey = string.Empty;
    private string _desktopDisplayName = "当前桌面";
    private List<WallpaperItem> _systemItems = new();
    private List<WallpaperItem> _customItems = new();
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
    private bool _suppressCustomSelection;
    private bool _suppressWeSelection;
    private bool _suppressLivelySelection;
    private bool _suppressFrameRustSelection;
    private bool _suppressBingSelection;

    private int _heroVersion;
    private int _systemVersion;
    private int _customVersion;
    private int _weVersion;
    private int _livelyVersion;
    private int _frameRustVersion;
    private int _bingVersion;
    private bool _closed;
    private bool _customBusy;
    private bool _customLoaded;
    private bool _systemLoaded;
    private bool _weLoaded;
    private bool _livelyLoaded;
    private bool _frameRustLoaded;
    private bool _bingLoadedOnce;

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
        Interlocked.Increment(ref _customVersion);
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
        // 复用中的壁纸条目不会重建，需要主动通知其本地化提示文本（如“已生效”角标）刷新
        foreach (var item in _systemItems) item.NotifyLocalizationChanged();
        foreach (var item in _customItems) item.NotifyLocalizationChanged();
        foreach (var item in _weItems) item.NotifyLocalizationChanged();
        foreach (var item in _livelyItems) item.NotifyLocalizationChanged();
        foreach (var item in _frameRustItems) item.NotifyLocalizationChanged();
        foreach (var item in _bingItems) item.NotifyLocalizationChanged();
    }

    /// <summary>列表扫描结果与现有条目路径顺序一致时复用旧条目，保留缩略图、滚动位置与焦点。</summary>
    private static bool SameWallpaperPaths(IReadOnlyList<WallpaperItem> existing, IReadOnlyList<WallpaperItem> incoming)
    {
        if (existing.Count != incoming.Count) return false;
        for (var i = 0; i < incoming.Count; i++)
        {
            if (!string.Equals(existing[i].Path, incoming[i].Path, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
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
        CustomSourceItem.Text = LocalizationService.T("Wallpaper.SourceCustom");
        CustomImportText.Text = LocalizationService.T("Wallpaper.CustomImport");
        CustomHintText.Text = LocalizationService.Format("Wallpaper.CustomHint", AppPaths.CustomWallpapers);
        ToolTipService.SetToolTip(CustomHintText, CustomHintText.Text);
        CustomScanningText.Text = LocalizationService.T("Wallpaper.CustomScanning");
        CustomEmptyTitleText.Text = LocalizationService.T("Wallpaper.CustomEmptyTitle");
        CustomEmptySubtitleText.Text = LocalizationService.T("Wallpaper.CustomEmptySubtitle");
        CustomCountText.Text = LocalizationService.Format("Wallpaper.CustomCount", _customItems.Count);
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
        ToolTipService.SetToolTip(BingCacheHintText, BingCacheHintText.Text);
        HeroPlaceholderText.Text = LocalizationService.T("Wallpaper.HeroPlaceholder");
        if (_currentHero.Source == WallpaperHeroSource.None)
        {
            HeroSourceBadgeText.Text = LocalizationService.T("Wallpaper.HeroDefaultBadge");
            HeroTitleText.Text = LocalizationService.T("Wallpaper.HeroDefaultTitle");
            HeroPathText.Text = LocalizationService.T("Wallpaper.HeroDefaultPath");
        }
        BingErrorBar.Title = LocalizationService.T("Wallpaper.BingErrorTitle");
        if (!_bingCacheLoaded)
        {
            BingStatusText.Text = LocalizationService.T("Wallpaper.BingReady");
        }
        BingRetryButton.Content = LocalizationService.T("Common.Retry");
        BingEmptyTitleText.Text = LocalizationService.T("Wallpaper.BingEmptyTitle");
        BingEmptySubtitleText.Text = LocalizationService.T("Wallpaper.BingEmptySubtitle");
        BingCacheScanningText.Text = LocalizationService.T("Wallpaper.BingScanning");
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
        _ = LoadCustomWallpapersAsync(currentKey);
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
        CustomPanel.Visibility = ReferenceEquals(selected, CustomSourceItem) ? Visibility.Visible : Visibility.Collapsed;
        WePanel.Visibility = ReferenceEquals(selected, WeSourceItem) ? Visibility.Visible : Visibility.Collapsed;
        LivelyPanel.Visibility = ReferenceEquals(selected, LivelySourceItem) ? Visibility.Visible : Visibility.Collapsed;
        FrameRustPanel.Visibility = ReferenceEquals(selected, FrameRustSourceItem) ? Visibility.Visible : Visibility.Collapsed;
        BingPanel.Visibility = ReferenceEquals(selected, BingSourceItem) ? Visibility.Visible : Visibility.Collapsed;

        UIElement activePanel = ReferenceEquals(selected, CustomSourceItem) ? CustomPanel
            : ReferenceEquals(selected, WeSourceItem) ? WePanel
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

    /// <summary>
    /// 复用旧条目时补齐尚未加载成功的缩略图（例如上一次加载被新的刷新打断），
    /// 避免跳过一次扫描后部分卡片一直空着。
    /// </summary>
    private static async Task FillMissingPreviewsAsync(
        IReadOnlyList<WallpaperItem> items,
        Func<WallpaperItem, string> resolvePreviewFile,
        Func<bool> isStale)
    {
        foreach (var item in items)
        {
            if (isStale()) return;
            if (item.Preview is not null) continue;
            var file = resolvePreviewFile(item);
            if (string.IsNullOrWhiteSpace(file)) continue;
            var thumb = await WallpaperService.GetThumbnailAsync(file, 240, 135);
            if (isStale()) return;
            item.Preview = thumb;
        }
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
        HeroSourceBadgeText.Text = hero.Source == WallpaperHeroSource.StaticImage &&
                                   CustomWallpaperService.IsPathInsideLibrary(hero.FilePath)
            ? LocalizationService.T("Wallpaper.HeroBadge.Custom")
            : hero.SourceBadge;
        // 自定义壁纸库中的文件带内部前缀（custom_），预览卡标题显示还原后的易读名称
        var heroTitle = hero.Source == WallpaperHeroSource.StaticImage &&
                        CustomWallpaperService.IsPathInsideLibrary(hero.FilePath)
            ? CustomWallpaperService.GetDisplayName(hero.FilePath)
            : hero.DisplayName;
        HeroTitleText.Text = heroTitle;
        ToolTipService.SetToolTip(HeroTitleText, heroTitle);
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
            // 缩略图与当前显示相同（例如仅文字/状态刷新）时不重复从头淡入，避免肉眼可见的闪烁
            var sameImage = ReferenceEquals(HeroPreviewBrush.ImageSource, thumb);
            var wasHidden = HeroPreviewRect.Visibility != Visibility.Visible;
            HeroPreviewBrush.ImageSource = thumb;
            HeroBackdropBrush.ImageSource = thumb;
            HeroPreviewRect.Visibility = Visibility.Visible;
            HeroBackdropRect.Visibility = Visibility.Visible;
            HeroPlaceholder.Visibility = Visibility.Collapsed;
            if (!sameImage || wasHidden)
            {
                MotionHelper.AnimateFadeIn(HeroPreviewRect, MotionHelper.PanelMs);
            }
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
        var enabled = WallpaperToggle.IsOn;
        _host.Config.Current.EnableDesktopWallpaper = enabled;
        _host.Config.Save();
        if (enabled)
        {
            _host.Icons?.ApplyCurrentWallpaper(forceCloseDynamic: true);
        }
        else
        {
            // 原壁纸恢复统一交给协调器在串行闸门内完成，避免与在途的动态壁纸任务交错导致恢复被覆盖
            _host.Icons?.ApplyCurrentWallpaper(restoreOriginalWhenStaticDisabled: true);
        }
        // 开关关闭时该来源不再生效：清掉“已生效”角标与选中；重新开启时按已保存配置恢复
        SyncStaticGridSelections(enabled ? _host.Icons?.GetWallpaper(ActiveDesktopKey) : null);
        _ = RefreshHeroAsync();
    }

    private async void PickWallpaperButton_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _customBusy) return;
        var desktopKey = ActiveDesktopKey;
        var filter = LocalizationService.T("Wallpaper.OpenDialogFilter");
        var path = NativeMethods.ShowOpenFileDialog(_ownerHwnd, LocalizationService.T("Wallpaper.OpenDialogTitle"), filter);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }
        if (!WallpaperService.IsValidImage(path))
        {
            // 通过“所有文件”选了非图片：给出明确反馈而不是静默无响应
            StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.CustomImportFailed"));
            return;
        }
        // 经“自定义壁纸库”导入后再应用：所选图片也会出现在“自定义壁纸”来源中，便于下次复用
        await ImportCustomWallpapersAsync(new[] { path }, applyFirst: true, expectedDesktopKey: desktopKey);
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

    /// <summary>把静态/Bing/自定义图片设为当前桌面壁纸；返回是否真正应用成功。</summary>
    private bool ApplyStaticWallpaperSelection(string path)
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
            return true;
        }
        if (!wasEnabled)
        {
            _host.Config.Current.EnableDesktopWallpaper = false;
        }
        // 应用失败时把网格选中项恢复到实际生效的壁纸，避免高亮停在未生效的卡片上
        SyncStaticGridSelections(_host.Icons?.GetWallpaper(key));
        StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.ApplyFailed"));
        return false;
    }

    /// <summary>同步系统壁纸、自定义壁纸与 Bing 网格的选中项和生效角标。</summary>
    private void SyncStaticGridSelections(string? path)
    {
        MarkAppliedItems(_systemItems, path);
        MarkAppliedItems(_customItems, path);
        MarkAppliedItems(_bingItems, path);

        _suppressSystemSelection = true;
        SystemWallpaperGrid.SelectedItem = string.IsNullOrEmpty(path)
            ? null
            : _systemItems.FirstOrDefault(w => string.Equals(w.Path, path, StringComparison.OrdinalIgnoreCase));
        _suppressSystemSelection = false;

        SelectCustomGridItem(path);

        _suppressBingSelection = true;
        BingWallpaperGrid.SelectedItem = string.IsNullOrEmpty(path)
            ? null
            : _bingItems.FirstOrDefault(w => string.Equals(w.Path, path, StringComparison.OrdinalIgnoreCase));
        _suppressBingSelection = false;
    }

    private void SelectCustomGridItem(string? path)
    {
        _suppressCustomSelection = true;
        CustomWallpaperGrid.SelectedItem = string.IsNullOrEmpty(path)
            ? null
            : _customItems.FirstOrDefault(w => string.Equals(w.Path, path, StringComparison.OrdinalIgnoreCase));
        _suppressCustomSelection = false;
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
        if (!_systemLoaded)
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

            _systemLoaded = true;
            SystemLoadingPanel.Visibility = Visibility.Collapsed;

            var current = _host.Icons?.GetWallpaper(currentKey);
            if (_systemItems.Count > 0 && SameWallpaperPaths(_systemItems, items))
            {
                // 列表未变：保留现有条目与缩略图，只同步选中项和生效角标，避免网格重建让滚动位置跳回顶部
                MarkAppliedItems(_systemItems, current);
                _suppressSystemSelection = true;
                SystemWallpaperGrid.SelectedItem = string.IsNullOrEmpty(current)
                    ? null
                    : _systemItems.FirstOrDefault(w => string.Equals(w.Path, current, StringComparison.OrdinalIgnoreCase));
                _suppressSystemSelection = false;
                await FillMissingPreviewsAsync(_systemItems, i => i.Path, () => _closed || version != _systemVersion);
                return;
            }

            _systemItems = items;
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
                _systemLoaded = true;
                SystemLoadingPanel.Visibility = Visibility.Collapsed;
                SystemEmptyPanel.Visibility = _systemItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    // ---------------------------------------------------------------- 自定义壁纸（用户导入）

    private void CustomWallpaperGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressCustomSelection || CustomWallpaperGrid.SelectedItem is not WallpaperItem item) return;
        ApplyStaticWallpaperSelection(item.Path);
    }

    private async Task LoadCustomWallpapersAsync(string currentKey)
    {
        var version = Interlocked.Increment(ref _customVersion);
        if (!_customLoaded)
        {
            CustomLoadingPanel.Visibility = Visibility.Visible;
            CustomEmptyPanel.Visibility = Visibility.Collapsed;
        }

        try
        {
            var items = await Task.Run(() => CustomWallpaperService.ListWallpaperPaths()
                .Select(p => new WallpaperItem
                {
                    Path = p,
                    FileName = CustomWallpaperService.GetDisplayName(p),
                    PreviewPath = p,
                })
                .ToList());
            if (_closed || version != _customVersion) return;

            _customLoaded = true;
            CustomLoadingPanel.Visibility = Visibility.Collapsed;
            CustomCountText.Text = LocalizationService.Format("Wallpaper.CustomCount", items.Count);

            var current = _host.Icons?.GetWallpaper(currentKey);
            if (_customItems.Count > 0 && SameWallpaperPaths(_customItems, items))
            {
                // 壁纸库未变：复用条目与缩略图，只同步选中项和生效角标
                MarkAppliedItems(_customItems, current);
                SelectCustomGridItem(current);
                await FillMissingPreviewsAsync(_customItems, i => i.Path, () => _closed || version != _customVersion);
                return;
            }

            _customItems = items;
            MarkAppliedItems(_customItems, current);

            _suppressCustomSelection = true;
            CustomWallpaperGrid.ItemsSource = items;

            var hasItems = items.Count > 0;
            CustomWallpaperGrid.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
            CustomEmptyPanel.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
            CustomWallpaperGrid.SelectedItem = string.IsNullOrEmpty(current)
                ? null
                : items.FirstOrDefault(w => string.Equals(w.Path, current, StringComparison.OrdinalIgnoreCase));
            _suppressCustomSelection = false;

            foreach (var item in items)
            {
                if (_closed || version != _customVersion) return;
                var thumb = await WallpaperService.GetThumbnailAsync(item.Path, 240, 135);
                if (_closed || version != _customVersion) return;
                item.Preview = thumb;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"加载自定义壁纸失败：{ex.Message}");
            if (!_closed && version == _customVersion)
            {
                CustomLoadingPanel.Visibility = Visibility.Collapsed;
                CustomEmptyPanel.Visibility = _customItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    private async void CustomImportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _customBusy) return;
        var paths = NativeMethods.ShowOpenFilesDialog(
            _ownerHwnd,
            LocalizationService.T("Wallpaper.ImportDialogTitle"),
            LocalizationService.T("Wallpaper.OpenDialogFilter"));
        if (paths.Count == 0 || _closed) return;
        await ImportCustomWallpapersAsync(paths, applyFirst: false);
    }

    /// <summary>
    /// 把指定图片复制进自定义壁纸库。applyFirst 为 true（英雄卡“选择本地图片…”）时把第一张应用到当前桌面；
    /// 仅导入（导入按钮/拖放）时不改动当前桌面已有壁纸与动态壁纸绑定，由用户点击卡片决定是否应用。
    /// </summary>
    private async Task ImportCustomWallpapersAsync(IReadOnlyList<string> sourcePaths, bool applyFirst, string? expectedDesktopKey = null)
    {
        if (_closed || _customBusy || sourcePaths.Count == 0) return;
        _customBusy = true;
        CustomImportButton.IsEnabled = false;
        PickWallpaperButton.IsEnabled = false;
        try
        {
            var result = await Task.Run(() => CustomWallpaperService.ImportFiles(sourcePaths));
            if (_closed) return;
            await LoadCustomWallpapersAsync(ActiveDesktopKey);
            if (_closed) return;
            if (result.Imported.Count > 0)
            {
                // 导入期间用户可能已用标题栏切到其它桌面：只在仍停留在原桌面时自动应用，避免误改新桌面
                var sameDesktop = expectedDesktopKey is null ||
                    string.Equals(ActiveDesktopKey, expectedDesktopKey, StringComparison.OrdinalIgnoreCase);
                var applied = applyFirst && sameDesktop && ApplyStaticWallpaperSelection(result.Imported[0]);
                var message = applied
                    ? LocalizationService.Format("Wallpaper.Status.CustomImported", result.Imported.Count)
                    : LocalizationService.Format("Wallpaper.Status.CustomImportedOnly", result.Imported.Count);
                if (result.Skipped > 0)
                {
                    message += LocalizationService.Format("Wallpaper.Status.CustomImportSkipped", result.Skipped);
                }
                StatusMessage?.Invoke(message);
            }
            else
            {
                StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.CustomImportFailed"));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"导入自定义壁纸异常：{ex.Message}");
            if (!_closed)
            {
                StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.CustomImportFailed"));
            }
        }
        finally
        {
            _customBusy = false;
            if (!_closed)
            {
                CustomImportButton.IsEnabled = true;
                PickWallpaperButton.IsEnabled = true;
            }
        }
    }

    private void CustomPanel_DragOver(object sender, DragEventArgs e)
    {
        var accept = !_closed && !_customBusy &&
                     e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems);
        e.AcceptedOperation = accept
            ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy
            : Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
        if (accept)
        {
            e.DragUIOverride.Caption = LocalizationService.T("Wallpaper.DragCaption");
            e.DragUIOverride.IsCaptionVisible = true;
        }
    }

    private async void CustomPanel_Drop(object sender, DragEventArgs e)
    {
        if (_closed || _customBusy ||
            !e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
        {
            return;
        }
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var files = items.OfType<Windows.Storage.StorageFile>()
                .Select(f => f.Path)
                .Where(CustomWallpaperService.IsSupportedExtension)
                .ToList();
            if (_closed) return;
            if (files.Count == 0)
            {
                StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.CustomImportFailed"));
                return;
            }
            await ImportCustomWallpapersAsync(files, applyFirst: false);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"拖入自定义壁纸失败：{ex.Message}");
            if (!_closed)
            {
                StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.CustomImportFailed"));
            }
        }
    }

    private async void CustomTileDeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _customBusy) return;
        if ((sender as FrameworkElement)?.DataContext is not WallpaperItem item) return;
        var xamlRoot = XamlRoot;
        if (xamlRoot is null) return;

        var used = _host.Icons?.CountDesktopsUsingWallpaper(item.Path) ?? 0;
        var inUseSuffix = used > 0 ? LocalizationService.Format("Wallpaper.CustomDeleteInUse", used) : string.Empty;
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = ActualTheme,
            FlowDirection = LocalizationService.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Title = LocalizationService.T("Wallpaper.CustomDeleteTitle"),
            Content = LocalizationService.Format("Wallpaper.CustomDeleteContent", item.FileName, inUseSuffix),
            PrimaryButtonText = LocalizationService.T("Wallpaper.CustomDeleteConfirm"),
            CloseButtonText = LocalizationService.T("Common.Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        ContentDialogResult result;
        try
        {
            result = await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"显示删除自定义壁纸确认框失败：{ex.Message}");
            return;
        }
        if (result != ContentDialogResult.Primary || _closed) return;

        _customBusy = true;
        CustomImportButton.IsEnabled = false;
        PickWallpaperButton.IsEnabled = false;
        try
        {
            var outcome = _host.Icons?.RemoveCustomWallpaper(item.Path) ?? (Deleted: false, ClearedDesktops: 0, CurrentDesktopAffected: false);
            if (!outcome.Deleted)
            {
                // 文件可能已在外部被删除或已被占用：刷新列表自愈，再提示失败
                await LoadCustomWallpapersAsync(ActiveDesktopKey);
                if (!_closed)
                {
                    StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.CustomDeleteFailed"));
                }
                return;
            }
            await LoadCustomWallpapersAsync(ActiveDesktopKey);
            if (_closed) return;
            _ = RefreshHeroAsync();
            StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.CustomDeleted"));
        }
        catch (Exception ex)
        {
            AppLogger.Info($"删除自定义壁纸异常：{ex.Message}");
            if (!_closed)
            {
                try { await LoadCustomWallpapersAsync(ActiveDesktopKey); } catch { }
                if (!_closed)
                {
                    StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.CustomDeleteFailed"));
                }
            }
        }
        finally
        {
            _customBusy = false;
            if (!_closed)
            {
                CustomImportButton.IsEnabled = true;
                PickWallpaperButton.IsEnabled = true;
            }
        }
    }

    // ---------------------------------------------------------------- Wallpaper Engine

    private async Task LoadWeStatusAsync(string currentKey)
    {
        var version = Interlocked.Increment(ref _weVersion);
        if (!_weLoaded)
        {
            WeStatusText.Text = LocalizationService.T("Wallpaper.Detecting");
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

            _weLoaded = true;
            WeLoadingPanel.Visibility = Visibility.Collapsed;

            if (installed is null)
            {
                _weItems = new List<WallpaperItem>();
                WeStatusText.Text = LocalizationService.T("Wallpaper.WeNotDetected");
                WeSyncToggle.IsEnabled = false;
                WeClearButton.IsEnabled = false;
                WeWallpaperGrid.ItemsSource = null;
                WeWallpaperGrid.Visibility = Visibility.Collapsed;
                WeEmptyTitle.Text = LocalizationService.T("Wallpaper.WeEmptyTitle");
                WeEmptySubtitle.Text = LocalizationService.T("Wallpaper.WeEmptySubtitle");
                WeEmptyPanel.Visibility = Visibility.Visible;
                // 引擎被卸载后英雄卡需重新裁决（回退到其他已启用来源或系统默认）
                _ = RefreshHeroAsync();
                return;
            }

            WeStatusText.Text = LocalizationService.Format("Wallpaper.WeInstalled", installed);
            WeSyncToggle.IsEnabled = true;
            WeClearButton.IsEnabled = true;

            _suppressWeToggle = true;
            WeSyncToggle.IsOn = _host.Config.Current.EnableWallpaperEngineSync;
            _suppressWeToggle = false;

            var selected = _host.Icons?.GetWeWallpaper(currentKey);
            if (_weItems.Count > 0 && SameWallpaperPaths(_weItems, items))
            {
                // 壁纸库未变：复用现有条目与缩略图，只同步选中项与生效角标
                MarkAppliedItems(_weItems, selected);
                _suppressWeSelection = true;
                WeWallpaperGrid.SelectedItem = string.IsNullOrEmpty(selected)
                    ? null
                    : _weItems.FirstOrDefault(d => string.Equals(d.Path, selected, StringComparison.OrdinalIgnoreCase));
                _suppressWeSelection = false;
                _ = RefreshHeroAsync();
                await FillMissingPreviewsAsync(_weItems,
                    i => string.IsNullOrEmpty(i.PreviewPath) ? i.Path : i.PreviewPath,
                    () => _closed || version != _weVersion);
                return;
            }

            _weItems = items;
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
        var enabled = WeSyncToggle.IsOn;
        _host.Config.Current.EnableWallpaperEngineSync = enabled;
        _host.Config.Save();
        _host.Icons?.ApplyCurrentWallpaper(forceCloseDynamic: enabled);
        SyncWeGridFromConfig();
        _ = RefreshHeroAsync();
    }

    private void SyncWeGridFromConfig()
    {
        var path = _host.Config.Current.EnableWallpaperEngineSync ? _host.Icons?.GetWeWallpaper(ActiveDesktopKey) : null;
        MarkAppliedItems(_weItems, path);
        _suppressWeSelection = true;
        WeWallpaperGrid.SelectedItem = string.IsNullOrEmpty(path)
            ? null
            : _weItems.FirstOrDefault(w => string.Equals(w.Path, path, StringComparison.OrdinalIgnoreCase));
        _suppressWeSelection = false;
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
        else
        {
            if (!wasEnabled)
            {
                _host.Config.Current.EnableWallpaperEngineSync = false;
            }
            SyncWeGridFromConfig();
            StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.ApplyFailed"));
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
        if (!_livelyLoaded)
        {
            LivelyStatusText.Text = LocalizationService.T("Wallpaper.Detecting");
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

            _livelyLoaded = true;
            LivelyLoadingPanel.Visibility = Visibility.Collapsed;

            if (installed is null)
            {
                _livelyItems = new List<WallpaperItem>();
                LivelyStatusText.Text = LocalizationService.T("Wallpaper.LivelyNotDetected");
                LivelySyncToggle.IsEnabled = false;
                LivelyClearButton.IsEnabled = false;
                LivelyWallpaperGrid.ItemsSource = null;
                LivelyWallpaperGrid.Visibility = Visibility.Collapsed;
                LivelyEmptyTitle.Text = LocalizationService.T("Wallpaper.LivelyEmptyTitle");
                LivelyEmptySubtitle.Text = LocalizationService.T("Wallpaper.LivelyEmptySubtitle");
                LivelyEmptyPanel.Visibility = Visibility.Visible;
                _ = RefreshHeroAsync();
                return;
            }

            LivelyStatusText.Text = LocalizationService.Format("Wallpaper.LivelyInstalled", installed);
            LivelySyncToggle.IsEnabled = true;
            LivelyClearButton.IsEnabled = true;

            _suppressLivelyToggle = true;
            LivelySyncToggle.IsOn = _host.Config.Current.EnableLivelySync;
            _suppressLivelyToggle = false;

            var selected = _host.Icons?.GetLivelyWallpaper(currentKey);
            if (_livelyItems.Count > 0 && SameWallpaperPaths(_livelyItems, items))
            {
                // 壁纸库未变：复用现有条目与缩略图，只同步选中项与生效角标
                MarkAppliedItems(_livelyItems, selected);
                _suppressLivelySelection = true;
                LivelyWallpaperGrid.SelectedItem = string.IsNullOrEmpty(selected)
                    ? null
                    : _livelyItems.FirstOrDefault(d => string.Equals(d.Path, selected, StringComparison.OrdinalIgnoreCase));
                _suppressLivelySelection = false;
                _ = RefreshHeroAsync();
                await FillMissingPreviewsAsync(_livelyItems,
                    i => string.IsNullOrEmpty(i.PreviewPath) ? i.Path : i.PreviewPath,
                    () => _closed || version != _livelyVersion);
                return;
            }

            _livelyItems = items;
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
        var enabled = LivelySyncToggle.IsOn;
        _host.Config.Current.EnableLivelySync = enabled;
        _host.Config.Save();
        _host.Icons?.ApplyCurrentWallpaper(forceCloseDynamic: enabled);
        SyncLivelyGridFromConfig();
        _ = RefreshHeroAsync();
    }

    private void SyncLivelyGridFromConfig()
    {
        var path = _host.Config.Current.EnableLivelySync ? _host.Icons?.GetLivelyWallpaper(ActiveDesktopKey) : null;
        MarkAppliedItems(_livelyItems, path);
        _suppressLivelySelection = true;
        LivelyWallpaperGrid.SelectedItem = string.IsNullOrEmpty(path)
            ? null
            : _livelyItems.FirstOrDefault(w => string.Equals(w.Path, path, StringComparison.OrdinalIgnoreCase));
        _suppressLivelySelection = false;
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
        else
        {
            if (!wasEnabled)
            {
                _host.Config.Current.EnableLivelySync = false;
            }
            SyncLivelyGridFromConfig();
            StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.ApplyFailed"));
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
        if (!_frameRustLoaded)
        {
            FrameRustStatusText.Text = LocalizationService.T("Wallpaper.Detecting");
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

            _frameRustLoaded = true;
            FrameRustLoadingPanel.Visibility = Visibility.Collapsed;

            if (installed is null)
            {
                _frameRustItems = new List<WallpaperItem>();
                FrameRustStatusText.Text = LocalizationService.T("Wallpaper.FrameRustNotDetected");
                FrameRustSyncToggle.IsEnabled = false;
                FrameRustClearButton.IsEnabled = false;
                FrameRustWallpaperGrid.ItemsSource = null;
                FrameRustWallpaperGrid.Visibility = Visibility.Collapsed;
                FrameRustEmptyTitle.Text = LocalizationService.T("Wallpaper.FrameRustEmptyTitle");
                FrameRustEmptySubtitle.Text = LocalizationService.T("Wallpaper.FrameRustEmptySubtitle");
                FrameRustEmptyPanel.Visibility = Visibility.Visible;
                _ = RefreshHeroAsync();
                return;
            }

            FrameRustStatusText.Text = LocalizationService.Format("Wallpaper.FrameRustInstalled", installed);
            FrameRustSyncToggle.IsEnabled = true;
            FrameRustClearButton.IsEnabled = true;

            _suppressFrameRustToggle = true;
            FrameRustSyncToggle.IsOn = _host.Config.Current.EnableFrameRustSync;
            _suppressFrameRustToggle = false;

            var selected = _host.Icons?.GetFrameRustWallpaper(currentKey);
            if (_frameRustItems.Count > 0 && SameWallpaperPaths(_frameRustItems, items))
            {
                // 壁纸库未变：复用现有条目与缩略图，只同步选中项与生效角标
                MarkAppliedItems(_frameRustItems, selected);
                _suppressFrameRustSelection = true;
                FrameRustWallpaperGrid.SelectedItem = string.IsNullOrEmpty(selected)
                    ? null
                    : _frameRustItems.FirstOrDefault(d => string.Equals(d.Path, selected, StringComparison.OrdinalIgnoreCase));
                _suppressFrameRustSelection = false;
                _ = RefreshHeroAsync();
                await FillMissingPreviewsAsync(_frameRustItems,
                    i => string.IsNullOrEmpty(i.PreviewPath) ? i.Path : i.PreviewPath,
                    () => _closed || version != _frameRustVersion);
                return;
            }

            _frameRustItems = items;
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
        var enabled = FrameRustSyncToggle.IsOn;
        _host.Config.Current.EnableFrameRustSync = enabled;
        _host.Config.Save();
        _host.Icons?.ApplyCurrentWallpaper(forceCloseDynamic: enabled);
        SyncFrameRustGridFromConfig();
        _ = RefreshHeroAsync();
    }

    private void SyncFrameRustGridFromConfig()
    {
        var path = _host.Config.Current.EnableFrameRustSync ? _host.Icons?.GetFrameRustWallpaper(ActiveDesktopKey) : null;
        MarkAppliedItems(_frameRustItems, path);
        _suppressFrameRustSelection = true;
        FrameRustWallpaperGrid.SelectedItem = string.IsNullOrEmpty(path)
            ? null
            : _frameRustItems.FirstOrDefault(w => string.Equals(w.Path, path, StringComparison.OrdinalIgnoreCase));
        _suppressFrameRustSelection = false;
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
        else
        {
            if (!wasEnabled)
            {
                _host.Config.Current.EnableFrameRustSync = false;
            }
            SyncFrameRustGridFromConfig();
            StatusMessage?.Invoke(LocalizationService.T("Wallpaper.Status.ApplyFailed"));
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
        _bingFetching = true;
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
            _bingFetching = false;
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
            if (!_closed)
            {
                BingCacheLoadingPanel.Visibility = Visibility.Collapsed;
            }
        }
    }

    private async Task LoadBingCachedCoreAsync(IEnumerable<WallpaperItem>? fresh = null)
    {
        var version = Interlocked.Increment(ref _bingVersion);
        var freshList = fresh?.ToList();
        if (!_bingLoadedOnce && _bingItems.Count == 0 && !_bingFetching)
        {
            BingCacheLoadingPanel.Visibility = Visibility.Visible;
            BingEmptyPanel.Visibility = Visibility.Collapsed;
        }
        var all = await Task.Run(() =>
        {
            var cache = new List<WallpaperItem>();
            var cacheDir = BingWallpaperService.CacheDirectory;
            if (Directory.Exists(cacheDir))
            {
                foreach (var f in Directory.GetFiles(cacheDir, "bing_*.jpg")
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
        _bingLoadedOnce = true;
        BingCacheLoadingPanel.Visibility = Visibility.Collapsed;

        var current = _host.Icons?.GetWallpaper(ActiveDesktopKey);
        if (_bingItems.Count > 0 && SameWallpaperPaths(_bingItems, all))
        {
            // 缓存列表未变：复用已有条目与缩略图，只同步选中项、生效角标与计数文案
            MarkAppliedItems(_bingItems, current);
            _suppressBingSelection = true;
            BingWallpaperGrid.SelectedItem = string.IsNullOrEmpty(current)
                ? null
                : _bingItems.FirstOrDefault(w => string.Equals(w.Path, current, StringComparison.OrdinalIgnoreCase));
            _suppressBingSelection = false;
            BingStatusText.Text = LocalizationService.Format("Wallpaper.BingCachedCount", _bingItems.Count);
            await FillMissingPreviewsAsync(_bingItems,
                i => string.IsNullOrEmpty(i.PreviewPath) ? i.Path : i.PreviewPath,
                () => _closed || version != _bingVersion);
            return;
        }

        _bingItems = all;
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
