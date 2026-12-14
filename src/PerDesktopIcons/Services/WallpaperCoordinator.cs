using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// 每桌面壁纸协调器：统一调度系统静态壁纸、Wallpaper Engine 与 Lively Wallpaper，
/// 三源串行协同、双向自动退让（WE closeWallpaper / Lively closewp），
/// 避免 WE、Lively 与系统/Bing 静态壁纸之间互相抢层或遮挡，并在切回默认桌面或退出时无损恢复。
/// </summary>
public sealed class WallpaperCoordinator
{
    private readonly ConfigService _config;
    private readonly string _originalWallpaper;
    private readonly SemaphoreSlim _dynamicGate = new(1, 1);
    private string? _originalWeWallpaper;
    private string? _originalLivelyWallpaper;
    private bool _weSnapshotAttempted;
    private bool _livelySnapshotAttempted;
    private bool _weSuppressedByUs;
    private bool _weControlledByUs;
    private bool _livelySuppressedByUs;
    private bool _livelyControlledByUs;
    private long _dynamicOpVersion;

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

    public void ApplyForDesktop(string key, bool forceCloseDynamic = false)
    {
        if (!IconSyncMath.IsValidDesktopKey(key))
        {
            return;
        }

        var enableWe = _config.Current.EnableWallpaperEngineSync;
        var enableLively = _config.Current.EnableLivelySync;
        var enableStatic = _config.Current.EnableDesktopWallpaper;

        var wePath = _config.Current.DesktopWeWallpapers.TryGetValue(key, out var wpWe) &&
                     !string.IsNullOrEmpty(wpWe) && File.Exists(wpWe)
            ? wpWe
            : null;

        var livelyPath = _config.Current.DesktopLivelyWallpapers.TryGetValue(key, out var wpLively) &&
                         !string.IsNullOrEmpty(wpLively) && (Directory.Exists(wpLively) || File.Exists(wpLively))
            ? wpLively
            : null;

        var staticPath = _config.Current.DesktopWallpapers.TryGetValue(key, out var wpStatic) &&
                         WallpaperService.IsValidImage(wpStatic)
            ? wpStatic
            : null;

        // 静态壁纸同步立即生效（若该桌面不是 WE/Lively 桌面）
        var isDynamicDesktop = (enableWe && wePath is not null) || (enableLively && livelyPath is not null);
        string? immediateStatic = null;
        if (!isDynamicDesktop && enableStatic)
        {
            immediateStatic = staticPath ?? (!string.IsNullOrEmpty(_originalWallpaper) ? _originalWallpaper : null);
            if (!string.IsNullOrEmpty(immediateStatic))
            {
                WallpaperService.Set(immediateStatic);
                AppLogger.Info($"切换壁纸：{Path.GetFileName(immediateStatic)}");
            }
        }

        // 动态壁纸引擎状态必须在串行锁内按真实已完成状态实时裁决，避免快速切桌面导致 Close 被吞或状态漂移
        var version = Interlocked.Increment(ref _dynamicOpVersion);
        _ = Task.Run(async () =>
        {
            await _dynamicGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (version != Volatile.Read(ref _dynamicOpVersion))
                {
                    return;
                }

                var isWeRunning = WallpaperEngineService.IsRunning();
                var isLivelyRunning = LivelyWallpaperService.IsRunning();
                if (!isWeRunning)
                {
                    _weSuppressedByUs = false;
                }
                if (!isLivelyRunning)
                {
                    _livelySuppressedByUs = false;
                }

                var plan = WallpaperSourceMath.ResolveSwitchPlan(
                    enableWe: enableWe,
                    wePath: wePath,
                    enableLively: enableLively,
                    livelyPath: livelyPath,
                    enableStatic: enableStatic,
                    staticPath: staticPath,
                    originalStaticWallpaper: _originalWallpaper,
                    originalWeWallpaper: _originalWeWallpaper,
                    originalLivelyWallpaper: _originalLivelyWallpaper,
                    isWeRunning: isWeRunning,
                    weSuppressedByUs: _weSuppressedByUs,
                    weControlledByUs: _weControlledByUs,
                    isLivelyRunning: isLivelyRunning,
                    livelySuppressedByUs: _livelySuppressedByUs,
                    livelyControlledByUs: _livelyControlledByUs,
                    forceCloseDynamic: forceCloseDynamic);

                if (plan.WeAction == WallpaperSourceMath.DynamicWallpaperAction.None &&
                    plan.LivelyAction == WallpaperSourceMath.DynamicWallpaperAction.None)
                {
                    return;
                }

                // 阶段 1：先让需要退让的动态壁纸引擎撤下 WorkerW 覆盖层
                var closedAny = false;
                if (plan.WeAction == WallpaperSourceMath.DynamicWallpaperAction.Close)
                {
                    CaptureOriginalWeOnce();
                    if (await WallpaperEngineService.CloseWallpaperAsync().ConfigureAwait(false))
                    {
                        _weSuppressedByUs = true;
                        if (wePath is null)
                        {
                            _weControlledByUs = false;
                        }
                        closedAny = true;
                    }
                }

                if (version != Volatile.Read(ref _dynamicOpVersion))
                {
                    return;
                }

                if (plan.LivelyAction == WallpaperSourceMath.DynamicWallpaperAction.Close)
                {
                    CaptureOriginalLivelyOnce();
                    if (await LivelyWallpaperService.CloseWallpaperAsync().ConfigureAwait(false))
                    {
                        _livelySuppressedByUs = true;
                        if (livelyPath is null)
                        {
                            _livelyControlledByUs = false;
                        }
                        closedAny = true;
                    }
                }

                if (version != Volatile.Read(ref _dynamicOpVersion))
                {
                    return;
                }

                // 阶段 2：再打开目标动态壁纸，或校验静态壁纸未被动态引擎退让时还原掉
                if (plan.WeAction == WallpaperSourceMath.DynamicWallpaperAction.Open &&
                    !string.IsNullOrEmpty(plan.WeWallpaperPath))
                {
                    if (!plan.IsRestoringOriginalWe)
                    {
                        CaptureOriginalWeOnce();
                    }
                    if (await WallpaperEngineService.ApplyWallpaperAsync(plan.WeWallpaperPath).ConfigureAwait(false))
                    {
                        _weSuppressedByUs = false;
                        _weControlledByUs = !plan.IsRestoringOriginalWe;
                    }
                }
                else if (plan.LivelyAction == WallpaperSourceMath.DynamicWallpaperAction.Open &&
                         !string.IsNullOrEmpty(plan.LivelyWallpaperPath))
                {
                    if (!plan.IsRestoringOriginalLively)
                    {
                        CaptureOriginalLivelyOnce();
                    }
                    if (await LivelyWallpaperService.ApplyWallpaperAsync(plan.LivelyWallpaperPath).ConfigureAwait(false))
                    {
                        _livelySuppressedByUs = false;
                        _livelyControlledByUs = !plan.IsRestoringOriginalLively;
                    }
                }
                else if (closedAny &&
                         !string.IsNullOrEmpty(immediateStatic) &&
                         WallpaperService.IsValidImage(immediateStatic))
                {
                    var currentStatic = WallpaperService.GetCurrent();
                    if (!string.Equals(currentStatic, immediateStatic, StringComparison.OrdinalIgnoreCase))
                    {
                        WallpaperService.Set(immediateStatic);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Info($"动态壁纸调度异常：{ex.Message}");
            }
            finally
            {
                _dynamicGate.Release();
            }
        });
    }

    private void CaptureOriginalWeOnce()
    {
        if (_weSnapshotAttempted) return;
        _weSnapshotAttempted = true;
        var detected = WallpaperEngineService.GetCurrentWallpaperFromCli()
                       ?? WallpaperEngineService.GetCurrentWallpaper();
        if (!string.IsNullOrEmpty(detected) && File.Exists(detected))
        {
            _originalWeWallpaper = detected;
        }
    }

    private void CaptureOriginalLivelyOnce()
    {
        if (_livelySnapshotAttempted) return;
        _livelySnapshotAttempted = true;
        var detected = LivelyWallpaperService.GetCurrentWallpaper();
        if (!string.IsNullOrEmpty(detected))
        {
            _originalLivelyWallpaper = detected;
        }
    }

    public bool SetWallpaper(string key, string? path, string currentKey)
    {
        if (!IconSyncMath.IsValidDesktopKey(key)) return false;
        if (path is null)
        {
            _config.Current.DesktopWallpapers.Remove(key);
            _config.Save();
            if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase))
            {
                ApplyForDesktop(key);
            }
            return true;
        }

