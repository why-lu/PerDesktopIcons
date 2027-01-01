using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// 每桌面壁纸协调器：统一调度系统静态壁纸、Wallpaper Engine、Lively Wallpaper 与 frame-rust，
/// 多源串行协同、自动互相退让（WE closeWallpaper / Lively closewp / frame-rust 结束 worker），
/// 避免动态引擎与系统/Bing 静态壁纸之间互相抢层或遮挡，并在切回默认桌面或退出时无损恢复。
/// </summary>
public sealed class WallpaperCoordinator
{
    private readonly ConfigService _config;
    // 配置里的壁纸字典会被 UI 线程（选择/清除壁纸）与切换线程（ExecuteSwitchAsync 调用 ApplyForDesktop）
    // 同时读写；Dictionary 并发读写没有线程安全保证，这里统一加锁保护。
    private readonly object _configLock = new();
    private string _originalWallpaper;
    private readonly SemaphoreSlim _dynamicGate = new(1, 1);
    private string? _originalWeWallpaper;
    private string? _originalLivelyWallpaper;
    private string? _originalFrameRustWallpaper;
    private bool _weSnapshotAttempted;
    private bool _livelySnapshotAttempted;
    private bool _frameRustSnapshotAttempted;
    private bool _weSuppressedByUs;
    private bool _weControlledByUs;
    private bool _livelySuppressedByUs;
    private bool _livelyControlledByUs;
    private bool _frameRustSuppressedByUs;
    private bool _frameRustControlledByUs;
    private long _dynamicOpVersion;

    public WallpaperCoordinator(ConfigService config)
    {
        _config = config;
        var current = WallpaperService.GetCurrent();
        var storedOriginal = _config.Current.OriginalWallpaper;
        var hasStoredOriginal = !string.IsNullOrWhiteSpace(storedOriginal);
        var storedOriginalExists = hasStoredOriginal && File.Exists(storedOriginal);
        // 上次正常退出会删除 session.json；若它仍存在说明上次异常退出，
        // 此时配置里的原壁纸才是恢复基线，不能拿当前（可能是程序设置的）壁纸覆盖它。
        var previousSessionClean = !File.Exists(Path.Combine(_config.ConfigDirectory, "session.json"));
        // 首次运行、原壁纸路径已失效、静态功能未开启、或上次正常退出时，刷新为用户当前真实壁纸：
        // 修复“正常退出期间用户换了系统壁纸，下次启动仍沿用旧路径，退出时又把新壁纸覆盖掉”的问题。
        if (!string.IsNullOrEmpty(current) &&
            WallpaperSourceMath.ShouldRefreshOriginalWallpaper(
                hasStoredOriginal, storedOriginalExists,
                _config.Current.EnableDesktopWallpaper, previousSessionClean) &&
            !string.Equals(storedOriginal, current, StringComparison.OrdinalIgnoreCase))
        {
            _config.Current.OriginalWallpaper = current;
            _config.Save();
        }
        _originalWallpaper = _config.Current.OriginalWallpaper;
    }

