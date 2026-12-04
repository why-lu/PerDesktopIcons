using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PerDesktopIcons.Models;
using PerDesktopIcons.Native;
using PerDesktopIcons.Services;

namespace PerDesktopIcons.Views;

/// <summary>桌面壁纸页签：封装系统自带壁纸、自选图片、Wallpaper Engine、Lively Wallpaper 与 Bing 每日壁纸。</summary>
public sealed partial class WallpaperTab : UserControl
{
    private readonly AppHost _host = App.Host;
    private IntPtr _ownerHwnd;
    private bool _loading = true;

    public event Action<string>? StatusMessage;

    public WallpaperTab()
    {
        InitializeComponent();
        BingCacheHintText.Text = $"点列表项设为当前桌面壁纸（图片存到 {AppPaths.BingWallpapers}）";
    }

    public void Initialize(IntPtr ownerHwnd) => _ownerHwnd = ownerHwnd;

    public void RefreshState(string currentKey)
    {
        _loading = true;
        WallpaperToggle.IsOn = _host.Config.Current.EnableDesktopWallpaper;
        var wp = _host.Icons?.GetWallpaper(currentKey);
        WallpaperPathText.Text = string.IsNullOrEmpty(wp) ? "未设置" : wp;
        _ = LoadSystemWallpapersAsync(currentKey);
        _ = LoadWeStatusAsync(currentKey);
        _ = LoadLivelyStatusAsync(currentKey);
        _loading = false;
    }

