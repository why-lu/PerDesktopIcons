using System.Text.Json;
using PerDesktopIcons.Models;
using PerDesktopIcons.Native;

namespace PerDesktopIcons.Services;

/// <summary>
/// A2 模式编排服务：协调桌面切换状态机、实时文件对账、坐标保存/还原与多源壁纸。
/// 具体职责拆分到 IconFileMover（文件搬移与迁移）、UndoStore（撤销备份）、
/// WallpaperCoordinator（壁纸调度）、DesktopSwitchQueue（串行切换防丢目标）。
/// </summary>
public sealed class DesktopIconSyncService : IDisposable
{
    private const string PublicSuffix = "（公共）";

    private readonly ConfigService _config;
    private readonly DesktopService _desktops;
    private readonly DesktopIconLayout _layout = new();
    private readonly IconFileMover _mover;
    private readonly UndoStore _undo;
    private readonly WallpaperCoordinator _wallpapers;
    private readonly SessionJournal _journal;
    private readonly ExitIconSyncService _exitIconSync;
    private readonly IconChangeBackupService _changeBackup = new(AppPaths.IconChangeBackups);
    private readonly DesktopSwitchQueue _switchQueue = new();
    private readonly object _sync = new();
    private readonly object _reconcileGate = new();

    private string _currentKey = string.Empty;
    private volatile bool _disposed;
    private volatile bool _movingFiles;
    private DateTime _lastSwitchAt = DateTime.MinValue;
    private Timer? _scanTimer;
    private Timer? _fsDebounce;
    private FileSystemWatcher? _userWatcher;
    private FileSystemWatcher? _publicWatcher;
    private CancellationTokenSource? _moveApplyCts;

    /// <summary>
    /// 切换桌面时因文件被其它程序占用（如 WPS 打开的 docx）而未能移出桌面的图标。
    /// key 为文件名，value 为它本应归属的桌面 key，便于占用解除后归位。
    /// </summary>
    private readonly Dictionary<string, string> _blockedByLock = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 正在执行的定时器/防抖回调计数。Timer.Dispose() 不等待在途回调，
    /// Dispose 需据此排空后再做基准桌面恢复，避免两组文件操作并发争抢。
    /// </summary>
    private int _inFlightCallbacks;
    private readonly ManualResetEventSlim _callbacksIdle = new(true);

    /// <summary>
    /// 因切换后 3 秒冷却而错过坐标保存的桌面 key。冷却结束后由定时器补抓一次，
    /// 避免"切换后 3 秒内又切走/退出"导致该桌面布局永久丢失。
    /// </summary>
    private readonly HashSet<string> _pendingPositionSaveKeys = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>图标清单发生变化（纳入新图标、清理已删除图标或切换桌面）时通知设置窗口刷新。</summary>
    public event Action? IconsChanged;

    public string UserDesktop => _mover.UserDesktop;
    public string PublicDesktop => _mover.PublicDesktop;
    public bool IsOneDriveDesktop => IconSyncMath.IsOneDrivePath(UserDesktop);
    public string CurrentDisplaySignature => GetCurrentDisplaySignature();
    public bool IsVisible { get; private set; } = true;
    public bool CanUndo => _undo.CanUndo && !_disposed;

    /// <summary>手动创建一份当前桌面（用户+公共）的冷备份快照。</summary>
    public DesktopBackupManifest CreateManualBackup() =>
        InitialBackupService.CreateManualBackup(UserDesktop, PublicDesktop, AppPaths.Backups);

    public DesktopIconSyncService(ConfigService config, DesktopService desktops)
    {
        _config = config;
        _desktops = desktops;
        var userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var publicDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

        _mover = new IconFileMover(AppPaths.DesktopIcons, userDesktop, publicDesktop);
        _undo = new UndoStore(config.ConfigDirectory, AppPaths.Undo);
        _wallpapers = new WallpaperCoordinator(config);
        _journal = new SessionJournal(config.ConfigDirectory);
        _exitIconSync = new ExitIconSyncService(_mover, config.ConfigDirectory);

        _undo.Load();

        // 先做跨盘/旧目录平滑迁移，再做崩溃恢复，确保升级前滞留在旧盘目录的文件也能正确归位。
        _mover.MigrateLegacyStores(_config.Current.DesktopIconSets.Keys.ToList(), AppPaths.LegacyExeDriveDesktopIcons);

        var initialKey = _desktops.CurrentKey;
        if (!IconSyncMath.IsValidDesktopKey(initialKey) &&
            IconSyncMath.IsValidDesktopKey(_config.Current.BaselineDesktopKey))
        {
            initialKey = _config.Current.BaselineDesktopKey;
        }

        // 先回收上次正常退出时临时同步到系统桌面的其他桌面副本，把桌面恢复到退出前各桌面的图标分配；
        // 必须放在崩溃恢复与基准桌面交接之前，避免这些副本被误纳入当前桌面或被当成基准桌面图标搬走。
        _exitIconSync.RestoreOnStartup(initialKey);

        // 崩溃恢复必须在启动 watcher 之前完成，避免恢复过程触发文件监听误判归属。
        // 传入本次启动将接管的桌面 key，避免把非当前桌面的图标也倒回真实桌面导致跨桌面污染。
        var recoveredFromCrash = RecoverFromCrashIfNeeded(initialKey);

        _currentKey = initialKey;
        var isFirstEverRun = string.IsNullOrEmpty(_config.Current.BaselineDesktopKey)
                             && _config.Current.DesktopIconSets.Count == 0;
        if (isFirstEverRun)
        {
            try
            {
                var initial = InitialBackupService.EnsureInitialBackup(UserDesktop, PublicDesktop, AppPaths.Backups);
                if (initial is not null)
                {
                    AppLogger.Info($"首次运行自动备份原始桌面完成：已备份 {initial.CopiedCount} 个文件，跳过大文件 {initial.SkippedLargeFiles.Count} 个，目录={AppPaths.Backups}");
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"首次运行自动备份原始桌面失败（不影响启动）：{ex.Message}");
            }
        }

        // 写入侧守卫：key 无效（Explorer 未就绪/COM 异常返回 "unknown"）时，绝不建目录、不写配置清单、
        // 不纳入桌面文件。否则会把真实桌面的全部图标登记到 unknown 名下，随后第一次切换就把它们
        // 搬进 unknown 目录，而 BaselineDesktopKey 从未被写入 → Dispose 的恢复逻辑整段被跳过，桌面永久清空。
        // 此时保持桌面原样，等定时器探测到真实 key 后再由 ExecuteSwitchAsync 正常纳管。
        var hasValidKey = IconSyncMath.IsValidDesktopKey(_currentKey);
        var baselineKey = _config.Current.BaselineDesktopKey;
        var needsBaselineHandoff = IconSyncMath.NeedsStartupBaselineHandoff(
            recoveredFromCrash, baselineKey, _currentKey);

        if (needsBaselineHandoff)
        {
            // 上次正常退出时 Dispose 已把基准桌面图标还原到真实桌面；若本次启动时 Windows 停留在另一个虚拟桌面
            // （如重启后恢复到非基准桌面，或退出软件后切桌面再启动），必须先把基准桌面图标归位回其分组目录，
            // 再把当前桌面的图标移入真实桌面，防止 ScanDesktop / AdoptNewDesktopFiles 把基准桌面图标全部误纳入当前桌面。
            AppLogger.Info($"启动时位于非基准桌面，先归位基准桌面再切入：{IconSyncMath.ShortKey(baselineKey)} -> {IconSyncMath.ShortKey(_currentKey)}");
            EnsurePublicSets();
            _journal.Write(baselineKey, _currentKey, SessionJournal.Phase.SwitchingOut);
            // 退出后到本次启动之间基准桌面图标一直留在真实桌面，可能被用户调整过位置：搬出前先补抓一次坐标
            SavePositions(baselineKey);
            MoveOutCurrent(baselineKey);
            _journal.Write(baselineKey, _currentKey, SessionJournal.Phase.SwitchingIn);
            _mover.EnsureFolder(_currentKey, DesktopSource.User);
            _mover.EnsureFolder(_currentKey, DesktopSource.Public);
            lock (_sync)
            {
                SetFor(_currentKey, DesktopSource.User);
                SetFor(_currentKey, DesktopSource.Public);
            }
            MoveInTarget(_currentKey);
            _lastSwitchAt = DateTime.UtcNow;
            _config.Save();
            DesktopIconLayout.Refresh();
        }
        else
        {
            if (hasValidKey &&
                !_config.Current.DesktopIconSets.ContainsKey(_currentKey))
            {
                _config.Current.DesktopIconSets[_currentKey] = IconFileMover.ScanDesktop(UserDesktop);
                if (string.IsNullOrEmpty(_config.Current.BaselineDesktopKey))
                {
                    _config.Current.BaselineDesktopKey = _currentKey;
                }
                _config.Save();
            }

            if (hasValidKey)
            {
                EnsurePublicSets();
                _mover.EnsureFolder(_currentKey, DesktopSource.User);
                _mover.EnsureFolder(_currentKey, DesktopSource.Public);
            }
        }

        // 建立用于发现资源管理器直接增删的基线。备份服务只保留最新恢复快照和当前基线。
        RefreshChangeBackup(externalChange: true);

        // 定时兜底：即使文件系统事件漏掉（Explorer 重启、批量粘贴等），5 秒内也会补登记。
        _scanTimer = new Timer(_ => TimerTick(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        // 文件系统事件到来后延迟合并处理，等文件写入完成、Explorer 稳定。
        _fsDebounce = new Timer(_ => ReconcileDesktopFiles(), null, Timeout.Infinite, Timeout.Infinite);
        SetupWatchers();

        _desktops.CurrentChanged += OnDesktopChanged;
        _journal.Write(_currentKey, string.Empty, SessionJournal.Phase.Running);

        if (hasValidKey)
        {
            // 启动时基线（RefreshChangeBackup）已经在上方建立；只有确实纳入了新的桌面文件时
            // 才需要再生成一份恢复快照，避免每次启动都无条件重复复制全部图标文件。
            if (AdoptNewDesktopFiles())
            {
                RefreshChangeBackup();
            }
            if (needsBaselineHandoff)
            {
                // 刚把当前桌面图标搬回真实桌面，Explorer 尚在重排，异步还原坐标与壁纸，
                // 避免立刻 CaptureAllPositionsIfChanged 用过渡坐标覆盖原布局。
                var startupKey = _currentKey;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(800);
                        if (!_disposed && IsVisible && !_switchQueue.IsSwitching &&
                            string.Equals(_currentKey, startupKey, StringComparison.OrdinalIgnoreCase))
                        {
                            await ApplyPositionsAsync(startupKey);
                            _wallpapers.ApplyForDesktop(startupKey);
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Info($"启动切入桌面还原坐标失败：{ex.Message}");
                    }
                });
            }
            else
            {
                CaptureAllPositionsIfChanged(ignoreCooldown: true);
                // 启动时当前桌面就是基准桌面（未发生基准交接）也要应用其壁纸配置，
                // 否则程序重启后当前桌面会一直停留在系统原壁纸，直到用户手动切换一次桌面。
                _wallpapers.ApplyForDesktop(_currentKey);
            }
        }
        else
        {
            AppLogger.Warn($"启动时未取得有效虚拟桌面 key（{IconSyncMath.ShortKey(_currentKey)}），本次启动暂不纳管桌面图标，等待定时器探测到真实桌面后再接管。");
        }
    }

