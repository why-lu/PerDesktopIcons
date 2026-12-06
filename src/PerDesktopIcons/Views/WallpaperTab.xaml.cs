using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PerDesktopIcons.Models;
using PerDesktopIcons.Native;
using PerDesktopIcons.Services;

namespace PerDesktopIcons.Views;

/// <summary>桌面壁纸页：顶部 16:9 多源英雄预览卡 + 四源 SelectorBar 与统一圆角缩略图网格。</summary>
public sealed partial class WallpaperTab : UserControl
{
    private readonly AppHost _host = App.Host;
    private IntPtr _ownerHwnd;
    private bool _bingCacheLoaded;
    private string _currentKey = string.Empty;
    private string _desktopDisplayName = "当前桌面";
    private List<WallpaperItem> _weItems = new();
    private List<WallpaperItem> _livelyItems = new();
    private ActiveWallpaperHero _currentHero = new(WallpaperHeroSource.None, "系统默认", "未设置独立壁纸", string.Empty, string.Empty);

    // 独立并发事件抑制与版本号，彻底消除多异步任务间的 _loading 互相覆盖和过期缩略图回写
    private bool _suppressStaticToggle;
    private bool _suppressWeToggle;
    private bool _suppressLivelyToggle;
    private bool _suppressSystemSelection;
    private bool _suppressWeSelection;
    private bool _suppressLivelySelection;
    private bool _suppressBingSelection;

    private int _heroVersion;
    private int _systemVersion;
    private int _weVersion;
    private int _livelyVersion;
    private int _bingVersion;
    private bool _closed;

    private string ActiveDesktopKey => string.IsNullOrEmpty(_currentKey) ? _host.Desktops.CurrentKey : _currentKey;

    public event Action<string>? StatusMessage;

    public WallpaperTab()
    {
        InitializeComponent();
        BingCacheHintText.Text = $"缓存目录：{AppPaths.BingWallpapers}";
    }

    public void OnHostClosed()
    {
        _closed = true;
        Interlocked.Increment(ref _heroVersion);
        Interlocked.Increment(ref _systemVersion);
        Interlocked.Increment(ref _weVersion);
        Interlocked.Increment(ref _livelyVersion);
        Interlocked.Increment(ref _bingVersion);
    }

    public void Initialize(IntPtr ownerHwnd) => _ownerHwnd = ownerHwnd;

    public void RefreshState(string currentKey, string desktopDisplayName = "当前桌面")
    {
        _currentKey = currentKey;
        _desktopDisplayName = string.IsNullOrWhiteSpace(desktopDisplayName) ? "当前桌面" : desktopDisplayName;

        _suppressStaticToggle = true;
        WallpaperToggle.IsOn = _host.Config.Current.EnableDesktopWallpaper;
        _suppressStaticToggle = false;

        HeroDesktopLabel.Text = $"{_desktopDisplayName} · 当前生效壁纸";

        _ = RefreshHeroAsync();
        _ = LoadSystemWallpapersAsync(currentKey);
        _ = LoadWeStatusAsync(currentKey);
        _ = LoadLivelyStatusAsync(currentKey);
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
        BingPanel.Visibility = ReferenceEquals(selected, BingSourceItem) ? Visibility.Visible : Visibility.Collapsed;

        if (ReferenceEquals(selected, BingSourceItem) && !_bingCacheLoaded)
        {
            _bingCacheLoaded = true;
            _ = LoadBingCachedAsync();
        }
    }

    // ---------------------------------------------------------------- Hero 预览卡

    private async Task RefreshHeroAsync()
    {
        var version = Interlocked.Increment(ref _heroVersion);
        var key = ActiveDesktopKey;
        var cfg = _host.Config.Current;

        var wePath = _host.Icons?.GetWeWallpaper(key);
        var weMatch = !string.IsNullOrEmpty(wePath)
            ? _weItems.FirstOrDefault(i => string.Equals(i.Path, wePath, StringComparison.OrdinalIgnoreCase))
            : null;

        var livelyPath = _host.Icons?.GetLivelyWallpaper(key);
        var livelyMatch = !string.IsNullOrEmpty(livelyPath)
            ? _livelyItems.FirstOrDefault(i => string.Equals(i.Path, livelyPath, StringComparison.OrdinalIgnoreCase))
            : null;

        var staticPath = _host.Icons?.GetWallpaper(key);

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
            bingCacheDir: AppPaths.BingWallpapers);