    private void WallpaperToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _host.Config.Current.EnableDesktopWallpaper = WallpaperToggle.IsOn;
        _host.Config.Save();
        var key = _host.Desktops.CurrentKey;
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
    }

    private void PickWallpaperButton_Click(object sender, RoutedEventArgs e)
    {
        const string filter = "图片文件\0*.jpg;*.jpeg;*.png;*.bmp;*.webp\0所有文件\0*.*\0\0";
        var path = NativeMethods.ShowOpenFileDialog(_ownerHwnd, "选择桌面壁纸", filter);
        if (string.IsNullOrWhiteSpace(path) || !WallpaperService.IsValidImage(path))
        {
            return;
        }
        ApplyWallpaperSelection(path);
    }

    private void ClearWallpaperButton_Click(object sender, RoutedEventArgs e)
    {
        var key = _host.Desktops.CurrentKey;
        _host.Icons?.SetWallpaper(key, null);
        WallpaperPathText.Text = "未设置";
        var original = _host.Config.Current.OriginalWallpaper;
        if (!string.IsNullOrEmpty(original))
        {
            WallpaperService.Set(original);
        }
        SystemWallpaperList.SelectedItem = null;
        StatusMessage?.Invoke("已清除当前桌面壁纸");
    }

    private void SystemWallpaperList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SystemWallpaperList.SelectedItem is not WallpaperItem item) return;
        ApplyWallpaperSelection(item.Path);
    }

    private void ApplyWallpaperSelection(string path)
    {
        var key = _host.Desktops.CurrentKey;
        if (_host.Icons?.SetWallpaper(key, path) == true)
        {
            WallpaperPathText.Text = path;
            if (!_host.Config.Current.EnableDesktopWallpaper)
            {
                _host.Config.Current.EnableDesktopWallpaper = true;
                _host.Config.Save();
                WallpaperToggle.IsOn = true;
            }
            StatusMessage?.Invoke($"已将壁纸设到当前桌面：{Path.GetFileName(path)}");
        }
    }

    private async Task LoadSystemWallpapersAsync(string currentKey)
    {
        try
        {
            var paths = WallpaperService.GetSystemWallpapers();
            var items = paths.Select(p => new WallpaperItem
            {
                Path = p,
                FileName = Path.GetFileName(p),
            }).ToList();
            SystemWallpaperList.ItemsSource = items;

            var current = _host.Icons?.GetWallpaper(currentKey);
            if (!string.IsNullOrEmpty(current))
            {
                SystemWallpaperList.SelectedItem = items.FirstOrDefault(
                    w => string.Equals(w.Path, current, StringComparison.OrdinalIgnoreCase));
            }

            foreach (var item in items)
            {
                item.Preview = await WallpaperService.GetThumbnailAsync(item.Path);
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
        try
        {
            var installed = WallpaperEngineService.FindInstallDir();
            if (installed is null)
            {
                WeStatusText.Text = "未检测到 Wallpaper Engine（Steam 应用 431960）";
                WeSyncToggle.IsEnabled = false;
                WeWallpaperList.IsEnabled = false;
                WeClearButton.IsEnabled = false;
                WeCurrentText.Text = "WE 当前壁纸：-";
                return;
            }

            WeStatusText.Text = $"已安装：{installed}";
            WeSyncToggle.IsEnabled = true;
            WeWallpaperList.IsEnabled = true;
            WeClearButton.IsEnabled = true;
            WeSyncToggle.IsOn = _host.Config.Current.EnableWallpaperEngineSync;

            var weCurrent = WallpaperEngineService.GetCurrentWallpaper();
            WeCurrentText.Text = string.IsNullOrEmpty(weCurrent)
                ? "WE 当前壁纸：-"
                : $"WE 当前壁纸：{Path.GetFileName(weCurrent)}";

            var items = WallpaperEngineService.ListWallpaperItems().ToList();
            WeWallpaperList.ItemsSource = items;

            var selected = _host.Icons?.GetWeWallpaper(currentKey);
            if (!string.IsNullOrEmpty(selected))
            {
                WeWallpaperList.SelectedItem = items.FirstOrDefault(d =>
                    string.Equals(d.Path, selected, StringComparison.OrdinalIgnoreCase));
            }

            foreach (var item in items)
            {
                var previewFile = string.IsNullOrEmpty(item.PreviewPath) ? item.Path : item.PreviewPath;
                item.Preview = await WallpaperService.GetThumbnailAsync(previewFile, 160, 90);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"加载 Wallpaper Engine 状态失败：{ex.Message}");
        }
    }

    private void WeSyncToggle_Toggled(object sender, RoutedEventArgs e)
    {
        WeDetails.Visibility = WeSyncToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        if (_loading) return;
        _host.Config.Current.EnableWallpaperEngineSync = WeSyncToggle.IsOn;
        _host.Config.Save();
    }

    private void WeWallpaperList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || WeWallpaperList.SelectedItem is not WallpaperItem item) return;
        var key = _host.Desktops.CurrentKey;
        if (_host.Icons?.SetWeWallpaper(key, item.Path) == true)
        {
            if (!_host.Config.Current.EnableWallpaperEngineSync)
            {
                _host.Config.Current.EnableWallpaperEngineSync = true;
                _host.Config.Save();
                WeSyncToggle.IsOn = true;
            }
            WeCurrentText.Text = $"当前桌面已设：{item.FileName}";
            StatusMessage?.Invoke($"WE 壁纸已设到当前桌面：{item.FileName}");
        }
    }

    private void WeClearButton_Click(object sender, RoutedEventArgs e)
    {
        var key = _host.Desktops.CurrentKey;
        _host.Icons?.SetWeWallpaper(key, null);
        WeWallpaperList.SelectedItem = null;
        WeCurrentText.Text = "当前桌面未设置 WE 壁纸";
    }

    // ---------------------------------------------------------------- Lively Wallpaper

    private async Task LoadLivelyStatusAsync(string currentKey)
    {
        try
        {
            var installed = LivelyWallpaperService.FindInstallDir();
            if (installed is null)
            {
                LivelyStatusText.Text = "未检测到 Lively Wallpaper（免费开源，官网 rocksdanister.com/lively）";
                LivelySyncToggle.IsEnabled = false;
                LivelyWallpaperList.IsEnabled = false;
                LivelyClearButton.IsEnabled = false;
                LivelyCurrentText.Text = "Lively 当前壁纸：-";
                return;
            }

            LivelyStatusText.Text = $"已安装：{installed}";
            LivelySyncToggle.IsEnabled = true;
            LivelyWallpaperList.IsEnabled = true;
            LivelyClearButton.IsEnabled = true;
            LivelySyncToggle.IsOn = _host.Config.Current.EnableLivelySync;

            var items = LivelyWallpaperService.ListWallpaperItems().ToList();
            LivelyWallpaperList.ItemsSource = items;

            var selected = _host.Icons?.GetLivelyWallpaper(currentKey);
            if (!string.IsNullOrEmpty(selected))
            {
                LivelyWallpaperList.SelectedItem = items.FirstOrDefault(d =>
                    string.Equals(d.Path, selected, StringComparison.OrdinalIgnoreCase));
            }

            foreach (var item in items)
            {
                var previewFile = string.IsNullOrEmpty(item.PreviewPath) ? item.Path : item.PreviewPath;
                item.Preview = await WallpaperService.GetThumbnailAsync(previewFile, 160, 90);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"加载 Lively 状态失败：{ex.Message}");
        }
    }

    private void LivelySyncToggle_Toggled(object sender, RoutedEventArgs e)
    {
        LivelyDetails.Visibility = LivelySyncToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        if (_loading) return;
        _host.Config.Current.EnableLivelySync = LivelySyncToggle.IsOn;
        _host.Config.Save();
    }

    private void LivelyWallpaperList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LivelyWallpaperList.SelectedItem is not WallpaperItem item) return;
        var key = _host.Desktops.CurrentKey;
        if (_host.Icons?.SetLivelyWallpaper(key, item.Path) == true)
        {
            if (!_host.Config.Current.EnableLivelySync)
            {
                _host.Config.Current.EnableLivelySync = true;
                _host.Config.Save();
                LivelySyncToggle.IsOn = true;
            }
            LivelyCurrentText.Text = $"当前桌面已设：{item.FileName}";
            StatusMessage?.Invoke($"Lively 壁纸已设到当前桌面：{item.FileName}");
        }
    }

    private void LivelyClearButton_Click(object sender, RoutedEventArgs e)
    {
        var key = _host.Desktops.CurrentKey;
        _host.Icons?.SetLivelyWallpaper(key, null);
        LivelyWallpaperList.SelectedItem = null;
        LivelyCurrentText.Text = "Lively 当前：-";
    }

    // ---------------------------------------------------------------- Bing 每日壁纸

    private async void BingRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        BingRefreshButton.IsEnabled = false;
        BingStatusText.Text = "正在拉取…";
        try
        {
            var fresh = await BingWallpaperService.FetchAsync(8);
            await LoadBingCachedAsync(fresh: fresh);
            StatusMessage?.Invoke($"已拉取 {fresh.Count} 张 Bing 壁纸");
        }
        catch (Exception ex)
        {
            BingStatusText.Text = $"失败：{ex.Message}";
            StatusMessage?.Invoke("拉取 Bing 壁纸失败，请检查网络");
        }
        finally
        {
            BingRefreshButton.IsEnabled = true;
        }
    }

    private async Task LoadBingCachedAsync(IEnumerable<WallpaperItem>? fresh = null)
    {
        var cache = new List<WallpaperItem>();
        if (Directory.Exists(BingWallpaperService.CacheDirectory))
        {
            foreach (var f in Directory.GetFiles(BingWallpaperService.CacheDirectory, "bing_*.jpg"))
            {
                cache.Add(new WallpaperItem { Path = f, FileName = Path.GetFileNameWithoutExtension(f), PreviewPath = f });
            }
        }
        var all = (fresh ?? Enumerable.Empty<WallpaperItem>())
            .Concat(cache)
            .GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        BingWallpaperList.ItemsSource = all;
        BingStatusText.Text = all.Count > 0 ? $"共 {all.Count} 张" : "拉取失败或网络不通";

        foreach (var item in all)
        {
            item.Preview = await WallpaperService.GetThumbnailAsync(item.PreviewPath, 160, 90);
        }
    }

    private void BingWallpaperList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || BingWallpaperList.SelectedItem is not WallpaperItem item) return;
        if (_host.Icons?.SetWallpaper(_host.Desktops.CurrentKey, item.Path) == true)
        {
            if (!_host.Config.Current.EnableDesktopWallpaper)
            {
                _host.Config.Current.EnableDesktopWallpaper = true;
                _host.Config.Save();
                WallpaperToggle.IsOn = true;
            }
            WallpaperPathText.Text = item.Path;
            BingStatusText.Text = $"已设为当前桌面：{item.FileName}";
            StatusMessage?.Invoke($"Bing 壁纸已设到当前桌面：{item.FileName}");
        }
    }
}