    public void ApplyForDesktop(string key, bool forceCloseDynamic = false, bool restoreOriginalWhenStaticDisabled = false)
    {
        if (!IconSyncMath.IsValidDesktopKey(key))
        {
            return;
        }

        bool enableWe, enableLively, enableFrameRust, enableStatic;
        string? wpWe, wpLively, wpFrameRust, wpStatic;
        lock (_configLock)
        {
            var cfg = _config.Current;
            enableWe = cfg.EnableWallpaperEngineSync;
            enableLively = cfg.EnableLivelySync;
            enableFrameRust = cfg.EnableFrameRustSync;
            enableStatic = cfg.EnableDesktopWallpaper;
            cfg.DesktopWeWallpapers.TryGetValue(key, out wpWe);
            cfg.DesktopLivelyWallpapers.TryGetValue(key, out wpLively);
            cfg.DesktopFrameRustWallpapers.TryGetValue(key, out wpFrameRust);
            cfg.DesktopWallpapers.TryGetValue(key, out wpStatic);
        }
        var wePath = ResolveExistingPath(wpWe, allowDirectory: false);
        var livelyPath = ResolveExistingPath(wpLively, allowDirectory: true);
        var frameRustPath = ResolveExistingPath(wpFrameRust, allowDirectory: true);
        var staticPath = ResolveExistingImage(wpStatic);

        // 静态壁纸立即生效（若该桌面不是动态壁纸桌面）；关闭静态同步时允许一次性恢复原壁纸
        var isDynamicDesktop = (enableWe && wePath is not null) ||
                               (enableLively && livelyPath is not null) ||
                               (enableFrameRust && frameRustPath is not null);
        string? immediateStatic = null;
        if (!isDynamicDesktop)
        {
            if (enableStatic)
            {
                immediateStatic = staticPath ?? (!string.IsNullOrEmpty(_originalWallpaper) ? _originalWallpaper : null);
            }
            else if (restoreOriginalWhenStaticDisabled)
            {
                immediateStatic = !string.IsNullOrEmpty(_originalWallpaper) ? _originalWallpaper : null;
            }
        }

        // 版本号必须在任何实际壁纸写入前递增；静态壁纸写入与动态引擎调度统一放进串行闸门，
        // 否则快速连续切换桌面时，旧任务的动态打开/静态回写可能与新桌面的静态写入交错，
        // 导致后一次切换的壁纸被已过期的旧任务覆盖。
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

                if (!string.IsNullOrEmpty(immediateStatic))
                {
                    SetStaticWallpaperIfChanged(immediateStatic);
                }

                var isWeRunning = WallpaperEngineService.IsRunning();
                var isLivelyRunning = LivelyWallpaperService.IsRunning();
                var isFrameRustRunning = FrameRustWallpaperService.IsRunning();
                if (!isWeRunning)
                {
                    _weSuppressedByUs = false;
                }
                if (!isLivelyRunning)
                {
                    _livelySuppressedByUs = false;
                }
                if (!isFrameRustRunning)
                {
                    _frameRustSuppressedByUs = false;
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
                    forceCloseDynamic: forceCloseDynamic,
                    enableFrameRust: enableFrameRust,
                    frameRustPath: frameRustPath,
                    originalFrameRustWallpaper: _originalFrameRustWallpaper,
                    isFrameRustRunning: isFrameRustRunning,
                    frameRustSuppressedByUs: _frameRustSuppressedByUs,
                    frameRustControlledByUs: _frameRustControlledByUs);

                if (plan.WeAction == WallpaperSourceMath.DynamicWallpaperAction.None &&
                    plan.LivelyAction == WallpaperSourceMath.DynamicWallpaperAction.None &&
                    plan.FrameRustAction == WallpaperSourceMath.DynamicWallpaperAction.None)
                {
                    return;
                }

                // 阶段 1：先让需要退让的动态壁纸引擎撤下 WorkerW 覆盖层
                var closedAny = false;
                if (plan.WeAction == WallpaperSourceMath.DynamicWallpaperAction.Close)
                {
                    CaptureOriginalWeOnce(isWeRunning);
                    if (await WallpaperEngineService.CloseWallpaperAsync().ConfigureAwait(false))
                    {
                        _weSuppressedByUs = true;
                        // 能走到 Close 说明目标桌面并不使用 WE（使用时会返回 Open），清除“本程序控制中”标记
                        _weControlledByUs = false;
                        closedAny = true;
                    }
                }

                if (version != Volatile.Read(ref _dynamicOpVersion))
                {
                    return;
                }

                if (plan.LivelyAction == WallpaperSourceMath.DynamicWallpaperAction.Close)
                {
                    CaptureOriginalLivelyOnce(isLivelyRunning);
                    if (await LivelyWallpaperService.CloseWallpaperAsync().ConfigureAwait(false))
                    {
                        _livelySuppressedByUs = true;
                        _livelyControlledByUs = false;
                        closedAny = true;
                    }
                }

                if (version != Volatile.Read(ref _dynamicOpVersion))
                {
                    return;
                }

                if (plan.FrameRustAction == WallpaperSourceMath.DynamicWallpaperAction.Close)
                {
                    CaptureOriginalFrameRustOnce(isFrameRustRunning);
                    if (await FrameRustWallpaperService.CloseWallpaperAsync().ConfigureAwait(false))
                    {
                        _frameRustSuppressedByUs = true;
                        _frameRustControlledByUs = false;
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
                        CaptureOriginalWeOnce(WallpaperEngineService.IsRunning());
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
                        CaptureOriginalLivelyOnce(LivelyWallpaperService.IsRunning());
                    }
                    if (await LivelyWallpaperService.ApplyWallpaperAsync(plan.LivelyWallpaperPath).ConfigureAwait(false))
                    {
                        _livelySuppressedByUs = false;
                        _livelyControlledByUs = !plan.IsRestoringOriginalLively;
                    }
                }
                else if (plan.FrameRustAction == WallpaperSourceMath.DynamicWallpaperAction.Open &&
                         !string.IsNullOrEmpty(plan.FrameRustWallpaperPath))
                {
                    if (!plan.IsRestoringOriginalFrameRust)
                    {
                        CaptureOriginalFrameRustOnce(FrameRustWallpaperService.IsRunning());
                    }
                    if (await FrameRustWallpaperService.ApplyWallpaperAsync(
                            plan.FrameRustWallpaperPath,
                            () => version == Volatile.Read(ref _dynamicOpVersion)).ConfigureAwait(false))
                    {
                        _frameRustSuppressedByUs = false;
                        _frameRustControlledByUs = !plan.IsRestoringOriginalFrameRust;
                    }
                }
                else if (closedAny &&
                         !string.IsNullOrEmpty(immediateStatic))
                {
                    // 动态引擎退让时可能把系统壁纸还原成它接管前的旧图，退让完成后需要重新校正为目标静态壁纸
                    SetStaticWallpaperIfChanged(immediateStatic);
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

    /// <summary>仅在当前系统壁纸与目标不同时才写入，避免重复设置同一路径导致桌面闪烁。</summary>
    private static void SetStaticWallpaperIfChanged(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }
        var current = WallpaperService.GetCurrent();
        if (string.Equals(current, path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        if (WallpaperService.Set(path))
        {
            AppLogger.Info($"切换壁纸：{Path.GetFileName(path)}");
        }
    }

    private void CaptureOriginalWeOnce(bool runningNow)
    {
        if (_weSnapshotAttempted) return;
        _weSnapshotAttempted = true;
        // 只有接管前 WE 进程确实在运行，读到的壁纸才是用户原本正在使用的壁纸；
        // 否则配置里只是历史遗留路径，不能因为本程序稍后拉起 WE，就在切回默认桌面或退出时把它恢复出来。
        if (!runningNow) return;
        var detected = WallpaperEngineService.GetCurrentWallpaperFromCli()
                       ?? WallpaperEngineService.GetCurrentWallpaper();
        if (!string.IsNullOrEmpty(detected) && File.Exists(detected))
        {
            _originalWeWallpaper = detected;
        }
    }

    private void CaptureOriginalLivelyOnce(bool runningNow)
    {
        if (_livelySnapshotAttempted) return;
        _livelySnapshotAttempted = true;
        // 同上：Lively 未运行时 WallpaperLayout.json 里是上次使用过的历史壁纸，不能当成“原壁纸”恢复。
        if (!runningNow) return;
        var detected = LivelyWallpaperService.GetCurrentWallpaper();
        if (!string.IsNullOrEmpty(detected))
        {
            _originalLivelyWallpaper = detected;
        }
    }

    private void CaptureOriginalFrameRustOnce(bool runningNow)
    {
        if (_frameRustSnapshotAttempted) return;
        _frameRustSnapshotAttempted = true;
        // 只有启动前 frame-rust 确实在运行（存在活跃 worker）时，settings.json 里保存的壁纸才是用户原壁纸；
        // 否则那只是历史遗留路径，不能因为本程序退出/切回默认桌面就擅自把 worker 重新拉起来。
        if (!runningNow)
        {
            return;
        }
        var detected = FrameRustWallpaperService.GetCurrentWallpaper();
        if (!string.IsNullOrEmpty(detected))
        {
            _originalFrameRustWallpaper = detected;
        }
    }

    private static string? ResolveExistingPath(string? path, bool allowDirectory)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var full = Path.GetFullPath(path.Trim());
            if (allowDirectory ? (Directory.Exists(full) || File.Exists(full)) : File.Exists(full))
            {
                return full;
            }
        }
        catch
        {
            // 非法路径按未配置处理
        }
        return null;
    }

    private static string? ResolveExistingImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var full = Path.GetFullPath(path.Trim());
            return WallpaperService.IsValidImage(full) ? full : null;
        }
        catch
        {
            return null;
        }
    }

    public bool SetWallpaper(string key, string? path, string currentKey)
    {
        if (!IconSyncMath.IsValidDesktopKey(key)) return false;
        if (path is null)
        {
            lock (_configLock)
            {
                _config.Current.DesktopWallpapers.Remove(key);
            }
            _config.Save();
            if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase))
            {
                ApplyForDesktop(key);
            }
            return true;
        }

        var fullPath = ResolveExistingImage(path);
        if (fullPath is null) return false;
        lock (_configLock)
        {
            _config.Current.DesktopWallpapers[key] = fullPath;
            // 同一桌面单源互斥：选择静态/Bing 壁纸时清除该桌面旧的动态壁纸绑定，避免被动态引擎顶掉
            _config.Current.DesktopWeWallpapers.Remove(key);
            _config.Current.DesktopLivelyWallpapers.Remove(key);
            _config.Current.DesktopFrameRustWallpapers.Remove(key);
        }
        _config.Save();
        if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase))
        {
            ApplyForDesktop(key, forceCloseDynamic: true);
        }
        return true;
    }

    public string? GetWallpaper(string key)
    {
        lock (_configLock)
        {
            return _config.Current.DesktopWallpapers.TryGetValue(key, out var p) ? p : null;
        }
    }

    public bool SetWeWallpaper(string key, string? path, string currentKey)
    {
        if (!IconSyncMath.IsValidDesktopKey(key)) return false;
        if (path is null)
        {
            lock (_configLock)
            {
                _config.Current.DesktopWeWallpapers.Remove(key);
            }
            _config.Save();
            if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase))
            {
                ApplyForDesktop(key);
            }
            return true;
        }

        var fullPath = ResolveExistingPath(path, allowDirectory: false);
        if (fullPath is null) return false;
        lock (_configLock)
        {
            _config.Current.DesktopWeWallpapers[key] = fullPath;
            _config.Current.DesktopWallpapers.Remove(key);
            _config.Current.DesktopLivelyWallpapers.Remove(key);
            _config.Current.DesktopFrameRustWallpapers.Remove(key);
        }
        _config.Save();
        if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase))
        {
            ApplyForDesktop(key, forceCloseDynamic: true);
        }
        return true;
    }

    public string? GetWeWallpaper(string key)
    {
        lock (_configLock)
        {
            return _config.Current.DesktopWeWallpapers.TryGetValue(key, out var p) ? p : null;
        }
    }

    public bool SetLivelyWallpaper(string key, string? path, string currentKey)
    {
        if (!IconSyncMath.IsValidDesktopKey(key)) return false;
        if (path is null)
        {
            lock (_configLock)
            {
                _config.Current.DesktopLivelyWallpapers.Remove(key);
            }
            _config.Save();
            if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase))
            {
                ApplyForDesktop(key);
            }
            return true;
        }

        var fullPath = ResolveExistingPath(path, allowDirectory: true);
        if (fullPath is null) return false;
        lock (_configLock)
        {
            _config.Current.DesktopLivelyWallpapers[key] = fullPath;
            _config.Current.DesktopWallpapers.Remove(key);
            _config.Current.DesktopWeWallpapers.Remove(key);
            _config.Current.DesktopFrameRustWallpapers.Remove(key);
        }
        _config.Save();
        if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase))
        {
            ApplyForDesktop(key, forceCloseDynamic: true);
        }
        return true;
    }

    public string? GetLivelyWallpaper(string key)
    {
        lock (_configLock)
        {
            return _config.Current.DesktopLivelyWallpapers.TryGetValue(key, out var p) ? p : null;
        }
    }

    public bool SetFrameRustWallpaper(string key, string? path, string currentKey)
    {
        if (!IconSyncMath.IsValidDesktopKey(key)) return false;
        if (path is null)
        {
            lock (_configLock)
            {
                _config.Current.DesktopFrameRustWallpapers.Remove(key);
            }
            _config.Save();
            if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase))
            {
                ApplyForDesktop(key);
            }
            return true;
        }

        var fullPath = ResolveExistingPath(path, allowDirectory: true);
        if (fullPath is null) return false;
        lock (_configLock)
        {
            _config.Current.DesktopFrameRustWallpapers[key] = fullPath;
            _config.Current.DesktopWallpapers.Remove(key);
            _config.Current.DesktopWeWallpapers.Remove(key);
            _config.Current.DesktopLivelyWallpapers.Remove(key);
        }
        _config.Save();
        if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase))
        {
            ApplyForDesktop(key, forceCloseDynamic: true);
        }
        return true;
    }

    public string? GetFrameRustWallpaper(string key)
    {
        lock (_configLock)
        {
            return _config.Current.DesktopFrameRustWallpapers.TryGetValue(key, out var p) ? p : null;
        }
    }

    /// <summary>统计当前有多少个虚拟桌面把该路径设为静态/Bing 壁纸。</summary>
    public int CountDesktopsUsingWallpaper(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return 0;
        lock (_configLock)
        {
            return _config.Current.DesktopWallpapers.Values.Count(
                value => string.Equals(value, path, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// 从自定义壁纸库删除一张导入的图片：同时清除引用它的所有桌面绑定，若当前桌面正在使用则立即回落。
    /// 只允许删除自定义壁纸库目录内的普通文件（拒绝链接与被重定向的目录链）。
    /// </summary>
    public (bool Deleted, int ClearedDesktops, bool CurrentDesktopAffected) RemoveCustomWallpaper(string path, string currentKey)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return (false, 0, false);
        }
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch
        {
            return (false, 0, false);
        }
        if (!CustomWallpaperService.IsPathInsideLibrary(full))
        {
            return (false, 0, false);
        }
        if (!IconFileMover.IsPathChainFreeOfLinks(CustomWallpaperService.DirectoryPath) ||
            !File.Exists(full) || IconFileMover.IsLinkFile(full))
        {
            return (false, 0, false);
        }
        try
        {
            IconFileMover.DeleteFileForce(full);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"删除自定义壁纸失败：{ex.Message}");
            return (false, 0, false);
        }
        WallpaperService.EvictThumbnailCache(full);

        var clearedKeys = new List<string>();
        var originalCleared = false;
        lock (_configLock)
        {
            foreach (var (key, value) in _config.Current.DesktopWallpapers.ToList())
            {
                if (string.Equals(value, full, StringComparison.OrdinalIgnoreCase))
                {
                    clearedKeys.Add(key);
                    _config.Current.DesktopWallpapers.Remove(key);
                }
            }
            // 若该文件恰好是启动时记录的“原壁纸”基线（例如用户曾把导入的图片设为系统壁纸后再启动程序），
            // 一并清掉引用，避免退出恢复或回退时再去设置一个已删除的文件。
            if (string.Equals(_config.Current.OriginalWallpaper, full, StringComparison.OrdinalIgnoreCase))
            {
                _config.Current.OriginalWallpaper = string.Empty;
                _originalWallpaper = string.Empty;
                originalCleared = true;
            }
        }
        if (clearedKeys.Count > 0 || originalCleared)
        {
            _config.Save();
        }
        var currentAffected = clearedKeys.Any(key => string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase));
        if (currentAffected)
        {
            ApplyForDesktop(currentKey);
        }
        return (true, clearedKeys.Count, currentAffected);
    }

    public bool RestoreOriginal()
    {
        Interlocked.Increment(ref _dynamicOpVersion);

        // 先排空动态壁纸操作，再设置静态壁纸，避免在途 CLI 覆盖恢复结果。
        // 在途的 frame-rust 首帧等待/引擎退让通常 1~3 秒才结束（版本号已递增会让其尽快收尾），
        // 等待过短（原来 1 秒）会直接放弃恢复，导致退出后残留本程序拉起的动态壁纸 worker。
        var acquired = _dynamicGate.Wait(TimeSpan.FromSeconds(5));
        if (!acquired)
        {
            AppLogger.Warn("退出：动态壁纸操作未在超时内完成，跳过恢复以避免 CLI 并发。");
            return false;
        }
        try
        {
            var weTouched = _weSuppressedByUs || _weControlledByUs;
            var livelyTouched = _livelySuppressedByUs || _livelyControlledByUs;
            var frameRustTouched = _frameRustSuppressedByUs || _frameRustControlledByUs;
            var restoredDynamic = false;
            var restoredFrameRust = false;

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
                    if (frameRustTouched && !_frameRustSuppressedByUs && FrameRustWallpaperService.IsRunning())
                    {
                        FrameRustWallpaperService.CloseWallpaperAsync().Wait(TimeSpan.FromSeconds(2));
                    }
                    var applyTask = WallpaperEngineService.ApplyWallpaperAsync(_originalWeWallpaper);
                    if (applyTask.Wait(TimeSpan.FromSeconds(3)) && applyTask.Result)
                    {
                        _weSuppressedByUs = false;
                        _weControlledByUs = false;
                        AppLogger.Info("退出：已恢复原 Wallpaper Engine 壁纸");
                        if (_config.Current.EnableDesktopWallpaper && !string.IsNullOrEmpty(_originalWallpaper))
                        {
                            WallpaperService.Set(_originalWallpaper);
                            AppLogger.Info("退出：已恢复原壁纸");
                        }
                        return true;
                    }
                    // 命令失败时不能当作已恢复并直接返回：继续尝试恢复其它被改动的壁纸引擎与静态原壁纸。
                    AppLogger.Warn("退出：恢复原 Wallpaper Engine 壁纸未成功");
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
                    if (frameRustTouched && !_frameRustSuppressedByUs && FrameRustWallpaperService.IsRunning())
                    {
                        FrameRustWallpaperService.CloseWallpaperAsync().Wait(TimeSpan.FromSeconds(2));
                    }
                    var applyTask = LivelyWallpaperService.ApplyWallpaperAsync(_originalLivelyWallpaper);
                    if (applyTask.Wait(TimeSpan.FromSeconds(3)) && applyTask.Result)
                    {
                        _livelySuppressedByUs = false;
                        _livelyControlledByUs = false;
                        restoredDynamic = true;
                        AppLogger.Info("退出：已恢复原 Lively 壁纸");
                    }
                    else
                    {
                        AppLogger.Warn("退出：恢复原 Lively 壁纸未成功");
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"退出恢复 Lively 壁纸失败：{ex.Message}");
                }
            }

            if (!restoredDynamic &&
                frameRustTouched &&
                !string.IsNullOrEmpty(_originalFrameRustWallpaper) &&
                (File.Exists(_originalFrameRustWallpaper) || Directory.Exists(_originalFrameRustWallpaper)))
            {
                try
                {
                    if (weTouched && !_weSuppressedByUs && WallpaperEngineService.IsRunning())
                    {
                        WallpaperEngineService.CloseWallpaperAsync().Wait(TimeSpan.FromSeconds(2));
                    }
                    if (livelyTouched && !_livelySuppressedByUs && LivelyWallpaperService.IsRunning())
                    {
                        LivelyWallpaperService.CloseWallpaperAsync().Wait(TimeSpan.FromSeconds(2));
                    }
                    var applyTask = FrameRustWallpaperService.ApplyWallpaperAsync(_originalFrameRustWallpaper);
                    if (applyTask.Wait(TimeSpan.FromSeconds(4)) && applyTask.Result)
                    {
                        restoredFrameRust = true;
                        _frameRustSuppressedByUs = false;
                        _frameRustControlledByUs = false;
                        AppLogger.Info("退出：已恢复原 frame-rust 壁纸");
                    }
                    else
                    {
                        AppLogger.Warn("退出：恢复原 frame-rust 壁纸未成功");
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"退出恢复 frame-rust 壁纸失败：{ex.Message}");
                }
            }

            // 启动前没有可恢复的 frame-rust 壁纸（或恢复失败）：结束本程序拉起的 worker，
            // 避免应用退出后留下脱管的 frame-tools 进程继续显示本程序设置的动态壁纸。
            if (frameRustTouched && !restoredFrameRust)
            {
                try
                {
                    if (FrameRustWallpaperService.IsRunning())
                    {
                        FrameRustWallpaperService.CloseWallpaperAsync().Wait(TimeSpan.FromSeconds(2));
                    }
                    _frameRustSuppressedByUs = false;
                    _frameRustControlledByUs = false;
                    AppLogger.Info("退出：已结束 frame-rust worker（没有需要恢复的原 frame-rust 壁纸）");
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"退出关闭 frame-rust worker 失败：{ex.Message}");
                }
            }

            // 本程序改动过的 WE / Lively 若没有可恢复的原壁纸（或恢复失败），主动撤下其壁纸，
            // 避免退出后继续显示本程序设置的动态壁纸。若已恢复 Lively 或 frame-rust，对应分支里已经关闭过其它引擎。
            if (weTouched && !restoredDynamic && !restoredFrameRust)
            {
                try
                {
                    if (WallpaperEngineService.IsRunning())
                    {
                        WallpaperEngineService.CloseWallpaperAsync().Wait(TimeSpan.FromSeconds(2));
                    }
                    _weSuppressedByUs = false;
                    _weControlledByUs = false;
                    AppLogger.Info("退出：已撤下 Wallpaper Engine 壁纸（没有需要恢复的原 WE 壁纸）");
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"退出关闭 WE 壁纸失败：{ex.Message}");
                }
            }

            if (livelyTouched && !restoredDynamic && !restoredFrameRust)
            {
                try
                {
                    if (LivelyWallpaperService.IsRunning())
                    {
                        LivelyWallpaperService.CloseWallpaperAsync().Wait(TimeSpan.FromSeconds(2));
                    }
                    _livelySuppressedByUs = false;
                    _livelyControlledByUs = false;
                    AppLogger.Info("退出：已撤下 Lively 壁纸（没有需要恢复的原 Lively 壁纸）");
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"退出关闭 Lively 壁纸失败：{ex.Message}");
                }
            }

            if (_config.Current.EnableDesktopWallpaper && !string.IsNullOrEmpty(_originalWallpaper))
            {
                WallpaperService.Set(_originalWallpaper);
                AppLogger.Info("退出：已恢复原壁纸");
            }
            return true;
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