        if (!WallpaperService.IsValidImage(path)) return false;
        _config.Current.DesktopWallpapers[key] = path;
        // 同一桌面单源互斥：选择静态/Bing 壁纸时清除该桌面旧的动态壁纸绑定，避免被 WE/Lively 顶掉
        _config.Current.DesktopWeWallpapers.Remove(key);
        _config.Current.DesktopLivelyWallpapers.Remove(key);
        _config.Save();
        if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase))
        {
            ApplyForDesktop(key, forceCloseDynamic: true);
        }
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
            _config.Save();
            if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase))
            {
                ApplyForDesktop(key);
            }
            return true;
        }

        if (!File.Exists(path)) return false;
        _config.Current.DesktopWeWallpapers[key] = path;
        _config.Current.DesktopWallpapers.Remove(key);
        _config.Current.DesktopLivelyWallpapers.Remove(key);
        _config.Save();
        if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase))
        {
            ApplyForDesktop(key, forceCloseDynamic: true);
        }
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
            _config.Save();
            if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase))
            {
                ApplyForDesktop(key);
            }
            return true;
        }

        if (!Directory.Exists(path) && !File.Exists(path)) return false;
        _config.Current.DesktopLivelyWallpapers[key] = path;
        _config.Current.DesktopWallpapers.Remove(key);
        _config.Current.DesktopWeWallpapers.Remove(key);
        _config.Save();
        if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase))
        {
            ApplyForDesktop(key, forceCloseDynamic: true);
        }
        return true;
    }

    public string? GetLivelyWallpaper(string key) =>
        _config.Current.DesktopLivelyWallpapers.TryGetValue(key, out var p) ? p : null;

    public void RestoreOriginal()
    {
        Interlocked.Increment(ref _dynamicOpVersion);

        // 先排空动态壁纸操作，再设置静态壁纸，避免在途 CLI 覆盖恢复结果。
        var acquired = _dynamicGate.Wait(TimeSpan.FromSeconds(1));
        if (!acquired)
        {
            AppLogger.Warn("退出：动态壁纸操作未在超时内完成，跳过恢复以避免 CLI 并发。");
            return;
        }
        try
        {
            var weTouched = _weSuppressedByUs || _weControlledByUs;
            var livelyTouched = _livelySuppressedByUs || _livelyControlledByUs;

            // 退出时只恢复一个动态壁纸引擎（优先 WE），避免 WE 与 Lively 同时恢复再次抢层
            if (weTouched &&
                !string.IsNullOrEmpty(_originalWeWallpaper) &&
                File.Exists(_originalWeWallpaper) &&
                WallpaperEngineService.IsRunning())
            {
                try
                {
                    if (livelyTouched && !_livelySuppressedByUs && LivelyWallpaperService.IsRunning())
                    {
                        LivelyWallpaperService.CloseWallpaperAsync().Wait(TimeSpan.FromSeconds(2));
                    }
                    WallpaperEngineService.ApplyWallpaperAsync(_originalWeWallpaper)
                        .Wait(TimeSpan.FromSeconds(3));
                    _weSuppressedByUs = false;
                    _weControlledByUs = false;
                    AppLogger.Info("退出：已恢复原 Wallpaper Engine 壁纸");
                    if (_config.Current.EnableDesktopWallpaper && !string.IsNullOrEmpty(_originalWallpaper))
                    {
                        WallpaperService.Set(_originalWallpaper);
                        AppLogger.Info("退出：已恢复原壁纸");
                    }
                    return;
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"退出恢复 WE 壁纸失败：{ex.Message}");
                }
            }

            if (livelyTouched &&
                !string.IsNullOrEmpty(_originalLivelyWallpaper) &&
                (File.Exists(_originalLivelyWallpaper) || Directory.Exists(_originalLivelyWallpaper)) &&
                LivelyWallpaperService.IsRunning())
            {
                try
                {
                    if (weTouched && !_weSuppressedByUs && WallpaperEngineService.IsRunning())
                    {
                        WallpaperEngineService.CloseWallpaperAsync().Wait(TimeSpan.FromSeconds(2));
                    }
                    LivelyWallpaperService.ApplyWallpaperAsync(_originalLivelyWallpaper)
                        .Wait(TimeSpan.FromSeconds(3));
                    _livelySuppressedByUs = false;
                    _livelyControlledByUs = false;
                    AppLogger.Info("退出：已恢复原 Lively 壁纸");
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"退出恢复 Lively 壁纸失败：{ex.Message}");
                }
            }

            if (_config.Current.EnableDesktopWallpaper && !string.IsNullOrEmpty(_originalWallpaper))
            {
                WallpaperService.Set(_originalWallpaper);
                AppLogger.Info("退出：已恢复原壁纸");
            }
        }
        finally
        {
            if (acquired)
            {
                _dynamicGate.Release();
            }
        }
    }
}
