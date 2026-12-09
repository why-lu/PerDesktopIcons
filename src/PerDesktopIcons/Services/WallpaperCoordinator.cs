using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// 每桌面壁纸协调器：统一调度系统静态壁纸、Wallpaper Engine 与 Lively Wallpaper，
/// 并在退出时恢复用户的原始壁纸。
/// </summary>
public sealed class WallpaperCoordinator
{
    private readonly ConfigService _config;
    private readonly string _originalWallpaper;

    public WallpaperCoordinator(ConfigService config)
    {
        _config = config;
        var current = WallpaperService.GetCurrent();
        // 首次运行、原壁纸路径已失效、或静态每桌面壁纸功能未开启时，刷新为用户当前真实壁纸，
        // 避免在功能关闭期间用户更换系统壁纸后，退出仍还原到很久以前的旧壁纸。
        if (string.IsNullOrEmpty(_config.Current.OriginalWallpaper) ||
            !File.Exists(_config.Current.OriginalWallpaper) ||
            !_config.Current.EnableDesktopWallpaper)
        {
            if (!string.IsNullOrEmpty(current) &&
                !string.Equals(_config.Current.OriginalWallpaper, current, StringComparison.OrdinalIgnoreCase))
            {
                _config.Current.OriginalWallpaper = current;
                _config.Save();
            }
        }
        _originalWallpaper = _config.Current.OriginalWallpaper;
    }

    public void ApplyForDesktop(string key)
    {
        if (!IconSyncMath.IsValidDesktopKey(key))
        {
            return;
        }
        if (_config.Current.EnableWallpaperEngineSync &&
            _config.Current.DesktopWeWallpapers.TryGetValue(key, out var wePath) &&
            !string.IsNullOrEmpty(wePath))
        {
            _ = WallpaperEngineService.ApplyWallpaperAsync(wePath);
        }

        if (_config.Current.EnableLivelySync &&
            _config.Current.DesktopLivelyWallpapers.TryGetValue(key, out var livelyPath) &&
            !string.IsNullOrEmpty(livelyPath))
        {
            _ = LivelyWallpaperService.ApplyWallpaperAsync(livelyPath);
        }

        if (!_config.Current.EnableDesktopWallpaper)
        {
            return;
        }
        if (_config.Current.DesktopWallpapers.TryGetValue(key, out var path) &&
            WallpaperService.IsValidImage(path))
        {
            WallpaperService.Set(path);
            AppLogger.Info($"切换壁纸：{Path.GetFileName(path)}");
        }
        else if (!string.IsNullOrEmpty(_originalWallpaper))
        {
            WallpaperService.Set(_originalWallpaper);
        }
    }

    public bool SetWallpaper(string key, string? path, string currentKey)
    {
        if (!IconSyncMath.IsValidDesktopKey(key)) return false;
        if (path is null)
        {
            _config.Current.DesktopWallpapers.Remove(key);
        }
        else
        {
            if (!WallpaperService.IsValidImage(path)) return false;
            _config.Current.DesktopWallpapers[key] = path;
            if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase) && _config.Current.EnableDesktopWallpaper)
            {
                WallpaperService.Set(path);
            }
        }
        _config.Save();
        return true;
    }

    public string? GetWallpaper(string key) =>
        _config.Current.DesktopWallpapers.TryGetValue(key, out var p) ? p : null;

    public bool SetWeWallpaper(string key, string? path, string currentKey)
    {
        if (!IconSyncMath.IsValidDesktopKey(key)) return false;
        if (path is null)
        {
            _config.Current.DesktopWeWallpapers.Remove(key);
        }
        else
        {
            if (!File.Exists(path)) return false;
            _config.Current.DesktopWeWallpapers[key] = path;
            if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase) && _config.Current.EnableWallpaperEngineSync)
            {
                _ = WallpaperEngineService.ApplyWallpaperAsync(path);
            }
        }
        _config.Save();
        return true;
    }

    public string? GetWeWallpaper(string key) =>
        _config.Current.DesktopWeWallpapers.TryGetValue(key, out var p) ? p : null;

    public bool SetLivelyWallpaper(string key, string? path, string currentKey)
    {
        if (!IconSyncMath.IsValidDesktopKey(key)) return false;
        if (path is null)
        {
            _config.Current.DesktopLivelyWallpapers.Remove(key);
        }
        else
        {
            if (!Directory.Exists(path) && !File.Exists(path)) return false;
            _config.Current.DesktopLivelyWallpapers[key] = path;
            if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase) && _config.Current.EnableLivelySync)
            {
                _ = LivelyWallpaperService.ApplyWallpaperAsync(path);
            }
        }
        _config.Save();
        return true;
    }

    public string? GetLivelyWallpaper(string key) =>
        _config.Current.DesktopLivelyWallpapers.TryGetValue(key, out var p) ? p : null;

    public void RestoreOriginal()
    {
        if (_config.Current.EnableDesktopWallpaper && !string.IsNullOrEmpty(_originalWallpaper))
        {
            WallpaperService.Set(_originalWallpaper);
            AppLogger.Info("退出：已恢复原壁纸");
        }
    }
}