        _currentHero = hero;
        HeroDesktopLabel.Text = UiStateMath.FormatHeroDesktopLabel(_desktopDisplayName, hero.Source, cfg.EnableDesktopWallpaper);
        HeroSourceBadgeText.Text = hero.SourceBadge;
        HeroTitleText.Text = hero.DisplayName;
        HeroPlaceholderText.Text = UiStateMath.ResolveHeroPlaceholderText(hero.Source);
        HeroPathText.Text = string.IsNullOrEmpty(hero.FilePath)
            ? "从下方壁纸库选择，或点击“选择本地图片…”为当前桌面设定壁纸"
            : hero.FilePath;
        ToolTipService.SetToolTip(HeroPathText, string.IsNullOrEmpty(hero.FilePath) ? null : hero.FilePath);
        ClearWallpaperButton.IsEnabled = hero.Source != WallpaperHeroSource.None;

        if (string.IsNullOrEmpty(hero.PreviewPath))
        {
            HeroPreviewBrush.ImageSource = null;
            HeroPreviewRect.Visibility = Visibility.Collapsed;
            HeroPlaceholder.Visibility = Visibility.Visible;
            return;
        }

        var thumb = await WallpaperService.GetThumbnailAsync(hero.PreviewPath, 416, 234);
        if (_closed || version != _heroVersion)
        {
            return;
        }