    // ---------------------------------------------------------------- 崩溃恢复

    private bool RecoverFromCrashIfNeeded(string activeKey)
    {
        var last = _journal.Read();
        if (last is null)
        {
            return false;
        }

        var (currentKey, targetKey, phase, _) = last.Value;
        AppLogger.Info($"检测到上次异常退出：phase={phase} current={IconSyncMath.ShortKey(currentKey)} target={IconSyncMath.ShortKey(targetKey)}");

        if (IconSyncMath.IsValidDesktopKey(activeKey))
        {
            // 若重启时所在桌面与崩溃前不同（例如在桌面 2 崩溃、重启后落在桌面 1），
            // 先把崩溃前桌面的残留图标归位到各自存储目录，再只恢复当前桌面，防止 AdoptNewDesktopFiles 跨桌面污染。
            var activeUser = new HashSet<string>(_config.Current.DesktopIconSets.GetValueOrDefault(activeKey, new List<string>()), StringComparer.OrdinalIgnoreCase);
            var activePublic = new HashSet<string>(_config.Current.PublicDesktopIconSets.GetValueOrDefault(activeKey, new List<string>()), StringComparer.OrdinalIgnoreCase);
            var activeUserStore = _mover.FolderFor(activeKey, DesktopSource.User);
            var activePublicStore = _mover.FolderFor(activeKey, DesktopSource.Public);

            var staleKeys = new[] { currentKey, targetKey }
                .Where(k => IconSyncMath.IsValidDesktopKey(k) && !string.Equals(k, activeKey, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var staleKey in staleKeys)
            {
                var staleIcons = new List<(string Name, DesktopSource Source)>();
                foreach (var n in _config.Current.DesktopIconSets.GetValueOrDefault(staleKey, new List<string>()))
                {
                    if (IconSyncMath.ShouldMoveOutStaleCrashIcon(
                            activeUser.Contains(n),
                            File.Exists(Path.Combine(activeUserStore, n))))
                    {
                        staleIcons.Add((n, DesktopSource.User));
                    }
                }
                foreach (var n in _config.Current.PublicDesktopIconSets.GetValueOrDefault(staleKey, new List<string>()))
                {
                    if (IconSyncMath.ShouldMoveOutStaleCrashIcon(
                            activePublic.Contains(n),
                            File.Exists(Path.Combine(activePublicStore, n))))
                    {
                        staleIcons.Add((n, DesktopSource.Public));
                    }
                }
                if (staleIcons.Count > 0)
                {
                    _mover.MoveOut(staleKey, staleIcons, lockedName =>
                    {
                        // 被占用而滞留在桌面上的旧桌面图标必须登记归属，否则后续纳入新图标时会被误收进当前桌面
                        lock (_sync)
                        {
                            _blockedByLock[lockedName] = staleKey;
                        }
                    });
                }
            }

            var userNames = _config.Current.DesktopIconSets.GetValueOrDefault(activeKey, new List<string>());
            var publicNames = _config.Current.PublicDesktopIconSets.GetValueOrDefault(activeKey, new List<string>());
            _mover.RestoreIconsToDesktop(activeKey, userNames, publicNames);
        }
        else
        {
            // 当前桌面 key 未知时，仅恢复崩溃瞬间真正活跃的那一个桌面（绝不把两个桌面一起倒到真实桌面）
            var fallbackKey = phase == SessionJournal.Phase.SwitchingIn && IconSyncMath.IsValidDesktopKey(targetKey)
                ? targetKey
                : currentKey;
            if (IconSyncMath.IsValidDesktopKey(fallbackKey))
            {
                var userNames = _config.Current.DesktopIconSets.GetValueOrDefault(fallbackKey, new List<string>());
                var publicNames = _config.Current.PublicDesktopIconSets.GetValueOrDefault(fallbackKey, new List<string>());
                _mover.RestoreIconsToDesktop(fallbackKey, userNames, publicNames);
            }
        }
        _journal.Clear();
        return true;
    }

    // ---------------------------------------------------------------- 实时监听与定时对账

    private void SetupWatchers()
    {
        _userWatcher = CreateWatcher(UserDesktop);
        _publicWatcher = CreateWatcher(PublicDesktop);
    }

    private FileSystemWatcher? CreateWatcher(string path)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                return null;
            }
            var watcher = new FileSystemWatcher(path)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true,
            };
            watcher.Created += OnFileSystemChanged;
            watcher.Renamed += OnFileSystemChanged;
            watcher.Deleted += OnFileSystemChanged;
            return watcher;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"监听桌面失败 {path}：{ex.Message}");
            return null;
        }
    }

    private void OnFileSystemChanged(object sender, FileSystemEventArgs e)
    {
        if (_disposed || _switchQueue.IsSwitching || _movingFiles)
        {
            return;
        }
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }
            try
            {
                _fsDebounce?.Change(TimeSpan.FromMilliseconds(900), Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                // 退出流程已释放防抖定时器：事件回调线程与 Dispose 并发时安全忽略
            }
        }
    }

    private void TimerTick()
    {
        if (_disposed)
        {
            return;
        }
        EnterCallback();
        try
        {
            TimerTickCore();
        }
        catch (Exception ex)
        {
            // 定时器回调跑在线程池线程：未捕获异常会直接终止整个进程，这里兜底记录并等待下一轮
            AppLogger.Error($"桌面定时巡检异常：{ex.Message}");
        }
        finally
        {
            ExitCallback();
        }
    }

    private void TimerTickCore()
    {
        if (_disposed)
        {
            return;
        }
        if (!_switchQueue.IsSwitching)
        {
            var actual = _desktops.CurrentKey;
            if (IconSyncMath.IsValidDesktopKey(actual) &&
                !string.Equals(actual, _currentKey, StringComparison.OrdinalIgnoreCase))
            {
                AppLogger.Info($"轮询检测到桌面变化：{IconSyncMath.ShortKey(_currentKey)} -> {IconSyncMath.ShortKey(actual)}");
                EnqueueSwitch(actual);
                return;
            }
        }
        ReleaseBlockedFiles();
        ReconcileDesktopFiles();
        // 补抓此前因冷却期而错过的坐标保存，避免快速连切/切换后立刻退出时丢布局
        FlushPendingPositionSaves();
        // 单次 COM 枚举同时刷新普通图标与虚拟项坐标，减少一半 Shell.Application 开销
        CaptureAllPositionsIfChanged(ignoreCooldown: false);
    }

    private void ReleaseBlockedFiles(bool ignoreSwitching = false)
    {
        if (_disposed || (!ignoreSwitching && _switchQueue.IsSwitching) || _movingFiles)
        {
            return;
        }
        lock (_sync)
        {
            if (_blockedByLock.Count == 0)
            {
                return;
            }
            var released = new List<string>();
            foreach (var (name, ownerKey) in _blockedByLock)
            {
                if (string.Equals(ownerKey, _currentKey, StringComparison.OrdinalIgnoreCase))
                {
                    released.Add(name);
                    continue;
                }
                var source = File.Exists(Path.Combine(UserDesktop, name)) ? DesktopSource.User
                           : File.Exists(Path.Combine(PublicDesktop, name)) ? DesktopSource.Public
                           : (DesktopSource?)null;
                if (source is null)
                {
                    released.Add(name);
                    continue;
                }
                try
                {
                    _movingFiles = true;
                    try
                    {
                        if (_mover.TryMoveOut(ownerKey, name, source.Value))
                        {
                            released.Add(name);
                            AppLogger.Info($"占用解除，文件已归位：{name} -> {IconSyncMath.ShortKey(ownerKey)}");
                        }
                    }
                    finally
                    {
                        _movingFiles = false;
                    }
                }
                catch
                {
                    // 仍在使用中，下次定时再试
                }
            }
            foreach (var name in released)
            {
                _blockedByLock.Remove(name);
            }
        }
    }

    private void ReconcileDesktopFiles()
    {
        // 5 秒定时巡检与文件系统防抖回调可能并发进入：同一时刻只允许一个对账流程，
        // 否则两个线程可能同时把同一新文件纳入清单、重复生成备份或竞争配置写入。
        if (!Monitor.TryEnter(_reconcileGate))
        {
            return;
        }
        EnterCallback();
        try
        {
            var changed = PruneDeletedIcons();
            changed |= AdoptNewDesktopFiles();
            if (changed)
            {
                _config.Save();
                // 只有真正检测到外部增删时才扫描备份文件并序列化配置：
                // 原实现每 5 秒定时对账都会无条件执行 RefreshChangeBackup(externalChange:true)，
                // 即使桌面没有任何变化也会遍历全部图标目录并重新序列化整份配置，白白消耗磁盘 IO。
                RefreshChangeBackup(externalChange: true);
                IconsChanged?.Invoke();
            }
        }
        finally
        {
            ExitCallback();
            Monitor.Exit(_reconcileGate);
        }
    }

    private void EnterCallback()
    {
        if (Interlocked.Increment(ref _inFlightCallbacks) == 1)
        {
            try
            {
                _callbacksIdle.Reset();
            }
            catch (ObjectDisposedException)
            {
                // Dispose 已完成收尾，忽略（计数仍会由 ExitCallback 配平）
            }
        }
    }

    private void ExitCallback()
    {
        if (Interlocked.Decrement(ref _inFlightCallbacks) == 0)
        {
            // Dispose 可能已提前返回并释放了事件；此时不能再 Set，否则异常会抛到定时器线程上终止进程。
            // 本类从不访问 AvailableWaitHandle（不占内核句柄），故这里选择不释放、只防御性捕获。
            try
            {
                _callbacksIdle.Set();
            }
            catch (ObjectDisposedException)
            {
                // 退出流程已在收尾，忽略
            }
        }
    }

    private bool PruneDeletedIcons()
    {
        // key 无效时不碰清单：SetFor/PositionsFor 会往配置里写入 "unknown" 空条目造成污染，
        // 且此时真实桌面与分组目录的对应关系未建立，任何删除判定都不可信。
        if (_disposed || _switchQueue.IsSwitching || _movingFiles ||
            !IconSyncMath.IsValidDesktopKey(_currentKey))
        {
            return false;
        }
        try
        {
            lock (_sync)
            {
                var removed = false;
                foreach (var source in new[] { DesktopSource.User, DesktopSource.Public })
                {
                    var realDesktop = _mover.RealDesktopFor(source);
                    // 桌面目录暂时不可用（OneDrive 未就绪/网络盘断开）时无法判断文件是否被删除，
                    // 此时绝不能继续按 File.Exists == false 清理配置清单，否则会把整桌图标登记全部抹掉。
                    if (!Directory.Exists(realDesktop))
                    {
                        continue;
                    }
                    // 分组目录被替换成目录联接时 File.Exists 探测不可信（目标缺失会把所有图标误判为已删除），
                    // 此时跳过清理，保留清单等待目录恢复。
                    if (!_mover.IsStoreFolderSafe(_currentKey, source))
                    {
                        continue;
                    }
                    var store = _mover.FolderFor(_currentKey, source);
                    var names = SetFor(_currentKey, source);

                    var missing = IconSyncMath.FindMissingIcons(
                        names,
                        name => File.Exists(Path.Combine(realDesktop, name)),
                        name => File.Exists(Path.Combine(store, name)));
                    if (missing.Count == 0)
                    {
                        continue;
                    }

                    var slots = SlotsFor(_currentKey);
                    var positions = PositionsFor(_currentKey);
                    foreach (var name in missing)
                    {
                        names.Remove(name);
                        slots.Remove(name);
                        positions.Remove(name);
                        removed = true;
                        AppLogger.Info($"清理已删除桌面图标：{name}（{(source == DesktopSource.User ? "用户桌面" : "公共桌面")}）");
                    }
                }
                return removed;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"清理已删除桌面图标失败：{ex.Message}");
            return false;
        }
    }

    private bool AdoptNewDesktopFiles(bool ignoreSwitching = false)
    {
        // key 无效时绝不纳入：否则真实桌面的全部文件会被登记到 "unknown" 名下，
        // 下一次切换就把它们搬进 unknown 目录且再无恢复路径（见构造函数处的守卫说明）。
        if (_disposed || (!ignoreSwitching && _switchQueue.IsSwitching) || _movingFiles ||
            !IconSyncMath.IsValidDesktopKey(_currentKey))
        {
            return false;
        }
        try
        {
            string desktopKey;
            var added = false;
            bool shouldMoveOut;
            lock (_sync)
            {
                desktopKey = _currentKey;
                var userNames = SetFor(desktopKey, DesktopSource.User);
                var publicNames = SetFor(desktopKey, DesktopSource.Public);
                var knownUser = new HashSet<string>(userNames, StringComparer.OrdinalIgnoreCase);
                var knownPublic = new HashSet<string>(publicNames, StringComparer.OrdinalIgnoreCase);
                var slots = SlotsFor(desktopKey);
                var positions = PositionsFor(desktopKey);

                added |= AdoptFrom(UserDesktop, knownUser, knownPublic, userNames, slots, positions);
                added |= AdoptFrom(PublicDesktop, knownPublic, knownUser, publicNames, slots, positions);

                shouldMoveOut = added && !IsVisible;
                if (added)
                {
                    _config.Save();
                }
            }

            if (shouldMoveOut)
            {
                MoveOutCurrent(desktopKey);
            }
            return added;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"纳入新桌面图标失败：{ex.Message}");
            return false;
        }
    }

    private bool AdoptFrom(string directory, HashSet<string> ownKnown, HashSet<string> otherKnown,
        List<string> names, Dictionary<string, int> slots, Dictionary<string, IconPosition> positions)
    {
        var added = false;
        foreach (var name in IconFileMover.ScanDesktop(directory))
        {
            _blockedByLock.TryGetValue(name, out var blockedOwner);
            if (!IconSyncMath.ShouldAdoptAsNewIcon(
                    name,
                    ownKnown.Contains(name) || otherKnown.Contains(name),
                    blockedOwner is not null))
            {
                if (blockedOwner is not null)
                {
                    AppLogger.Info($"跳过被占用暂留文件：{name}（归属 {IconSyncMath.ShortKey(blockedOwner)}）");
                }
                continue;
            }
            ownKnown.Add(name);
            otherKnown.Add(name);
            names.Add(name);
            var slot = NextSlot(slots);
            slots[name] = slot;
            var (x, y) = IconLayoutMath.GridFor(slot);
            positions[name] = new IconPosition { X = x, Y = y };
            added = true;
            AppLogger.Info($"纳入新桌面图标：{name} -> {IconSyncMath.ShortKey(_currentKey)} ({Path.GetFileName(directory)})");
        }
        return added;
    }

    /// <summary>单次 COM 枚举同时捕获普通图标位置与虚拟项位置，省去重复创建 Shell.Application 的开销。</summary>
    private void CaptureAllPositionsIfChanged(bool ignoreCooldown)
    {
        // 与 PruneDeletedIcons/AdoptNewDesktopFiles 等写入路径保持一致：key 无效（开机自启时
        // 虚拟桌面 COM 未就绪返回 "unknown"）时，PositionsFor/CurrentNames 会通过 SetFor
        // 在配置里新建 "unknown" 空条目，并在本函数 changed 时一并写盘，污染清单真源。
        // 此时真实桌面尚未纳入管理，坐标也不该被保存，直接早退。
        if (_disposed || _switchQueue.IsSwitching || _movingFiles ||
            !IconSyncMath.IsValidDesktopKey(_currentKey))
        {
            return;
        }
        if (!ignoreCooldown && DateTime.UtcNow - _lastSwitchAt < TimeSpan.FromSeconds(3))
        {
            return;
        }
        try
        {
            var all = _layout.GetAllIncludingVirtual();
            if (all.Count == 0)
            {
                return;
            }

            lock (_sync)
            {
                var changed = false;

                // 1) 普通桌面图标位置（过滤 Explorer 最小化/休眠时的 -32000 哨兵坐标，避免覆盖用户布局）
                var savedIcons = PositionsFor(_currentKey);
                foreach (var name in CurrentNames(_currentKey))
                {
                    if (all.TryGetValue(name, out var pt) &&
                        IconLayoutMath.IsPositionValid(pt.X, pt.Y) &&
                        (!savedIcons.TryGetValue(name, out var old) || old.X != pt.X || old.Y != pt.Y))
                    {
                        savedIcons[name] = new IconPosition { X = pt.X, Y = pt.Y };
                        changed = true;
                    }
                }

                // 2) 虚拟项（回收站/此电脑等）固定坐标
                var savedVirtual = _config.Current.VirtualItemPositions;
                var hasCanonicalClsid = false;
                foreach (var (key, pt) in all)
                {
                    if (!IconLayoutMath.IsVirtualKey(key) || !IconLayoutMath.IsPositionValid(pt.X, pt.Y))
                    {
                        continue;
                    }
                    if (IconLayoutMath.IsVirtualParsingName(key[IconLayoutMath.VirtualKeyPrefix.Length..]))
                    {
                        hasCanonicalClsid = true;
                    }
                    if (!savedVirtual.TryGetValue(key, out var old) || old.X != pt.X || old.Y != pt.Y)
                    {
                        savedVirtual[key] = new IconPosition { X = pt.X, Y = pt.Y };
                        changed = true;
                    }
                }
                // 一旦已采集到规范 CLSID 虚拟项键，自动清理旧版中文/英文显示名重复键，避免回读计数重复
                if (hasCanonicalClsid)
                {
                    var legacyKeys = savedVirtual.Keys
                        .Where(k => IconLayoutMath.IsVirtualKey(k) &&
                                    !IconLayoutMath.IsVirtualParsingName(k[IconLayoutMath.VirtualKeyPrefix.Length..]))
                        .ToList();
                    foreach (var lk in legacyKeys)
                    {
                        savedVirtual.Remove(lk);
                        changed = true;
                    }
                }

                if (changed)
                {
                    _config.Save();
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"自动保存图标与虚拟项位置失败：{ex.Message}");
        }
    }

    private void EnsurePublicSets()
    {
        var sets = _config.Current.PublicDesktopIconSets;
        // 只能用"是否存在合法 key"判断初始化状态：早期版本在 COM 未就绪时写入过
        // PublicDesktopIconSets["unknown"] 空条目，若仍用 sets.Count > 0 判定，会让
        // 合法基准桌面的公共图标清单永远得不到初始化。这里同时清理这些非法条目实现自愈。
        var hasInvalidKeys = false;
        foreach (var key in sets.Keys.Where(k => !IconSyncMath.IsValidDesktopKey(k)).ToList())
        {
            sets.Remove(key);
            hasInvalidKeys = true;
        }
        if (IconSyncMath.HasAnyValidDesktopKey(sets.Keys))
        {
            if (hasInvalidKeys)
            {
                _config.Save();
            }
            return;
        }
        var baseline = string.IsNullOrEmpty(_config.Current.BaselineDesktopKey)
            ? _currentKey : _config.Current.BaselineDesktopKey;
        // 无效 key 不得作为公共桌面清单的归属：会写出 PublicDesktopIconSets["unknown"] 并被后续切换当成真实桌面。
        if (!IconSyncMath.IsValidDesktopKey(baseline))
        {
            return;
        }
        if (!sets.ContainsKey(baseline))
        {
            sets[baseline] = IconFileMover.ScanDesktop(PublicDesktop);
            var slots = SlotsFor(baseline);
            var positions = PositionsFor(baseline);
            var next = slots.Values.DefaultIfEmpty(-1).Max() + 1;
            foreach (var name in sets[baseline])
            {
                if (!slots.ContainsKey(name)) slots[name] = next++;
                if (!positions.ContainsKey(name))
                {
                    var (x, y) = IconLayoutMath.GridFor(slots[name]);
                    positions[name] = new IconPosition { X = x, Y = y };
                }
            }
            _config.Save();
        }
    }

    // ---------------------------------------------------------------- 配置集合辅助

    private IEnumerable<string> AllKeys() => _config.Current.DesktopIconSets.Keys
        .Concat(_config.Current.PublicDesktopIconSets.Keys)
        .Distinct();

    private List<string> SetFor(string key, DesktopSource source)
    {
        var sets = source == DesktopSource.User
            ? _config.Current.DesktopIconSets
            : _config.Current.PublicDesktopIconSets;
        if (!sets.TryGetValue(key, out var list))
        {
            list = new List<string>();
            sets[key] = list;
        }
        return list;
    }

    private Dictionary<string, int> SlotsFor(string key)
    {
        if (!_config.Current.IconSlots.TryGetValue(key, out var slots))
        {
            slots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            _config.Current.IconSlots[key] = slots;
        }
        return slots;
    }

    private static string GetCurrentDisplaySignature()
    {
        var w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        var h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
        var monitors = NativeMethods.GetSystemMetrics(NativeMethods.SM_CMONITORS);
        return IconLayoutMath.BuildDisplaySignature(w, h, monitors);
    }

    private Dictionary<string, IconPosition> PositionsFor(string key)
    {
        var displaySig = GetCurrentDisplaySignature();
        if (!_config.Current.IconPositionsByDisplay.TryGetValue(displaySig, out var byDesktop))
        {
            byDesktop = new Dictionary<string, Dictionary<string, IconPosition>>(StringComparer.OrdinalIgnoreCase);
            _config.Current.IconPositionsByDisplay[displaySig] = byDesktop;
        }
        if (!byDesktop.TryGetValue(key, out var positions))
        {
            positions = new Dictionary<string, IconPosition>(StringComparer.OrdinalIgnoreCase);
            // 首次进入某个分辨率档位时，继承旧版单档坐标作为起点（无缝兼容历史配置）
            if (_config.Current.IconPositions.TryGetValue(key, out var legacy))
            {
                foreach (var (name, pos) in legacy)
                {
                    positions[name] = new IconPosition { X = pos.X, Y = pos.Y };
                }
            }
            byDesktop[key] = positions;
        }
        return positions;
    }

    private static int NextSlot(Dictionary<string, int> slots) =>
        slots.Values.DefaultIfEmpty(-1).Max() + 1;

    private List<(string Name, DesktopSource Source)> AllIcons(string key)
    {
        var list = new List<(string Name, DesktopSource Source)>();
        foreach (var name in SetFor(key, DesktopSource.User)) list.Add((name, DesktopSource.User));
        foreach (var name in SetFor(key, DesktopSource.Public)) list.Add((name, DesktopSource.Public));
        var slots = SlotsFor(key);
        return UiStateMath.OrderBySlot(list, item => item.Name, slots);
    }

    private IEnumerable<string> CurrentNames(string key) => AllIcons(key).Select(i => i.Name);

    private void MoveOutCurrent(string key)
    {
        // 最后一道闸门：无效 key 绝不搬出。AllIcons(key) 会通过 SetFor 往配置写入 "unknown" 条目，
        // 随后 MoveOut 把真实桌面文件搬进 unknown 目录，而该 key 永远不会被 Dispose 恢复。
        if (!IconSyncMath.IsValidDesktopKey(key))
        {
            AppLogger.Warn($"拒绝把图标搬出到无效桌面 key（{IconSyncMath.ShortKey(key)}），保持桌面原样。");
            return;
        }

        List<(string Name, DesktopSource Source)> iconsToMove;
        lock (_sync)
        {
            iconsToMove = AllIcons(key)
                .Where(item =>
                {
                    _blockedByLock.TryGetValue(item.Name, out var blockedOwner);
                    return IconSyncMath.CanMoveOutIcon(key, blockedOwner);
                })
                .ToList();
        }

        _movingFiles = true;
        try
        {
            _mover.MoveOut(key, iconsToMove, lockedName =>
            {
                lock (_sync)
                {
                    _blockedByLock[lockedName] = key;
                }
            });
        }
        finally
        {
            _movingFiles = false;
        }
    }

    private bool MoveInTarget(string key)
    {
        if (!IconSyncMath.IsValidDesktopKey(key))
        {
            AppLogger.Warn($"拒绝从无效桌面 key（{IconSyncMath.ShortKey(key)}）移入图标。");
            return false;
        }

        // 在锁内取快照，避免与定时器/防抖线程里持锁改清单的 AdoptNewDesktopFiles 并发枚举。
        List<(string Name, DesktopSource Source)> icons;
        lock (_sync)
        {
            icons = AllIcons(key).ToList();
        }

        _movingFiles = true;
        try
        {
            return _mover.MoveIn(key, icons);
        }
        finally
        {
            _movingFiles = false;
        }
    }

    // ---------------------------------------------------------------- 位置还原与桌面切换

    private List<(string Name, int X, int Y)> BuildTargets(string key)
    {
        var slots = SlotsFor(key);
        var positions = PositionsFor(key);
        var targets = new List<(string, int, int)>();
        foreach (var (name, _) in AllIcons(key))
        {
            if (positions.TryGetValue(name, out var p) && IconLayoutMath.IsPositionValid(p.X, p.Y))
            {
                targets.Add((name, p.X, p.Y));
                continue;
            }
            if (!slots.TryGetValue(name, out var slot))
            {
                slot = NextSlot(slots);
                slots[name] = slot;
            }
            var (x, y) = IconLayoutMath.GridFor(slot);
            positions[name] = new IconPosition { X = x, Y = y };
            targets.Add((name, x, y));
        }

        foreach (var (vkey, pt) in _config.Current.VirtualItemPositions)
        {
            if (IconLayoutMath.IsVirtualKey(vkey) && IconLayoutMath.IsPositionValid(pt.X, pt.Y))
            {
                targets.Add((vkey, pt.X, pt.Y));
            }
        }
        return targets;
    }

    private async Task ApplyPositionsAsync(string key, CancellationToken ct = default)
    {
        List<(string Name, int X, int Y)> targets;
        lock (_sync)
        {
            targets = BuildTargets(key);
        }
        var calm = 0;
        var lastRemaining = targets.Count;
        for (var pass = 0; pass < 20 && calm < 2; pass++)
        {
            if (ct.IsCancellationRequested)
            {
                AppLogger.Info($"位置还原被新切换请求打断：{IconSyncMath.ShortKey(key)}");
                return;
            }
            lastRemaining = _layout.SetPositions(targets);
            calm = lastRemaining == 0 ? calm + 1 : 0;
            try
            {
                await Task.Delay(250, ct);
            }
            catch (OperationCanceledException)
            {
                AppLogger.Info($"位置还原延迟被新切换请求打断：{IconSyncMath.ShortKey(key)}");
                return;
            }
        }
        var tail = calm >= 2 ? string.Empty : $"，仍有 {lastRemaining}/{targets.Count} 项未到位";
        AppLogger.Info($"图标位置还原完成：{IconSyncMath.ShortKey(key)} 连续稳定轮数={calm}{tail}");
    }

    /// <summary>
    /// 保存 key 对应桌面当前图标坐标。
    /// 冷却期内（切换后 3 秒）Explorer 正在重排，_layout.GetAll() 读到的可能是过渡态坐标，
    /// 直接写入会用脏数据覆盖用户布局，故冷却期内不读取。
    /// 但"不读取"不等于"丢弃"：真正的丢数据场景是切换后 3 秒内又切走/退出——
    /// 那时图标已被移出桌面，此后再也抓不到。所以这里改为把"错过保存"标记出来，
    /// 由后续定时器在冷却结束后补抓一次（见 MarkPendingPositionSave / FlushPendingPositionSave）。
    /// </summary>
    private void SavePositions(string key)
    {
        // 无效 key 绝不落地：否则 PositionsFor/CurrentNames 会往配置里写入 "unknown" 等无效条目
        if (!IconSyncMath.IsValidDesktopKey(key))
        {
            return;
        }
        if (DateTime.UtcNow - _lastSwitchAt < TimeSpan.FromSeconds(3))
        {
            // 冷却期内无法安全读取，但必须记住"这个桌面欠一次保存"，否则快速连切时布局永久丢失。
            lock (_sync)
            {
                _pendingPositionSaveKeys.Add(key);
            }
            AppLogger.Info($"坐标保存处于冷却期，已登记待补抓：{IconSyncMath.ShortKey(key)}");
            return;
        }
        var current = _layout.GetAll();
        lock (_sync)
        {
            var saved = PositionsFor(key);
            foreach (var name in CurrentNames(key))
            {
                if (current.TryGetValue(name, out var pt) && IconLayoutMath.IsPositionValid(pt.X, pt.Y))
                {
                    saved[name] = new IconPosition { X = pt.X, Y = pt.Y };
                }
            }
            _pendingPositionSaveKeys.Remove(key);
        }
    }

    /// <summary>
    /// 补抓冷却期内错过的坐标保存。仅当对应桌面的图标此刻仍在真实桌面上（GetAll 读得到）时才写回；
    /// 若图标已随切换移出桌面则读不到，直接放弃该桌面的待补抓标记，避免用空数据覆盖已有布局。
    /// </summary>
    private void FlushPendingPositionSaves()
    {
        // 切换/搬移文件期间与冷却期内不读取坐标：Explorer 正在重排，读到的过渡态会覆盖原布局
        if (_disposed || _switchQueue.IsSwitching || _movingFiles ||
            DateTime.UtcNow - _lastSwitchAt < TimeSpan.FromSeconds(3))
        {
            return;
        }
        List<string> pending;
        lock (_sync)
        {
            if (_pendingPositionSaveKeys.Count == 0)
            {
                return;
            }
            pending = _pendingPositionSaveKeys.ToList();
        }

        var current = _layout.GetAll();
        lock (_sync)
        {
            foreach (var key in pending)
            {
                // 桌面已切走：图标不在真实桌面上，GetAll 读不到任何该桌面的名字，
                // 此时写回等价于不保存，保留已有布局并放弃标记。
                if (!string.Equals(key, _currentKey, StringComparison.OrdinalIgnoreCase))
                {
                    _pendingPositionSaveKeys.Remove(key);
                    continue;
                }
                var saved = PositionsFor(key);
                foreach (var name in CurrentNames(key))
                {
                    if (current.TryGetValue(name, out var pt) && IconLayoutMath.IsPositionValid(pt.X, pt.Y))
                    {
                        saved[name] = new IconPosition { X = pt.X, Y = pt.Y };
                    }
                }
                _pendingPositionSaveKeys.Remove(key);
                AppLogger.Info($"已补抓冷却期错过的坐标：{IconSyncMath.ShortKey(key)}");
            }
        }
    }

    private void OnDesktopChanged(object? sender, EventArgs e)
    {
        var target = _desktops.CurrentKey;
        if (IconSyncMath.IsValidDesktopKey(target) &&
            !string.Equals(target, _currentKey, StringComparison.OrdinalIgnoreCase))
        {
            EnqueueSwitch(target);
        }
    }

    private void EnqueueSwitch(string targetKey) => _ = EnqueueSwitchSafeAsync(targetKey);

    private async Task EnqueueSwitchSafeAsync(string targetKey)
    {
        try
        {
            await _switchQueue.EnqueueAsync(targetKey, ExecuteSwitchAsync);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"桌面切换队列异常：{ex}");
        }
    }

    public async Task<string> EnsureSyncedAsync()
    {
        if (_disposed)
        {
            return _currentKey;
        }
        var actual = _desktops.CurrentKey;
        if (IconSyncMath.IsValidDesktopKey(actual) &&
            !string.Equals(actual, _currentKey, StringComparison.OrdinalIgnoreCase))
        {
            AppLogger.Info($"打开设置时强制同步桌面：{IconSyncMath.ShortKey(_currentKey)} -> {IconSyncMath.ShortKey(actual)}");
            await _switchQueue.EnqueueAsync(actual, ExecuteSwitchAsync);
        }
        return _currentKey;
    }

    private async Task ExecuteSwitchAsync(string targetKey, CancellationToken ct)
    {
        if (_disposed ||
            !IconSyncMath.IsValidDesktopKey(targetKey) ||
            string.Equals(targetKey, _currentKey, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        var previousKey = _currentKey;
        RefreshChangeBackup(externalChange: true);
        ReleaseBlockedFiles(ignoreSwitching: true);
        AdoptNewDesktopFiles(ignoreSwitching: true);
        _journal.Write(_currentKey, targetKey, SessionJournal.Phase.SwitchingOut);
        try
        {
            SavePositions(_currentKey);
            MoveOutCurrent(_currentKey);
            _journal.Write(_currentKey, targetKey, SessionJournal.Phase.SwitchingIn);
            _mover.EnsureFolder(targetKey, DesktopSource.User);
            _mover.EnsureFolder(targetKey, DesktopSource.Public);
            lock (_sync)
            {
                SetFor(targetKey, DesktopSource.User);
                SetFor(targetKey, DesktopSource.Public);
            }
            if (IsVisible)
            {
                if (!MoveInTarget(targetKey))
                {
                    // MoveOutCurrent 已把旧桌面搬出、目标桌面的其余图标也已移入真实桌面；
                    // 若此处直接 return 不提交 _currentKey，下一次对账/切换会把真实桌面上已移入的目标桌面图标
                    // 误纳入旧桌面造成跨桌面吞并。未能移入的个别图标仍安全留在目标分组目录中，提交状态更安全。
                    AppLogger.Warn($"桌面 {IconSyncMath.ShortKey(targetKey)} 存在未能移入的图标（仍保留在其分组目录中），继续提交切换状态以防跨桌面串位。");
                }
            }
            lock (_sync)
            {
                _currentKey = targetKey;
                _lastSwitchAt = DateTime.UtcNow;
                // 补记基准桌面：启动时若虚拟桌面 COM 未就绪拿到 "unknown"，构造函数会（正确地）
                // 跳过写 BaselineDesktopKey，此后才由定时器探测到真实桌面并走到这里。
                // 若不在此补记，退出时 Dispose 无从得知该还原到哪个桌面，只能退而还原"当前桌面"，
                // 用户会看到退出后的桌面不是他进入程序时的那个。
                if (string.IsNullOrEmpty(_config.Current.BaselineDesktopKey))
                {
                    _config.Current.BaselineDesktopKey = targetKey;
                    AppLogger.Info($"首次取得有效桌面 key，已记为基准桌面：{IconSyncMath.ShortKey(targetKey)}");
                }
            }
            if (!IconSyncMath.IsValidDesktopKey(previousKey))
            {
                lock (_sync)
                {
                    EnsurePublicSets();
                }
                AdoptNewDesktopFiles(ignoreSwitching: true);
            }
            _journal.Write(_currentKey, string.Empty, SessionJournal.Phase.Running);
            _config.Save();
            RefreshChangeBackup();
            DesktopIconLayout.Refresh();

            // 只有在没有更新的切换目标打断时，才花时间做 Explorer 位置稳定重试和壁纸切换
            if (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(800, ct);
                    if (IsVisible && !_disposed && !ct.IsCancellationRequested)
                    {
                        await ApplyPositionsAsync(targetKey, ct);
                    }
                }
                catch (OperationCanceledException)
                {
                    // 用户又快速切向了下一个桌面：状态和文件已落位，直接让队列执行下一个目标
                }
            }

            if (!_disposed && !ct.IsCancellationRequested)
            {
                _wallpapers.ApplyForDesktop(targetKey);
                IconsChanged?.Invoke();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"同步桌面失败：{ex.Message}");
        }
    }

    // ---------------------------------------------------------------- 壁纸委托

    public bool SetWallpaper(string key, string? path) => _wallpapers.SetWallpaper(key, path, _currentKey);
    public string? GetWallpaper(string key) => _wallpapers.GetWallpaper(key);
    public bool SetWeWallpaper(string key, string? path) => _wallpapers.SetWeWallpaper(key, path, _currentKey);
    public string? GetWeWallpaper(string key) => _wallpapers.GetWeWallpaper(key);
    public bool SetLivelyWallpaper(string key, string? path) => _wallpapers.SetLivelyWallpaper(key, path, _currentKey);
    public string? GetLivelyWallpaper(string key) => _wallpapers.GetLivelyWallpaper(key);
    public bool SetFrameRustWallpaper(string key, string? path) => _wallpapers.SetFrameRustWallpaper(key, path, _currentKey);
    public string? GetFrameRustWallpaper(string key) => _wallpapers.GetFrameRustWallpaper(key);
    public void ApplyCurrentWallpaper(bool forceCloseDynamic = false, bool restoreOriginalWhenStaticDisabled = false) =>
        _wallpapers.ApplyForDesktop(_currentKey, forceCloseDynamic, restoreOriginalWhenStaticDisabled);
    public int CountDesktopsUsingWallpaper(string path) => _wallpapers.CountDesktopsUsingWallpaper(path);
    public (bool Deleted, int ClearedDesktops, bool CurrentDesktopAffected) RemoveCustomWallpaper(string path) =>
        _wallpapers.RemoveCustomWallpaper(path, _currentKey);

    // ---------------------------------------------------------------- 图标库与增删改移

    public IReadOnlyList<ManagedIconInfo> GetManagedIcons(IReadOnlyList<DesktopSummaryItem> desktops)
    {
        var idToLabel = desktops.ToDictionary(d => d.Key, d => d.Name, StringComparer.OrdinalIgnoreCase);
        string LabelFor(string key) =>
            idToLabel.TryGetValue(key, out var l) ? l : LocalizationService.T("Common.OtherDesktop");

        var candidates = new List<IconSyncMath.IconCandidate>();
        string currentKey;
        List<string> keysSnapshot;
        lock (_sync)
        {
            currentKey = _currentKey;
            keysSnapshot = AllKeys().Where(IconSyncMath.IsValidDesktopKey).ToList();
        }
        // 当前桌面 key 无效（开机早期 COM 未就绪）时不扫描真实桌面：否则这些文件会被挂到
        // "unknown" 名下，图标库显示与归属全部失真。
        if (IconSyncMath.IsValidDesktopKey(currentKey))
        {
            var currentLabel = LabelFor(currentKey);
            foreach (var name in IconFileMover.ScanDesktop(UserDesktop))
            {
                candidates.Add(new IconSyncMath.IconCandidate(name, false, currentLabel, Path.Combine(UserDesktop, name), currentKey));
            }
            foreach (var name in IconFileMover.ScanDesktop(PublicDesktop))
            {
                candidates.Add(new IconSyncMath.IconCandidate(name, true, currentLabel, Path.Combine(PublicDesktop, name), currentKey));
            }
        }

        // 存储根或其任意上级目录被替换为目录联接时，不跟随枚举目录外文件（否则图标库会把目录外文件当图标展示/取图）。
        var storeSafe = IconFileMover.IsPathChainFreeOfLinks(_mover.StoreRoot);
        if (!storeSafe)
        {
            AppLogger.Warn("图标存储根目录含目录链接，图标库已跳过分组目录扫描。");
        }
        foreach (var key in keysSnapshot)
        {
            if (!storeSafe) break;
            var label = LabelFor(key);
            foreach (var source in new[] { DesktopSource.User, DesktopSource.Public })
            {
                var isPublic = source == DesktopSource.Public;
                try
                {
                    var folder = _mover.FolderFor(key, source);
                    if (!Directory.Exists(folder))
                    {
                        continue;
                    }
                    if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }
                    foreach (var name in IconFileMover.ScanDesktop(folder))
                    {
                        candidates.Add(new IconSyncMath.IconCandidate(name, isPublic, label, Path.Combine(folder, name), key));
                    }
                }
                catch (Exception ex)
                {
                    // 单个分组目录瞬时不可读不应让整个图标库加载失败
                    AppLogger.Info($"扫描图标分组目录失败（{IconSyncMath.ShortKey(key)}）：{ex.Message}");
                }
            }
        }

        return IconSyncMath.MergePhysicalIcons(
                candidates,
                LocalizationService.T("Common.OtherDesktop"),
                LocalizationService.T("Library.OtherDesktopCount"),
                LocalizationService.IsEnglish ? ", " : "、")
            .Select(m => new ManagedIconInfo
            {
                Name = m.Name,
                FileName = m.Name,
                IsPublic = m.IsPublic,
                OriginLabel = LocalizationService.T(m.IsPublic ? "Common.PublicDesktop" : "Common.UserDesktop"),
                DesktopsLabel = m.DesktopLabel,
                DesktopKeys = m.DesktopKeys,
                UnknownDesktopDetails = m.UnknownDesktopDetails,
                IsOnCurrentDesktop = m.DesktopKeys.Contains(currentKey, StringComparer.OrdinalIgnoreCase),
                SourcePath = m.SourcePath,
            })
            .ToList();
    }

    public IReadOnlyList<string> GetCurrentFiles()
    {
        lock (_sync)
        {
            if (!IconSyncMath.IsValidDesktopKey(_currentKey))
            {
                return Array.Empty<string>();
            }
            var result = new List<string>();
            foreach (var (name, source) in AllIcons(_currentKey))
            {
                result.Add(source == DesktopSource.Public ? name + PublicSuffix : name);
            }
            return result.AsReadOnly();
        }
    }

    /// <summary>只读查询指定虚拟桌面（用户+公共）的已登记图标总数，供 UI 桌面卡片展示。</summary>
    public int GetIconCount(string desktopKey)
    {
        if (string.IsNullOrWhiteSpace(desktopKey))
        {
            return 0;
        }
        lock (_sync)
        {
            var userCount = _config.Current.DesktopIconSets.TryGetValue(desktopKey, out var userSet) ? userSet.Count : 0;
            var publicCount = _config.Current.PublicDesktopIconSets.TryGetValue(desktopKey, out var publicSet) ? publicSet.Count : 0;
            return userCount + publicCount;
        }
    }

    public IReadOnlyList<ManagedIconInfo> GetCurrentIconInfos()
    {
        lock (_sync)
        {
            // 启动早期/COM 异常时 key 为 "unknown"：此时不读清单，避免向配置写入无效条目
            // 或在解析分组路径时抛异常把设置窗口的刷新流程打断。
            if (!IconSyncMath.IsValidDesktopKey(_currentKey))
            {
                return Array.Empty<ManagedIconInfo>();
            }
            var allKeys = AllKeys().Where(IconSyncMath.IsValidDesktopKey).ToList();
            var result = new List<ManagedIconInfo>();
            foreach (var (name, source) in AllIcons(_currentKey))
            {
                var isPublic = source == DesktopSource.Public;
                result.Add(new ManagedIconInfo
                {
                    Name = name + (isPublic ? PublicSuffix : string.Empty),
                    FileName = name,
                    IsPublic = isPublic,
                    SourcePath = _mover.ResolveSourcePath(name, source, _currentKey, allKeys),
                    OriginLabel = LocalizationService.T(isPublic ? "Common.PublicDesktop" : "Common.UserDesktop"),
                    DesktopsLabel = LocalizationService.T("Desktop.CurrentDesktop"),
                });
            }
            return result.AsReadOnly();
        }
    }

    public async Task<bool> AddIconAsync(string sourcePath)
    {
        if (_disposed || !File.Exists(sourcePath) || !IconSyncMath.IsValidDesktopKey(_currentKey))
        {
            return false;
        }
        string desktopKey;
        string fileName;
        string stored;
        int x;
        int y;
        bool visibleNow;
        var ext = Path.GetExtension(sourcePath);

        lock (_sync)
        {
            desktopKey = _currentKey;
            // 与删除/整理一致：必须在点击当时仍是真实当前桌面且没有切换/退出在途时才允许写入，
            // 否则系统已切到别的桌面而 Add 仍把文件搬进旧桌面，会造成跨桌面串位。
            if (!CanEditDesktop(desktopKey))
            {
                return false;
            }
            visibleNow = IsVisible;
            if (!_mover.IsStoreFolderSafe(desktopKey, DesktopSource.User))
            {
                return false;
            }
            var names = SetFor(desktopKey, DesktopSource.User);
            var publicNames = SetFor(desktopKey, DesktopSource.Public);
            var userFolder = _mover.FolderFor(desktopKey, DesktopSource.User);
            var publicFolder = _mover.FolderFor(desktopKey, DesktopSource.Public);
            fileName = IconSyncMath.ResolveAddedIconFileName(
                sourcePath,
                candidate => names.Contains(candidate, StringComparer.OrdinalIgnoreCase) ||
                             publicNames.Contains(candidate, StringComparer.OrdinalIgnoreCase) ||
                             File.Exists(Path.Combine(UserDesktop, candidate)) ||
                             File.Exists(Path.Combine(PublicDesktop, candidate)) ||
                             File.Exists(Path.Combine(userFolder, candidate)) ||
                             File.Exists(Path.Combine(publicFolder, candidate)));

            var folder = _mover.FolderFor(desktopKey, DesktopSource.User);
            Directory.CreateDirectory(folder);
            stored = Path.Combine(folder, fileName);
            try
            {
                if (!BackupBeforeChange("AddIcon")) return false;
                _movingFiles = true;
                try
                {
                    if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        IconFileMover.CreateShortcut(stored, sourcePath);
                    }
                    else
                    {
                        File.Copy(sourcePath, stored);
                    }
                    if (visibleNow)
                    {
                        // 当前桌面可见时图标只应存在于真实桌面，不留分组目录双份副本，
                        // 否则用户在桌面按 Delete 删除后 inStore 仍为 true 会导致删不掉并在下次切换时“诈尸”。
                        File.Move(stored, Path.Combine(UserDesktop, fileName));
                    }
                }
                finally
                {
                    _movingFiles = false;
                }

                names.Add(fileName);
                var slot = NextSlot(SlotsFor(desktopKey));
                SlotsFor(desktopKey)[fileName] = slot;
                (x, y) = IconLayoutMath.GridFor(slot);
                PositionsFor(desktopKey)[fileName] = new IconPosition { X = x, Y = y };
                _config.Save();
                RefreshChangeBackup();
            }
            catch (Exception ex)
            {
                // 复制/改名失败时清理尚未登记的分组残留文件，避免下次扫描把它当成已存在的图标
                try
                {
                    if (!names.Contains(fileName, StringComparer.OrdinalIgnoreCase) && File.Exists(stored))
                    {
                        IconFileMover.DeleteFileForce(stored);
                    }
                }
                catch (Exception cleanupEx)
                {
                    AppLogger.Info($"添加图标失败后清理残留文件异常：{cleanupEx.Message}");
                }
                AppLogger.Error($"添加图标失败：{ex.Message}");
                return false;
            }
        }

        if (visibleNow)
        {
            DesktopIconLayout.Refresh();
            await Task.Delay(500);
            if (!_disposed && IsVisible && !_switchQueue.IsSwitching &&
                string.Equals(_currentKey, desktopKey, StringComparison.OrdinalIgnoreCase))
            {
                _layout.SetPosition(fileName, x, y);
            }
        }
        return true;
    }

    /// <summary>
    /// 删除当前桌面的指定图标。调用方直接传入原始文件名与来源，
    /// 不再依赖“文件名 + （公共）后缀”反串解析，避免名为 "xxx（公共）" 的用户文件被误判成公共图标而无法删除。
    /// </summary>
    public int RemoveIcons(IEnumerable<(string FileName, bool IsPublic)> icons, string expectedKey)
    {
        var batchId = Guid.NewGuid().ToString("N");
        var removed = 0;
        lock (_sync)
        {
            if (!CanEditDesktop(expectedKey) || !BackupBeforeChange("RemoveIcon")) return 0;
            foreach (var (fileName, isPublic) in icons)
            {
                if (!CanEditDesktop(expectedKey)) break;
                if (RemoveOne(fileName, isPublic, batchId)) removed++;
            }
            if (removed > 0)
            {
                // 批量删除只在全部处理完后统一保存配置并通知 Explorer 刷新一次，避免 N 个图标触发 N 次全量写盘
                _config.Save();
                DesktopIconLayout.Refresh();
                RefreshChangeBackup();
            }
        }
        return removed;
    }

    private bool RemoveOne(string name, bool isPublic, string batchId)
    {
        if (!IconSyncMath.IsSafeIconFileName(name))
        {
            return false;
        }
        var source = isPublic ? DesktopSource.Public : DesktopSource.User;
        if (!_mover.IsStoreFolderSafe(_currentKey, source))
        {
            return false;
        }
        var names = SetFor(_currentKey, source);
        var matchIndex = names.FindIndex(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        if (matchIndex < 0 || _blockedByLock.ContainsKey(name))
        {
            return false;
        }
        var actualName = names[matchIndex];
        names.RemoveAt(matchIndex);

        var entry = new UndoEntry
        {
            BatchId = batchId,
            DesktopKey = _currentKey,
            Source = source,
            Name = actualName,
            Slot = SlotsFor(_currentKey).TryGetValue(actualName, out var slot) ? slot : -1,
            Position = PositionsFor(_currentKey).TryGetValue(actualName, out var pos)
                ? new IconPosition { X = pos.X, Y = pos.Y }
                : null,
        };

        var onDesktop = Path.Combine(_mover.RealDesktopFor(source), actualName);
        var inStore = Path.Combine(_mover.FolderFor(_currentKey, source), actualName);
        var hadOnDesktop = File.Exists(onDesktop);
        var hadInStore = File.Exists(inStore);
        try
        {
            var existing = hadOnDesktop ? onDesktop : (hadInStore ? inStore : null);
            if (existing is not null)
            {
                entry.BackupPath = _undo.BackupFile(existing, batchId, actualName);
            }

            _movingFiles = true;
            try
            {
                if (hadOnDesktop) IconFileMover.DeleteFileForce(onDesktop);
                if (hadInStore) IconFileMover.DeleteFileForce(inStore);
            }
            finally
            {
                _movingFiles = false;
            }
            SlotsFor(_currentKey).Remove(actualName);
            PositionsFor(_currentKey).Remove(actualName);

            // 文件在删除前就已经不存在（例如刚被资源管理器删掉）时没有可恢复的备份，
            // 不推入撤销栈，避免栈顶永远无法满足“备份存在”条件而卡住后续撤销。
            if (!string.IsNullOrEmpty(entry.BackupPath))
            {
                _undo.Push(entry);
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"删除图标失败：{ex.Message}");
            // 删除可能只完成了一半（例如桌面副本已删、分组副本删除失败）：先用备份把缺失的副本放回原位，
            // 避免配置清单仍登记该图标但实际文件已丢失。
            if (!string.IsNullOrEmpty(entry.BackupPath) && File.Exists(entry.BackupPath))
            {
                try
                {
                    if (hadOnDesktop && !File.Exists(onDesktop))
                    {
                        IconCopyGuard.RestoreFileWithoutOverwrite(entry.BackupPath, onDesktop);
                    }
                    if (hadInStore && !File.Exists(inStore))
                    {
                        IconCopyGuard.RestoreFileWithoutOverwrite(entry.BackupPath, inStore);
                    }
                }
                catch (Exception restoreEx)
                {
                    AppLogger.Warn($"删除失败后恢复 {actualName} 备份异常：{restoreEx.Message}");
                }
            }
            // 插回原索引而非追加到末尾：删除失败时图标顺序必须与用户看到的保持一致，
            // 否则一次失败就会把该图标挪到清单末尾，表现为图标库/桌面顺序莫名变化。
            var restoreIndex = Math.Min(matchIndex, names.Count);
            names.Insert(restoreIndex, actualName);
            return false;
        }
    }

    public async Task<bool> UndoLastRemoveAsync()
    {
        if (!CanUndo)
        {
            return false;
        }
        var restored = 0;
        var shouldApplyPositions = false;
        string applyKey = string.Empty;
        try
        {
            lock (_sync)
            {
                if (_disposed || _switchQueue.IsSwitching)
                {
                    AppLogger.Info("撤销删除：程序正在退出或切换桌面，已取消本次撤销");
                    return false;
                }
                var batch = _undo.PeekTopBatch();
                if (batch.Count == 0)
                {
                    return false;
                }

                // 先检查整个批次，避免部分恢复后遇到冲突，并保留无法恢复的撤销记录。
                foreach (var entry in batch)
                {
                    if (!_mover.IsStoreFolderSafe(entry.DesktopKey, entry.Source))
                    {
                        AppLogger.Warn($"撤销删除：分组目录是目录链接，拒绝写入并保留撤销记录：{entry.Name}");
                        return false;
                    }
                    var destination = string.Equals(entry.DesktopKey, _currentKey, StringComparison.OrdinalIgnoreCase) && IsVisible
                        ? Path.Combine(_mover.RealDesktopFor(entry.Source), entry.Name)
                        : Path.Combine(_mover.FolderFor(entry.DesktopKey, entry.Source), entry.Name);
                    var storedPath = Path.Combine(_mover.FolderFor(entry.DesktopKey, entry.Source), entry.Name);
                    var visibleOnCurrentDesktop = string.Equals(entry.DesktopKey, _currentKey, StringComparison.OrdinalIgnoreCase) && IsVisible;
                    var storedCopyConflicts = visibleOnCurrentDesktop &&
                        (Directory.Exists(storedPath) ||
                         (File.Exists(storedPath) && !IconCopyGuard.HaveSameContent(new[] { entry.BackupPath, storedPath })));
                    if (!IconCopyGuard.CanRestoreWithoutOverwrite(entry.BackupPath, destination) || storedCopyConflicts)
                    {
                        AppLogger.Warn($"撤销删除遇到同名文件或备份缺失，已保留撤销记录：{entry.Name}");
                        return false;
                    }
                }

                if (!BackupBeforeChange("UndoRemove")) return false;
                _movingFiles = true;
                try
                {
                    foreach (var entry in batch)
                    {
                        if (!string.IsNullOrEmpty(entry.BackupPath) && File.Exists(entry.BackupPath))
                        {
                            var folder = _mover.FolderFor(entry.DesktopKey, entry.Source);
                            var storedPath = Path.Combine(folder, entry.Name);
                            if (string.Equals(entry.DesktopKey, _currentKey, StringComparison.OrdinalIgnoreCase) && IsVisible)
                            {
                                var target = Path.Combine(_mover.RealDesktopFor(entry.Source), entry.Name);
                                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                                if (!IconCopyGuard.RestoreFileWithoutOverwrite(entry.BackupPath, target))
                                    throw new IOException($"无法安全恢复文件：{entry.Name}");
                                if (File.Exists(storedPath))
                                {
                                    if (!IconCopyGuard.HaveSameContent(new[] { entry.BackupPath, storedPath }))
                                        throw new IOException($"存储目录出现同名冲突，已保留撤销记录：{entry.Name}");
                                    IconFileMover.DeleteFileForce(storedPath);
                                }
                            }
                            else
                            {
                                Directory.CreateDirectory(folder);
                                if (!IconCopyGuard.RestoreFileWithoutOverwrite(entry.BackupPath, storedPath))
                                    throw new IOException($"无法安全恢复文件：{entry.Name}");
                            }
                        }

                        var names = SetFor(entry.DesktopKey, entry.Source);
                        if (!names.Contains(entry.Name, StringComparer.OrdinalIgnoreCase))
                        {
                            names.Add(entry.Name);
                        }
                        if (entry.Slot >= 0)
                        {
                            SlotsFor(entry.DesktopKey)[entry.Name] = entry.Slot;
                        }
                        if (entry.Position is not null)
                        {
                            PositionsFor(entry.DesktopKey)[entry.Name] =
                                new IconPosition { X = entry.Position.X, Y = entry.Position.Y };
                        }
                        restored++;
                    }
                }
                finally
                {
                    _movingFiles = false;
                }

                _undo.RemoveBatch(batch);
                _config.Save();
                RefreshChangeBackup();
                shouldApplyPositions = batch.Any(e => string.Equals(e.DesktopKey, _currentKey, StringComparison.OrdinalIgnoreCase)) && IsVisible;
                applyKey = _currentKey;
            }

            DesktopIconLayout.Refresh();
            if (shouldApplyPositions && !_disposed && !_switchQueue.IsSwitching &&
                string.Equals(_currentKey, applyKey, StringComparison.OrdinalIgnoreCase))
            {
                await ApplyPositionsAsync(applyKey);
            }
            AppLogger.Info($"撤销删除：恢复 {restored} 个图标");
            return restored > 0;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"撤销删除失败：{ex.Message}");
            return false;
        }
    }

    // 两个页面共用同一个入口，捕获点击当时的桌面，逐项核对系统状态。
    private bool BackupBeforeChange(string reason)
    {
        try
        {
            _changeBackup.BeforeChange(GetBackupFiles(), SerializeConfig(), reason, () =>
                !_disposed && !_switchQueue.IsSwitching &&
                IconSyncMath.IsValidDesktopKey(_currentKey) &&
                string.Equals(_desktops.CurrentKey, _currentKey, StringComparison.OrdinalIgnoreCase));
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"变更前自动备份失败，已取消操作：{ex.Message}");
            return false;
        }
    }

    private void RefreshChangeBackup(bool externalChange = false)
    {
        if (_disposed || !IconSyncMath.IsValidDesktopKey(_currentKey) || _movingFiles) return;
        try
        {
            if (externalChange)
                _changeBackup.ObserveChanges(GetBackupFiles(), SerializeConfig(), () => !_disposed);
            else
                _changeBackup.AfterChange(GetBackupFiles(), SerializeConfig(), () => !_disposed);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"刷新自动备份基线失败：{ex.Message}");
        }
    }

    private string SerializeConfig() => _config.SerializeCurrent();

    private IReadOnlyList<IconBackupFile> GetBackupFiles()
    {
        var result = new Dictionary<string, IconBackupFile>(StringComparer.OrdinalIgnoreCase);
        void AddFolder(string key, DesktopSource source, string folder)
        {
            try
            {
                if (!Directory.Exists(folder)) return;
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return;
                foreach (var path in Directory.GetFiles(folder))
                {
                    var name = Path.GetFileName(path);
                    if (!string.IsNullOrEmpty(name) && !IconSyncMath.IsIgnoredDesktopFile(name) && IconSyncMath.IsSafeIconFileName(name))
                    {
                        // 符号链接文件不跟随备份（OneDrive 占位符 LinkTarget 为空，不受影响），
                        // 也避免桌面上出现一个符号链接就让所有图标变更因备份失败被取消。
                        if (IconFileMover.IsLinkFile(path))
                        {
                            AppLogger.Info($"自动备份跳过符号链接文件：{name}");
                            continue;
                        }
                        var item = new IconBackupFile(key, source == DesktopSource.Public, name, path);
                        result[item.RelativePath] = item;
                    }
                }
            }
            catch (Exception ex)
            {
                // 单个分组目录被占用/瞬时删除时跳过，不能让一个目录的 IO 异常导致整份恢复快照无法生成。
                AppLogger.Info($"扫描备份目录失败 {folder}：{ex.Message}");
            }
        }

        try
        {
            if (IconFileMover.IsPathChainFreeOfLinks(_mover.StoreRoot) && Directory.Exists(_mover.StoreRoot))
            {
                foreach (var keyFolder in Directory.GetDirectories(_mover.StoreRoot))
                {
                    try
                    {
                        var key = Path.GetFileName(keyFolder);
                        if (!IconSyncMath.IsValidDesktopKey(key) || (File.GetAttributes(keyFolder) & FileAttributes.ReparsePoint) != 0) continue;
                        AddFolder(key, DesktopSource.User, Path.Combine(keyFolder, "User"));
                        AddFolder(key, DesktopSource.Public, Path.Combine(keyFolder, "Public"));
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Info($"扫描备份目录 {Path.GetFileName(keyFolder)} 失败：{ex.Message}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"枚举图标存储根目录失败：{ex.Message}");
        }
        AddFolder(_currentKey, DesktopSource.User, UserDesktop);
        AddFolder(_currentKey, DesktopSource.Public, PublicDesktop);
        return result.Values.ToArray();
    }

    public string? LatestChangeBackupDirectory
    {
        get
        {
            try { return _changeBackup.LatestSnapshotDirectory; }
            catch (Exception ex)
            {
                AppLogger.Warn($"读取自动备份状态失败：{ex.Message}");
                return null;
            }
        }
    }

    public IconChangeBackupManifest? GetLatestChangeBackupManifest()
    {
        try { return _changeBackup.GetLatestManifest(); }
        catch (Exception ex)
        {
            AppLogger.Warn($"读取自动备份摘要失败：{ex.Message}");
            return null;
        }
    }

    public IReadOnlyList<string> GetDesktopFolderPaths(string key)
    {
        if (!IconSyncMath.IsValidDesktopKey(key) || !_desktops.GetDesktopIds().Any(id =>
                string.Equals(id.ToString("N"), key, StringComparison.OrdinalIgnoreCase)))
            return Array.Empty<string>();
        var paths = new List<string>();
        if (string.Equals(key, _currentKey, StringComparison.OrdinalIgnoreCase) && IsVisible)
        {
            if (Directory.Exists(UserDesktop)) paths.Add(UserDesktop);
            if (Directory.Exists(PublicDesktop)) paths.Add(PublicDesktop);
        }
        // 存储目录或其上级目录是目录联接时不要返回/创建目录外路径
        if (IconFileMover.IsPathChainFreeOfLinks(_mover.StoreRoot) &&
            _mover.IsStoreFolderSafe(key, DesktopSource.User))
        {
            var store = Path.Combine(_mover.StoreRoot, key);
            if (Directory.Exists(store)) paths.Add(store);
            else paths.Add(_mover.FolderFor(key, DesktopSource.User));
        }
        return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    // 两个页面共用同一个入口，捕获点击当时的桌面，逐项核对系统状态。
    private bool CanEditDesktop(string expectedKey) =>
        !_disposed && !_switchQueue.IsSwitching && !_movingFiles &&
        IconSyncMath.IsValidDesktopKey(expectedKey) &&
        string.Equals(_currentKey, expectedKey, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(_desktops.CurrentKey, expectedKey, StringComparison.OrdinalIgnoreCase);

    internal IconDesktopResult ApplyIconToDesktop(string fileName, bool isPublic, string expectedKey,
        DesktopSummaryItem target, bool keepOnly)
    {
        var targetKey = target.Key;
        if (!IconSyncMath.IsSafeIconFileName(fileName) || !IconSyncMath.IsValidDesktopKey(targetKey))
        {
            return IconDesktopResult.Failed;
        }

        lock (_sync)
        {
            bool TargetStillValid() => !_disposed && !_switchQueue.IsSwitching &&
                string.Equals(_desktops.CurrentKey, expectedKey, StringComparison.OrdinalIgnoreCase) &&
                target.MatchesDesktopList(_desktops.GetDesktopIds());

            if (!CanEditDesktop(expectedKey) || !target.MatchesDesktopList(_desktops.GetDesktopIds()))
            {
                return IconDesktopResult.DesktopChanged;
            }
            if (_blockedByLock.ContainsKey(fileName)) return IconDesktopResult.Conflict;

            var current = string.Equals(targetKey, _currentKey, StringComparison.OrdinalIgnoreCase);
            var source = isPublic ? DesktopSource.Public : DesktopSource.User;
            var other = isPublic ? DesktopSource.User : DesktopSource.Public;
            if (!_mover.IsStoreFolderSafe(targetKey, source))
            {
                return IconDesktopResult.Conflict;
            }
            var sets = isPublic ? _config.Current.PublicDesktopIconSets : _config.Current.DesktopIconSets;
            var otherSets = isPublic ? _config.Current.DesktopIconSets : _config.Current.PublicDesktopIconSets;
            bool OtherSourceHasName(string key) =>
                (otherSets.TryGetValue(key, out var names) && names.Contains(fileName, StringComparer.OrdinalIgnoreCase)) ||
                File.Exists(Path.Combine(_mover.FolderFor(key, other), fileName)) ||
                (string.Equals(key, _currentKey, StringComparison.OrdinalIgnoreCase) &&
                 File.Exists(Path.Combine(_mover.RealDesktopFor(other), fileName)));

            try
            {
                var onDesktop = Path.Combine(_mover.RealDesktopFor(source), fileName);
                var stored = Path.Combine(_mover.FolderFor(targetKey, source), fileName);
                var destination = current && IsVisible ? onDesktop : stored;
                if (!keepOnly && (File.Exists(stored) || (current && File.Exists(onDesktop))))
                {
                    return IconDesktopResult.AlreadyPresent;
                }
                // 两种来源共用文件名定位坐标，禁止在目标桌面制造冲突。
                if (OtherSourceHasName(targetKey)) return IconDesktopResult.Conflict;

                // 与图标库使用同一范围，包括配置中没有登记文件名的实际副本。
                var keys = AllKeys()
                    .Where(key => IconSyncMath.IsValidDesktopKey(key) && _mover.IsStoreFolderSafe(key, source))
                    .ToList();
                var candidates = new[] { onDesktop, stored }.Concat(keys.Select(key =>
                    Path.Combine(_mover.FolderFor(key, source), fileName)));
                var copies = IconCopyGuard.ExistingCopies(candidates);
                if (copies.Length == 0) return IconDesktopResult.Failed;

                if (!BackupBeforeChange(keepOnly ? "OrganizeIconKeepOnly" : "OrganizeIcon"))
                    return IconDesktopResult.Failed;

                _movingFiles = true;
                try
                {
                    var result = keepOnly
                        ? IconCopyGuard.KeepOnly(copies, destination, TargetStillValid)
                        : IconCopyGuard.AddCopy(copies, destination, TargetStillValid);
                    if (result != IconDesktopResult.Completed) return result;
                }
                finally
                {
                    _movingFiles = false;
                }

                if (keepOnly)
                {
                    foreach (var key in keys)
                    {
                        if (string.Equals(key, targetKey, StringComparison.OrdinalIgnoreCase) ||
                            !sets.TryGetValue(key, out var holders)) continue;
                        var removed = holders.RemoveAll(n => n.Equals(fileName, StringComparison.OrdinalIgnoreCase));
                        if (removed > 0 && !OtherSourceHasName(key))
                        {
                            SlotsFor(key).Remove(fileName);
                            PositionsFor(key).Remove(fileName);
                        }
                    }
                }

                var targetNames = SetFor(targetKey, source);
                if (!targetNames.Contains(fileName, StringComparer.OrdinalIgnoreCase)) targetNames.Add(fileName);
                var slots = SlotsFor(targetKey);
                if (!slots.TryGetValue(fileName, out var slot))
                {
                    slot = NextSlot(slots);
                    slots[fileName] = slot;
                }
                var positions = PositionsFor(targetKey);
                if (!positions.ContainsKey(fileName))
                {
                    var (x, y) = IconLayoutMath.GridFor(slot);
                    positions[fileName] = new IconPosition { X = x, Y = y };
                }

                _config.Save();
                RefreshChangeBackup();
                if (IsVisible && (current || keepOnly)) DesktopIconLayout.Refresh();
                return IconDesktopResult.Completed;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"整理图标 {fileName} 到 {target.Name} 失败：{ex.Message}");
                return IconDesktopResult.Failed;
            }
        }
    }

    public void MoveIcon(int oldIndex, int newIndex, string expectedKey)
    {
        string desktopKey;
        CancellationToken ct;
        lock (_sync)
        {
            if (!CanEditDesktop(expectedKey))
            {
                return;
            }
            desktopKey = _currentKey;
            var all = AllIcons(desktopKey);
            if (oldIndex < 0 || newIndex < 0 || oldIndex >= all.Count || newIndex >= all.Count || oldIndex == newIndex)
            {
                return;
            }
            var item = all[oldIndex];
            all.RemoveAt(oldIndex);
            all.Insert(newIndex, item);

            var user = SetFor(desktopKey, DesktopSource.User);
            var pub = SetFor(desktopKey, DesktopSource.Public);
            user.Clear();
            pub.Clear();
            foreach (var (name, source) in all)
            {
                if (source == DesktopSource.User) user.Add(name); else pub.Add(name);
            }

            var slots = SlotsFor(desktopKey);
            var positions = PositionsFor(desktopKey);
            for (var i = 0; i < all.Count; i++)
            {
                slots[all[i].Name] = i;
                var (x, y) = IconLayoutMath.GridFor(i);
                positions[all[i].Name] = new IconPosition { X = x, Y = y };
            }
            // 重排后清除待补抓标记并刷新冷却期，防止定时器在 300ms 延迟期间用旧坐标覆盖新顺序
            _pendingPositionSaveKeys.Remove(desktopKey);
            _lastSwitchAt = DateTime.UtcNow;
            _config.Save();

            // 只取消、不释放旧 CTS：上一轮排版任务可能仍停在 Task.Delay(300, ct) 上，
            // 若此处 Dispose，它后续在已释放的 CTS 上注册回调会抛 ObjectDisposedException，
            // 被通用 catch 吞成一条错误日志。旧 CTS 未使用 WaitHandle，不占非托管资源，
            // 交由 GC 回收即可；真正的释放统一放在 Dispose()。
            _moveApplyCts?.Cancel();
            _moveApplyCts = new CancellationTokenSource();
            ct = _moveApplyCts.Token;
        }

        if (!IsVisible)
        {
            return;
        }

        DesktopIconLayout.Refresh();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, ct);
                if (!ct.IsCancellationRequested && !_disposed && IsVisible &&
                    string.Equals(_currentKey, desktopKey, StringComparison.OrdinalIgnoreCase))
                {
                    await ApplyPositionsAsync(desktopKey, ct);
                }
            }
            catch (OperationCanceledException)
            {
                // 连续上移/下移或退出时正常取消旧排版任务
            }
            catch (Exception ex)
            {
                AppLogger.Error($"重排后还原坐标异常：{ex.Message}");
            }
        });
    }

    public void SetVisible(bool visible) => _ = Task.Run(async () =>
    {
        try
        {
            await SetVisibleAsync(visible).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"切换桌面图标显示状态异常：{ex.Message}");
        }
    });

    public async Task SetVisibleAsync(bool visible)
    {
        if (_disposed)
        {
            return;
        }
        if (_switchQueue.IsSwitching)
        {
            IconsChanged?.Invoke();
            return;
        }
        string desktopKey;
        lock (_sync)
        {
            if (visible == IsVisible || !IconSyncMath.IsValidDesktopKey(_currentKey))
            {
                return;
            }
            desktopKey = _currentKey;
            if (!CanEditDesktop(desktopKey))
            {
                return;
            }
            try
            {
                if (visible)
                {
                    MoveInTarget(desktopKey);
                }
                else
                {
                    SavePositions(desktopKey);
                    MoveOutCurrent(desktopKey);
                }
                IsVisible = visible;
                _config.Save();
            }
            catch (Exception ex)
            {
                AppLogger.Error($"切换桌面图标显示状态失败：{ex.Message}");
                return;
            }
        }

        DesktopIconLayout.Refresh();
        IconsChanged?.Invoke();
        if (visible)
        {
            try
            {
                await Task.Delay(600);
                if (!_disposed && IsVisible && !_switchQueue.IsSwitching &&
                    string.Equals(_currentKey, desktopKey, StringComparison.OrdinalIgnoreCase))
                {
                    await ApplyPositionsAsync(desktopKey);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"恢复显示后还原坐标失败：{ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _moveApplyCts?.Cancel();
        _moveApplyCts?.Dispose();
        _moveApplyCts = null;
        _switchQueue.Dispose();
        // 等待正在执行的文件搬移阶段收尾（最多 2 秒），避免与下方恢复基准桌面的文件操作并发冲突
        var switchIdle = _switchQueue.WaitForIdle(TimeSpan.FromSeconds(2));
        _scanTimer?.Dispose();
        _fsDebounce?.Dispose();
        if (_userWatcher is not null)
        {
            _userWatcher.EnableRaisingEvents = false;
            _userWatcher.Dispose();
        }
        if (_publicWatcher is not null)
        {
            _publicWatcher.EnableRaisingEvents = false;
            _publicWatcher.Dispose();
        }
        _desktops.CurrentChanged -= OnDesktopChanged;

        // Timer.Dispose() 不会等待已在执行的回调：此刻可能仍有 5 秒扫描或 900ms 防抖回调
        // 正越过 _disposed 检查、持 _sync 锁在搬文件。下方恢复基准桌面会与它并发争抢同一批文件，
        // 故先等在途回调排空（最多 2 秒）再动文件。
        var callbacksIdle = _callbacksIdle.Wait(TimeSpan.FromSeconds(2));
        if (!switchIdle || !callbacksIdle)
        {
            // 在途切换或定时器回调未收尾时绝不能再动桌面文件：两组搬移并发会把图标搬错桌面/覆盖配置。
            // 保留 session.json 与当前配置，交由下次启动的崩溃恢复统一处理。
            AppLogger.Warn($"退出时仍有在途操作未收尾（切换空闲={switchIdle}，回调空闲={callbacksIdle}），跳过文件恢复并保留会话日志供下次启动恢复。");
            _wallpapers.RestoreOriginal();
            _config.Save();
            _callbacksIdle.Dispose();
            return;
        }

        // 退出前最后对账一次，避免用户刚在资源管理器删除图标、变更防抖尚未触发时关闭应用而漏掉恢复快照。
        try
        {
            if (IconSyncMath.IsValidDesktopKey(_currentKey) && !_movingFiles)
                _changeBackup.ObserveChanges(GetBackupFiles(), SerializeConfig(), () => true);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"退出前刷新自动备份失败：{ex.Message}");
        }

        var lastActiveKey = _currentKey;
        var liveDesktopKeys = _desktops.GetDesktopIds().Select(id => id.ToString("N")).ToList();
        var configuredBaseline = _config.Current.BaselineDesktopKey;
        var baseline = IconSyncMath.ResolveExitBaselineKey(configuredBaseline, _currentKey, liveDesktopKeys);
        // 与后台添加/删除/撤销/整理/显隐等编辑操作共用 _sync 锁：这些路径的文件搬移都在 _sync 内完成，
        // 拿到锁后再做退出恢复，避免退出瞬间仍在执行的后台编辑与退出搬移并发争抢同一批图标文件。
        lock (_sync)
        {
            if (IconSyncMath.IsValidDesktopKey(baseline) &&
                !string.Equals(baseline, configuredBaseline, StringComparison.OrdinalIgnoreCase))
            {
                _config.Current.BaselineDesktopKey = baseline;
                AppLogger.Info($"原基准桌面（{IconSyncMath.ShortKey(configuredBaseline)}）已不存在，退出时将基准桌面更新为：{IconSyncMath.ShortKey(baseline)}");
            }
            if (IconSyncMath.IsValidDesktopKey(baseline))
            {
                // 仅当当前 key 有效时才需要"先搬出再还原"：当前 key 无效说明本次运行从未纳管过桌面，
                // 桌面文件仍在原位，此时 SavePositions 只会往配置里写 unknown 空条目，故整段跳过。
                if (!string.Equals(baseline, _currentKey, StringComparison.OrdinalIgnoreCase) &&
                    IconSyncMath.IsValidDesktopKey(_currentKey))
                {
                    // 退出时切回基准桌面同样写入会话日志阶段：若搬移/退出同步途中崩溃、关机被强杀，
                    // 下次启动按阶段恢复，避免把基准桌面图标误纳入退出前所在的桌面。
                    _journal.Write(_currentKey, baseline, SessionJournal.Phase.SwitchingOut);
                    SavePositions(_currentKey);
                    MoveOutCurrent(_currentKey);
                    _journal.Write(_currentKey, baseline, SessionJournal.Phase.SwitchingIn);
                    _currentKey = baseline;
                }
                _mover.EnsureFolder(baseline, DesktopSource.User);
                _mover.EnsureFolder(baseline, DesktopSource.Public);
                SetFor(baseline, DesktopSource.User);
                SetFor(baseline, DesktopSource.Public);
                MoveInTarget(baseline);
                // 基准桌面图标已落入真实桌面：先记为稳定运行态，再执行退出同步复制；
                // 这样即使同步途中崩溃，下次启动也能以基准桌面为当前桌面正确回收临时副本。
                _journal.Write(baseline, string.Empty, SessionJournal.Phase.Running);
                _exitIconSync.SyncOnExit(baseline, lastActiveKey);
                DesktopIconLayout.Refresh();
            }
            else if (IconSyncMath.IsValidDesktopKey(_currentKey))
            {
                // 兜底：本次运行从未写入 BaselineDesktopKey（典型场景：启动时虚拟桌面 COM 未就绪拿到
                // "unknown"，之后才由定时器探测到真实桌面并接管）。原来这里会整段跳过恢复，
                // 导致图标滞留在分组目录、用户退出后看到空桌面。此时把当前桌面的图标还原回真实桌面。
                _mover.EnsureFolder(_currentKey, DesktopSource.User);
                _mover.EnsureFolder(_currentKey, DesktopSource.Public);
                MoveInTarget(_currentKey);
                _journal.Write(_currentKey, string.Empty, SessionJournal.Phase.Running);
                _exitIconSync.SyncOnExit(_currentKey, lastActiveKey);
                DesktopIconLayout.Refresh();
                AppLogger.Warn($"退出时未记录基准桌面 key，已把当前桌面（{IconSyncMath.ShortKey(_currentKey)}）的图标还原到真实桌面。");
            }
            else
            {
                AppLogger.Warn($"退出时基准与当前桌面 key 均无效（当前={IconSyncMath.ShortKey(_currentKey)}），跳过恢复；本次运行未搬动任何图标，桌面保持原样。");
            }
        }
        _callbacksIdle.Dispose();
        var wallpaperRestored = _wallpapers.RestoreOriginal();
        _config.Save();
        if (wallpaperRestored)
        {
            _journal.Clear();
        }
        else
        {
            // 壁纸还在调度中未能恢复：保留会话日志，下次启动按异常退出流程恢复并保留原壁纸记录。
            AppLogger.Warn("退出：壁纸调度未在超时内收尾，保留会话日志供下次启动恢复。");
        }
    }
}