        if (thumb is not null)
        {
            HeroPreviewBrush.ImageSource = thumb;
            HeroPreviewRect.Visibility = Visibility.Visible;
            HeroPlaceholder.Visibility = Visibility.Collapsed;
        }
        else
        {
            HeroPreviewBrush.ImageSource = null;
            HeroPreviewRect.Visibility = Visibility.Collapsed;
            HeroPlaceholder.Visibility = Visibility.Visible;
        }
    }

    private void WallpaperToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressStaticToggle) return;
        _host.Config.Current.EnableDesktopWallpaper = WallpaperToggle.IsOn;
        _host.Config.Save();
        var key = ActiveDesktopKey;
        if (WallpaperToggle.IsOn)
        {
            var wp = _host.Icons?.GetWallpaper(key);
            if (!string.IsNullOrEmpty(wp))
            {
                WallpaperService.Set(wp);
            }
        }
        else
        {
            var original = _host.Config.Current.OriginalWallpaper;
            if (!string.IsNullOrEmpty(original))
            {
                WallpaperService.Set(original);
            }
        }
        _ = RefreshHeroAsync();
    }

    private void PickWallpaperButton_Click(object sender, RoutedEventArgs e)
    {
        const string filter = "图片文件\0*.jpg;*.jpeg;*.png;*.bmp;*.webp\0所有文件\0*.*\0\0";
        var path = NativeMethods.ShowOpenFileDialog(_ownerHwnd, "选择桌面壁纸", filter);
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
                StatusMessage?.Invoke("已清除当前桌面的 Wallpaper Engine 壁纸");
                break;

            case WallpaperHeroSource.LivelyWallpaper:
                _host.Icons?.SetLivelyWallpaper(key, null);
                _suppressLivelySelection = true;
                LivelyWallpaperGrid.SelectedItem = null;
                _suppressLivelySelection = false;
                StatusMessage?.Invoke("已清除当前桌面的 Lively 壁纸");
                break;

            case WallpaperHeroSource.StaticImage:
            case WallpaperHeroSource.BingDaily:
                _host.Icons?.SetWallpaper(key, null);
                if (_host.Config.Current.EnableDesktopWallpaper)
                {
                    var original = _host.Config.Current.OriginalWallpaper;
                    if (!string.IsNullOrEmpty(original))
                    {
                        WallpaperService.Set(original);
                    }
                }
                _suppressSystemSelection = true;
                SystemWallpaperGrid.SelectedItem = null;
                _suppressSystemSelection = false;
                _suppressBingSelection = true;
                BingWallpaperGrid.SelectedItem = null;
                _suppressBingSelection = false;
                StatusMessage?.Invoke("已清除当前桌面壁纸");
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
            // 先开启开关再调用 SetWallpaper，确保当前桌面立即应用所选壁纸而非仅写配置。
            _host.Config.Current.EnableDesktopWallpaper = true;
        }
        if (_host.Icons?.SetWallpaper(key, path) == true)
        {
            SyncStaticGridSelections(path);
            if (!wasEnabled)
            {
                _suppressStaticToggle = true;
                WallpaperToggle.IsOn = true;
                _suppressStaticToggle = false;
            }
            _ = RefreshHeroAsync();
            StatusMessage?.Invoke($"已将壁纸设到当前桌面：{Path.GetFileName(path)}");
        }
        else if (!wasEnabled)
        {
            _host.Config.Current.EnableDesktopWallpaper = false;
        }
    }

    /// <summary>同步系统壁纸与 Bing 网格的选中项，防止跨网格选择后无法重新点选原项。</summary>
    private void SyncStaticGridSelections(string? path)
    {
        _suppressSystemSelection = true;
        SystemWallpaperGrid.SelectedItem = string.IsNullOrEmpty(path)
            ? null
            : (SystemWallpaperGrid.ItemsSource as IEnumerable<WallpaperItem>)
                ?.FirstOrDefault(w => string.Equals(w.Path, path, StringComparison.OrdinalIgnoreCase));
        _suppressSystemSelection = false;

        _suppressBingSelection = true;
        BingWallpaperGrid.SelectedItem = string.IsNullOrEmpty(path)
            ? null
            : (BingWallpaperGrid.ItemsSource as IEnumerable<WallpaperItem>)
                ?.FirstOrDefault(w => string.Equals(w.Path, path, StringComparison.OrdinalIgnoreCase));
        _suppressBingSelection = false;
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

            _suppressSystemSelection = true;
            SystemWallpaperGrid.ItemsSource = items;
            var current = _host.Icons?.GetWallpaper(currentKey);
            if (!string.IsNullOrEmpty(current))
            {
                SystemWallpaperGrid.SelectedItem = items.FirstOrDefault(
                    w => string.Equals(w.Path, current, StringComparison.OrdinalIgnoreCase));
            }
            _suppressSystemSelection = false;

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
        }
    }

    // ---------------------------------------------------------------- Wallpaper Engine

    private async Task LoadWeStatusAsync(string currentKey)
    {
        var version = Interlocked.Increment(ref _weVersion);
        try
        {
            var (installed, items) = await Task.Run(() =>
            {
                var dir = WallpaperEngineService.FindInstallDir();
                var list = dir is null ? new List<WallpaperItem>() : WallpaperEngineService.ListWallpaperItems().ToList();
                return (dir, list);
            });
            if (_closed || version != _weVersion) return;

            if (installed is null)
            {
                _weItems = new List<WallpaperItem>();
                WeStatusText.Text = "未检测到安装（Steam AppID 431960）";
                WeSyncToggle.IsEnabled = false;
                WeClearButton.IsEnabled = false;
                WeWallpaperGrid.Visibility = Visibility.Collapsed;
                WeEmptyPanel.Visibility = Visibility.Visible;
                return;
            }

            WeStatusText.Text = $"已安装：{installed}";
            WeSyncToggle.IsEnabled = true;
            WeClearButton.IsEnabled = true;

            _suppressWeToggle = true;
            WeSyncToggle.IsOn = _host.Config.Current.EnableWallpaperEngineSync;
            _suppressWeToggle = false;

            _weItems = items;
            _suppressWeSelection = true;
            WeWallpaperGrid.ItemsSource = items;

            var hasItems = items.Count > 0;
            WeWallpaperGrid.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
            WeEmptyPanel.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
            if (!hasItems)
            {
                WeEmptyTitle.Text = "未扫描到 Wallpaper Engine 壁纸";
                WeEmptySubtitle.Text = "请确认已在 Steam 创意工坊订阅或下载壁纸";
            }

            var selected = _host.Icons?.GetWeWallpaper(currentKey);
            if (!string.IsNullOrEmpty(selected))
            {
                WeWallpaperGrid.SelectedItem = items.FirstOrDefault(d =>
                    string.Equals(d.Path, selected, StringComparison.OrdinalIgnoreCase));
            }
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
        }
    }

    private void WeSyncToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressWeToggle) return;
        _host.Config.Current.EnableWallpaperEngineSync = WeSyncToggle.IsOn;
        _host.Config.Save();
        if (WeSyncToggle.IsOn)
        {
            var wePath = _host.Icons?.GetWeWallpaper(ActiveDesktopKey);
            if (!string.IsNullOrEmpty(wePath))
            {
                _ = WallpaperEngineService.ApplyWallpaperAsync(wePath);
            }
        }
        _ = RefreshHeroAsync();
    }

    private void WeWallpaperGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressWeSelection || WeWallpaperGrid.SelectedItem is not WallpaperItem item) return;
        var key = ActiveDesktopKey;
        var wasEnabled = _host.Config.Current.EnableWallpaperEngineSync;
        if (!wasEnabled)
        {
            // 先开启同步开关再调用 SetWeWallpaper，确保立即触发 WE 切壁纸。
            _host.Config.Current.EnableWallpaperEngineSync = true;
        }
        if (_host.Icons?.SetWeWallpaper(key, item.Path) == true)
        {
            if (!wasEnabled)
            {
                _suppressWeToggle = true;
                WeSyncToggle.IsOn = true;
                _suppressWeToggle = false;
            }
            _ = RefreshHeroAsync();
            StatusMessage?.Invoke($"WE 壁纸已设到当前桌面：{item.FileName}");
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
        _ = RefreshHeroAsync();
        StatusMessage?.Invoke("已清除当前桌面的 Wallpaper Engine 壁纸");
    }

    // ---------------------------------------------------------------- Lively Wallpaper

    private async Task LoadLivelyStatusAsync(string currentKey)
    {
        var version = Interlocked.Increment(ref _livelyVersion);
        try
        {
            var (installed, items) = await Task.Run(() =>
            {
                var dir = LivelyWallpaperService.FindInstallDir();
                var list = dir is null ? new List<WallpaperItem>() : LivelyWallpaperService.ListWallpaperItems().ToList();
                return (dir, list);
            });
            if (_closed || version != _livelyVersion) return;

            if (installed is null)
            {
                _livelyItems = new List<WallpaperItem>();
                LivelyStatusText.Text = "未检测到安装（开源免费：rocksdanister.com/lively）";
                LivelySyncToggle.IsEnabled = false;
                LivelyClearButton.IsEnabled = false;
                LivelyWallpaperGrid.Visibility = Visibility.Collapsed;
                LivelyEmptyPanel.Visibility = Visibility.Visible;
                return;
            }

            LivelyStatusText.Text = $"已安装：{installed}";
            LivelySyncToggle.IsEnabled = true;
            LivelyClearButton.IsEnabled = true;

            _suppressLivelyToggle = true;
            LivelySyncToggle.IsOn = _host.Config.Current.EnableLivelySync;
            _suppressLivelyToggle = false;

            _livelyItems = items;
            _suppressLivelySelection = true;
            LivelyWallpaperGrid.ItemsSource = items;

            var hasItems = items.Count > 0;
            LivelyWallpaperGrid.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
            LivelyEmptyPanel.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
            if (!hasItems)
            {
                LivelyEmptyTitle.Text = "未扫描到 Lively 壁纸";
                LivelyEmptySubtitle.Text = "请在 Lively Wallpaper 中添加壁纸后再刷新";
            }

            var selected = _host.Icons?.GetLivelyWallpaper(currentKey);
            if (!string.IsNullOrEmpty(selected))
            {
                LivelyWallpaperGrid.SelectedItem = items.FirstOrDefault(d =>
                    string.Equals(d.Path, selected, StringComparison.OrdinalIgnoreCase));
            }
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
        }
    }

    private void LivelySyncToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressLivelyToggle) return;
        _host.Config.Current.EnableLivelySync = LivelySyncToggle.IsOn;
        _host.Config.Save();
        if (LivelySyncToggle.IsOn)
        {
            var livelyPath = _host.Icons?.GetLivelyWallpaper(ActiveDesktopKey);
            if (!string.IsNullOrEmpty(livelyPath))
            {
                _ = LivelyWallpaperService.ApplyWallpaperAsync(livelyPath);
            }
        }
        _ = RefreshHeroAsync();
    }

    private void LivelyWallpaperGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLivelySelection || LivelyWallpaperGrid.SelectedItem is not WallpaperItem item) return;
        var key = ActiveDesktopKey;
        var wasEnabled = _host.Config.Current.EnableLivelySync;
        if (!wasEnabled)
        {
            // 先开启同步开关再调用 SetLivelyWallpaper，确保立即触发 Lively 切壁纸。
            _host.Config.Current.EnableLivelySync = true;
        }
        if (_host.Icons?.SetLivelyWallpaper(key, item.Path) == true)
        {
            if (!wasEnabled)
            {
                _suppressLivelyToggle = true;
                LivelySyncToggle.IsOn = true;
                _suppressLivelyToggle = false;
            }
            _ = RefreshHeroAsync();
            StatusMessage?.Invoke($"Lively 壁纸已设到当前桌面：{item.FileName}");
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
        _ = RefreshHeroAsync();
        StatusMessage?.Invoke("已清除当前桌面的 Lively 壁纸");
    }

    // ---------------------------------------------------------------- Bing 每日壁纸

    private async void BingRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        BingRefreshButton.IsEnabled = false;
        BingLoadingRing.Visibility = Visibility.Visible;
        BingLoadingRing.IsActive = true;
        BingStatusText.Text = "正在拉取最近 Bing 每日壁纸…";
        try
        {
            var protectedPaths = _host.Config.Current.DesktopWallpapers.Values.ToList();
            var (fresh, error) = await BingWallpaperService.FetchResultAsync(8, protectedPaths);
            if (_closed) return;
            await LoadBingCachedAsync(fresh: fresh);
            if (_closed) return;
            if (!string.IsNullOrEmpty(error))
            {
                BingStatusText.Text = $"拉取失败（已展示本地缓存）：{error}";
                StatusMessage?.Invoke("拉取 Bing 壁纸失败，请检查网络");
            }
            else
            {
                StatusMessage?.Invoke($"已拉取 {fresh.Count} 张 Bing 壁纸");
            }
        }
        catch (Exception ex)
        {
            if (_closed) return;
            BingStatusText.Text = $"拉取失败：{ex.Message}";
            StatusMessage?.Invoke("拉取 Bing 壁纸失败，请检查网络");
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

        _suppressBingSelection = true;
        BingWallpaperGrid.ItemsSource = all;
        var current = _host.Icons?.GetWallpaper(ActiveDesktopKey);
        if (!string.IsNullOrEmpty(current))
        {
            BingWallpaperGrid.SelectedItem = all.FirstOrDefault(
                w => string.Equals(w.Path, current, StringComparison.OrdinalIgnoreCase));
        }
        _suppressBingSelection = false;

        var hasItems = all.Count > 0;
        BingWallpaperGrid.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        BingEmptyPanel.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        BingStatusText.Text = hasItems ? $"本地已缓存 {all.Count} 张壁纸" : "暂无本地缓存";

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
