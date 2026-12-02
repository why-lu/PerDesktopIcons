using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// A2 模式：把用户桌面和公共桌面的图标按虚拟桌面分组存放，切换桌面时在真实桌面
/// 与分组文件夹之间移动，并用 IFolderView 批量保存/还原每个图标的位置。
/// 虚拟项（此电脑/回收站）不是文件，天然不参与；公共桌面图标也纳入切换管理。
/// </summary>
public sealed class DesktopIconSyncService : IDisposable
{
    // 数据目录跟随 exe 所在盘，不再写死 D 盘（没有 D 盘的电脑也能运行）。
    // 本机 exe 在 D 盘时仍是 D:\PerDesktopIcons\DesktopIcons，现有图标数据位置不变。
    private static readonly string StoreRoot = AppPaths.DesktopIcons;
    private const string PublicSuffix = "（公共）";

    private readonly ConfigService _config;
    private readonly DesktopService _desktops;
    private readonly DesktopIconLayout _layout = new();
    private readonly object _sync = new();
    private string _currentKey = string.Empty;
    private bool _disposed;
    private bool _switching;
    private bool _movingFiles;
    private DateTime _lastSwitchAt = DateTime.MinValue;

    /// <summary>删除撤销栈：记录被删图标的备份和原始槽位/位置/来源。</summary>
    private sealed class UndoEntry
    {
        /// <summary>同一次批量删除共享一个批次号，Ctrl+Z 一次恢复整批。</summary>
        public string BatchId { get; set; } = string.Empty;
        public string DesktopKey { get; set; } = string.Empty;
        [System.Text.Json.Serialization.JsonIgnore]
        public DesktopSource Source { get; set; }
        public string Name { get; set; } = string.Empty;
        public int Slot { get; set; }
        public IconPosition? Position { get; set; }
        public string BackupPath { get; set; } = string.Empty;

        // 序列化用：枚举转字符串，避免 JSON 枚举值漂移
        public string SourceName
        {
            get => Source == DesktopSource.User ? "User" : "Public";
            set => Source = value == "Public" ? DesktopSource.Public : DesktopSource.User;
        }
    }
    private static readonly string UndoRoot = AppPaths.Undo;
    private readonly List<UndoEntry> _undoStack = new();
    private readonly SessionJournal _journal;
    private readonly string _undoFilePath;
    private string _originalWallpaper = string.Empty;
    private Timer? _scanTimer;
    private Timer? _fsDebounce;
    private FileSystemWatcher? _userWatcher;
    private FileSystemWatcher? _publicWatcher;

    /// <summary>
    /// 切换桌面时因文件被其它程序占用（如 WPS 打开的 docx）而未能移出桌面的图标。
    /// 这些文件实体仍留在桌面，但不是新桌面的图标，对账时必须跳过，否则会被误判为
    /// "新出现的图标"登记到新桌面，表现为同一文件被复制到每个桌面。
    /// key 为文件名，value 为它本应归属的桌面 key，便于占用解除后归位。
    /// </summary>
    private readonly Dictionary<string, string> _blockedByLock = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>图标清单发生变化（纳入新图标或清理已删除图标）时通知设置窗口刷新。</summary>
    public event Action? IconsChanged;

    /// <summary>虚拟桌面切换完成后触发（热键/列表点击/轮询所有路径都会走到这里）。</summary>
    public event Action<string>? DesktopSwitched;

    public string UserDesktop { get; }
    public string PublicDesktop { get; }

    private enum DesktopSource { User, Public }

    public DesktopIconSyncService(ConfigService config, DesktopService desktops)
    {
        _config = config;
        _desktops = desktops;
        UserDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        PublicDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        Directory.CreateDirectory(StoreRoot);
        _journal = new SessionJournal(config.ConfigDirectory);
        _undoFilePath = Path.Combine(config.ConfigDirectory, "undo.json");
        LoadUndoStack();

        // 壁纸：记录当前壁纸作为恢复点（只在下次启动的原壁纸为空时记录，避免被中途换过的壁纸覆盖）
        if (string.IsNullOrEmpty(_config.Current.OriginalWallpaper))
        {
            _config.Current.OriginalWallpaper = WallpaperService.GetCurrent();
            _config.Save();
        }
        _originalWallpaper = _config.Current.OriginalWallpaper;

        // 崩溃恢复：上次进程被强制结束时 Dispose 不执行，图标可能滞留在分组文件夹。
        // 必须在启动 watcher 之前恢复，避免恢复过程触发文件监听误判归属。
        RecoverFromCrashIfNeeded();

        _currentKey = _desktops.CurrentKey;
        if (!_config.Current.DesktopIconSets.ContainsKey(_currentKey))
        {
            _config.Current.DesktopIconSets[_currentKey] = ScanDesktop(UserDesktop);
            if (string.IsNullOrEmpty(_config.Current.BaselineDesktopKey))
            {
                _config.Current.BaselineDesktopKey = _currentKey;
            }
            _config.Save();
        }

        MigrateLegacyFolders();
        EnsurePublicSets();
        EnsureFolder(_currentKey, DesktopSource.User);
        EnsureFolder(_currentKey, DesktopSource.Public);

        // 注意：关闭“自动排列图标”的 IFolderView2 COM 调用会导致本机 WinUI XAML 崩溃，
        // 已移除。图标坐标仍按保存值还原；若系统自动排列开启，需用户手动关闭以获得稳定位置。

        // 定时兜底：即使文件系统事件漏掉（Explorer 重启、批量粘贴等），5 秒内也会补登记。
        _scanTimer = new Timer(_ => TimerTick(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        // 文件系统事件到来后延迟合并处理，等文件写入完成、Explorer 稳定。
        _fsDebounce = new Timer(_ => ReconcileDesktopFiles(), null, Timeout.Infinite, Timeout.Infinite);
        SetupWatchers();

        _desktops.CurrentChanged += OnDesktopChanged;

        // 本次启动进入稳定运行状态
        _journal.Write(_currentKey, string.Empty, SessionJournal.Phase.Running);

        // 启动时补登记此前直接加入桌面、尚未归属的文件。
        AdoptNewDesktopFiles();

        // 启动时立即记录虚拟项（回收站/此电脑）基线位置，避免首次切换前还没捕获到。
        CaptureVirtualItemPositions();
    }

    // ---------------------------------------------------------------- 撤销持久化

    private void LoadUndoStack()
    {
        try
        {
            if (!File.Exists(_undoFilePath))
            {
                return;
            }
            var json = File.ReadAllText(_undoFilePath);
            var items = System.Text.Json.JsonSerializer.Deserialize<List<UndoEntry>>(json);
            if (items is not null)
            {
                // 只保留备份文件仍存在的项（清理过的备份无法恢复）
                _undoStack.AddRange(items.Where(i => !string.IsNullOrEmpty(i.BackupPath) &&
                    File.Exists(i.BackupPath)));
            }
            CleanupOldBackups();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"加载撤销栈失败：{ex.Message}");
        }
    }

    /// <summary>清理超过 7 天的撤销备份，避免目录无限增长。</summary>
    private void CleanupOldBackups()
    {
        try
        {
            if (!Directory.Exists(UndoRoot))
            {
                return;
            }
            var cutoff = DateTime.UtcNow.AddDays(-7);
            var removed = 0;
            foreach (var dir in Directory.GetDirectories(UndoRoot))
            {
                try
                {
                    var info = new DirectoryInfo(dir);
                    if (info.CreationTimeUtc < cutoff)
                    {
                        Directory.Delete(dir, true);
                        removed++;
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"清理备份 {dir} 失败：{ex.Message}");
                }
            }
            // 同步移除备份已被清理的撤销项
            var before = _undoStack.Count;
            _undoStack.RemoveAll(i => !string.IsNullOrEmpty(i.BackupPath) &&
                !File.Exists(i.BackupPath));
            if (removed > 0 || _undoStack.Count != before)
            {
                AppLogger.Info($"清理旧备份 {removed} 个目录，撤销项 {before}->{_undoStack.Count}");
                SaveUndoStack();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"清理备份失败：{ex.Message}");
        }
    }

    private void SaveUndoStack()
    {
        try
        {
            var dir = Path.GetDirectoryName(_undoFilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = System.Text.Json.JsonSerializer.Serialize(_undoStack);
            File.WriteAllText(_undoFilePath, json);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"保存撤销栈失败：{ex.Message}");
        }
    }

    // ---------------------------------------------------------------- 崩溃恢复

    /// <summary>
    /// 启动时检测上次是否异常退出（journal 文件还在 = 上次没走正常 Dispose），
    /// 并把当时涉及的桌面图标从分组文件夹移回真实桌面，避免图标"消失"。
    /// </summary>
    private void RecoverFromCrashIfNeeded()
    {
        var last = _journal.Read();
        if (last is null)
        {
            // 首次运行或上次正常退出，无需恢复
            return;
        }

        var (currentKey, targetKey, phase, _) = last.Value;
        AppLogger.Info(
            $"检测到上次异常退出：phase={phase} current={currentKey[..Math.Min(8, currentKey.Length)]}");

        // 把切换涉及的桌面图标都移回真实桌面（幂等：目标已存在则跳过）
        var keys = new[] { currentKey, targetKey }
            .Where(k => !string.IsNullOrEmpty(k))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var key in keys)
        {
            RestoreIconsToDesktop(key);
        }
        // 恢复后清掉旧日志，下面会写本次的 Running 状态
        _journal.Clear();
    }

    /// <summary>把某个桌面的图标从分组文件夹复制回真实桌面（不覆盖已有文件）。</summary>
    private void RestoreIconsToDesktop(string key)
    {
        foreach (var source in new[] { DesktopSource.User, DesktopSource.Public })
        {
            var names = source == DesktopSource.User
                ? _config.Current.DesktopIconSets.GetValueOrDefault(key, new List<string>())
                : _config.Current.PublicDesktopIconSets.GetValueOrDefault(key, new List<string>());
            var folder = FolderFor(key, source);
            var realDesktop = source == DesktopSource.User ? UserDesktop : PublicDesktop;
            if (!Directory.Exists(folder))
            {
                continue;
            }
            foreach (var name in names)
            {
                try
                {
                    var stored = Path.Combine(folder, name);
                    var target = Path.Combine(realDesktop, name);
                    if (File.Exists(stored) && !File.Exists(target))
                    {
                        File.Move(stored, target);
                        AppLogger.Info($"崩溃恢复：{name} 已移回桌面");
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"崩溃恢复 {name} 失败：{ex.Message}");
                }
            }
        }
    }

    // ---------------------------------------------------------------- 实时同步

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
        // 自己搬移文件、切换桌面、退出过程中产生的事件一律忽略，避免自我干扰。
        if (_disposed || _switching || _movingFiles)
        {
            return;
        }
        lock (_sync)
        {
            _fsDebounce?.Change(TimeSpan.FromMilliseconds(900), Timeout.InfiniteTimeSpan);
        }
    }

    private void TimerTick()
    {
        // 定时轮询兜底：管理员进程可能收不到虚拟桌面切换的 COM 通知（CurrentChanged），
        // 这里直接比对当前桌面 key，发现变化就同步，确保切换桌面一定能触发图标换套。
        if (!_disposed && !_switching)
        {
            var actual = _desktops.CurrentKey;
            if (!string.IsNullOrEmpty(actual) && actual != _currentKey)
            {
                AppLogger.Info($"轮询检测到桌面变化：{_currentKey[..8]} -> {actual[..8]}");
                SwitchTo(actual);
                return;
            }
        }
        ReleaseBlockedFiles();
        ReconcileDesktopFiles();
        CapturePositionsIfChanged();
        CaptureVirtualItemPositions();
    }

    /// <summary>
    /// 处理切换时被占用而没能搬走的文件。占用解除后（例如用户关掉 WPS），
    /// 把它搬回真正归属桌面的分组文件夹，让它从当前桌面消失；若当前桌面就是
    /// 它的归属桌面，则它本就该显示，只清除标记。仍被占用则保留标记下次再试。
    /// </summary>
    private void ReleaseBlockedFiles()
    {
        if (_disposed || _switching || _movingFiles || _blockedByLock.Count == 0)
        {
            return;
        }
        lock (_sync)
        {
            var released = new List<string>();
            foreach (var (name, ownerKey) in _blockedByLock)
            {
                // 归属桌面就是当前桌面：文件本应显示在桌面，无需搬移。
                if (string.Equals(ownerKey, _currentKey, StringComparison.OrdinalIgnoreCase))
                {
                    released.Add(name);
                    continue;
                }
                // 找一个来源（用户桌面或公共桌面）里实际存在的文件。
                var source = File.Exists(Path.Combine(UserDesktop, name)) ? DesktopSource.User
                           : File.Exists(Path.Combine(PublicDesktop, name)) ? DesktopSource.Public
                           : (DesktopSource?)null;
                if (source is null)
                {
                    // 文件已被用户删除，标记失效。
                    released.Add(name);
                    continue;
                }
                var realDesktop = source == DesktopSource.User ? UserDesktop : PublicDesktop;
                var src = Path.Combine(realDesktop, name);
                var dst = Path.Combine(FolderFor(ownerKey, source.Value), name);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    if (File.Exists(dst)) File.Delete(dst);
                    File.Move(src, dst); // 仍被占用会抛异常，保留标记下次再试
                    released.Add(name);
                    AppLogger.Info($"占用解除，文件已归位：{name} -> {ownerKey[..8]}");
                }
                catch
                {
                    // 还在使用中，下次定时再试。
                }
            }
            foreach (var name in released)
            {
                _blockedByLock.Remove(name);
            }
        }
    }

    /// <summary>
    /// 一次完整的文件对账：先清理已被用户删除的图标，再纳入新出现的文件。
    /// 两者共用 _sync 锁与切换/搬移守卫，避免误判。
    /// </summary>
    private void ReconcileDesktopFiles()
    {
        var changed = PruneDeletedIcons();
        changed |= AdoptNewDesktopFiles();
        if (changed)
        {
            // 纯清理（无新增）时 AdoptNewDesktopFiles 不会保存配置，这里统一落盘。
            _config.Save();
            IconsChanged?.Invoke();
        }
    }

    /// <summary>
    /// 清理当前桌面清单里"已从磁盘消失"的图标（例如用户把桌面图标拖进回收站）。
    /// 判定基于 IconSyncMath：真实桌面与分组存储两处都不存在才算删除——只清当前
    /// 桌面而不动其他桌面的清单，因为其他桌面的图标此刻本就存放在分组文件夹里。
    /// 返回是否确实移除了图标。
    /// </summary>
    private bool PruneDeletedIcons()
    {
        if (_disposed || _switching || _movingFiles)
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
                    var realDesktop = source == DesktopSource.User ? UserDesktop : PublicDesktop;
                    var store = FolderFor(_currentKey, source);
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

    /// <summary>
    /// 把两个桌面上新出现、尚未归属任何桌面的文件登记到当前桌面。
    /// 新图标分配末尾槽位，避免插入已有图标中间造成乱序。
    /// </summary>
    private bool AdoptNewDesktopFiles()
    {
        if (_disposed || _switching || _movingFiles)
        {
            return false;
        }
        try
        {
            lock (_sync)
            {
                // 只把"当前桌面清单"里的文件视为已归属。
                // 桌面上出现、且不在当前清单里的文件（例如从图标库拖出来的）一律纳入当前桌面；
                // 即使它原本属于其他桌面（在分组文件夹里），拖到桌面也意味着用户想让它出现在当前桌面。
                var userNames = SetFor(_currentKey, DesktopSource.User);
                var publicNames = SetFor(_currentKey, DesktopSource.Public);
                var knownUser = new HashSet<string>(userNames, StringComparer.OrdinalIgnoreCase);
                var knownPublic = new HashSet<string>(publicNames, StringComparer.OrdinalIgnoreCase);
                var slots = SlotsFor(_currentKey);
                var positions = PositionsFor(_currentKey);
                var added = false;

                added |= AdoptFrom(UserDesktop, knownUser, knownPublic, userNames, slots, positions);
                added |= AdoptFrom(PublicDesktop, knownPublic, knownUser, publicNames, slots, positions);

                if (added)
                {
                    if (!IsVisible)
                    {
                        MoveOut(_currentKey);
                    }
                    _config.Save();
                }
                return added;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"纳入新桌面图标失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>扫描某个桌面目录，把未归属的文件加入对应清单并分配末尾槽位。</summary>
    private bool AdoptFrom(string directory, HashSet<string> ownKnown, HashSet<string> otherKnown,
        List<string> names, Dictionary<string, int> slots, Dictionary<string, IconPosition> positions)
    {
        var added = false;
        foreach (var name in ScanDesktop(directory))
        {
            string? blockedOwner = null;
            lock (_sync)
            {
                if (_blockedByLock.TryGetValue(name, out var owner))
                {
                    blockedOwner = owner;
                }
            }
            if (!IconSyncMath.ShouldAdoptAsNewIcon(
                    name,
                    ownKnown.Contains(name) || otherKnown.Contains(name),
                    blockedOwner is not null))
            {
                if (blockedOwner is not null)
                {
                    AppLogger.Info($"跳过被占用暂留文件：{name}（归属 {blockedOwner[..8]}）");
                }
                continue; // 已登记 / 被占用暂留，都不纳入
            }
            ownKnown.Add(name);
            otherKnown.Add(name);
            names.Add(name);
            var slot = NextSlot(slots);
            slots[name] = slot;
            var (x, y) = GridFor(slot);
            positions[name] = new IconPosition { X = x, Y = y };
            added = true;
            AppLogger.Info($"纳入新桌面图标：{name} -> {_currentKey} ({Path.GetFileName(directory)})");
        }
        return added;
    }

    /// <summary>定时捕获用户手工拖动后的位置，避免崩溃或异常退出时丢失顺序。</summary>
    /// <summary>
    /// 记录虚拟项（回收站/此电脑等）的固定坐标。这些项不属于任何虚拟桌面、全部共用一份，
    /// 且 Explorer 会在图标批量移出/移入时重排它们，必须在稳定期记下并在切换后还原，
    /// 否则它们会占住图标的目标格位，把图标整体顶得顺延。
    /// 只在稳定期调用（非切换期、过了切换冷却），避免记录到重排中的临时坐标。
    /// </summary>
    private void CaptureVirtualItemPositions()
    {
        if (_disposed || _switching || _movingFiles ||
            DateTime.UtcNow - _lastSwitchAt < TimeSpan.FromSeconds(3))
        {
            return;
        }
        try
        {
            var all = _layout.GetAllIncludingVirtual();
            var saved = _config.Current.VirtualItemPositions;
            var changed = false;
            foreach (var (key, pt) in all)
            {
                if (!IconLayoutMath.IsVirtualKey(key))
                {
                    continue;
                }
                if (!saved.TryGetValue(key, out var old) || old.X != pt.X || old.Y != pt.Y)
                {
                    saved[key] = new IconPosition { X = pt.X, Y = pt.Y };
                    changed = true;
                }
            }
            if (changed)
            {
                _config.Save();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"记录虚拟项位置失败：{ex.Message}");
        }
    }

    private void CapturePositionsIfChanged()
    {
        if (_disposed || _switching || _movingFiles ||
            DateTime.UtcNow - _lastSwitchAt < TimeSpan.FromSeconds(3))
        {
            return;
        }
        try
        {
            lock (_sync)
            {
                var key = _currentKey;
                var saved = PositionsFor(key);
                var current = _layout.GetAll();
                var changed = false;
                foreach (var name in CurrentNames(key))
                {
                    if (current.TryGetValue(name, out var pt) &&
                        (!saved.TryGetValue(name, out var old) || old.X != pt.X || old.Y != pt.Y))
                    {
                        saved[name] = new IconPosition { X = pt.X, Y = pt.Y };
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
            AppLogger.Info($"自动保存图标位置失败：{ex.Message}");
        }
    }

    // ---------------------------------------------------------------- 迁移与扫描

    /// <summary>旧版本把用户桌面图标直接放在分组文件夹根目录，迁移到 User 子目录。</summary>
    private void MigrateLegacyFolders()
    {
        foreach (var key in _config.Current.DesktopIconSets.Keys.ToList())
        {
            try
            {
                var legacy = Path.Combine(StoreRoot, Sanitize(key));
                var userFolder = FolderFor(key, DesktopSource.User);
                if (!Directory.Exists(legacy))
                {
                    continue;
                }
                Directory.CreateDirectory(userFolder);
                foreach (var file in Directory.GetFiles(legacy))
                {
                    var dst = Path.Combine(userFolder, Path.GetFileName(file));
                    if (!File.Exists(dst))
                    {
                        File.Move(file, dst);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Info($"迁移旧图标目录失败：{ex.Message}");
            }
        }
    }

    /// <summary>首次运行时把公共桌面现有图标纳入基线桌面；已有配置则不重复扫描。</summary>
    private void EnsurePublicSets()
    {
        var sets = _config.Current.PublicDesktopIconSets;
        if (sets.Count > 0)
        {
            return;
        }
        var baseline = string.IsNullOrEmpty(_config.Current.BaselineDesktopKey)
            ? _currentKey : _config.Current.BaselineDesktopKey;
        if (!sets.ContainsKey(baseline))
        {
            sets[baseline] = ScanDesktop(PublicDesktop);
            var slots = SlotsFor(baseline);
            var positions = PositionsFor(baseline);
            var next = slots.Values.DefaultIfEmpty(-1).Max() + 1;
            foreach (var name in sets[baseline])
            {
                if (!slots.ContainsKey(name)) slots[name] = next++;
                if (!positions.ContainsKey(name))
                {
                    var (x, y) = GridFor(slots[name]);
                    positions[name] = new IconPosition { X = x, Y = y };
                }
            }
            _config.Save();
        }
    }

    private static List<string> ScanDesktop(string directory)
    {
        try
        {
            return Directory.GetFiles(directory)
                .Select(path => Path.GetFileName(path) ?? string.Empty)
                .Where(name => !string.IsNullOrEmpty(name))
                .Where(name => !name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                .Where(name => !name.StartsWith("~$", StringComparison.Ordinal))
                .Where(name => !VirtualNames.Contains(name))
                .ToList();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"扫描桌面失败 {directory}：{ex.Message}");
            return new List<string>();
        }
    }

    private static readonly HashSet<string> VirtualNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "此电脑", "This PC", "我的电脑", "My Computer", "回收站", "Recycle Bin", "网络", "Network",
    };

    // ---------------------------------------------------------------- 配置辅助

    private IEnumerable<string> AllKeys() => _config.Current.DesktopIconSets.Keys
        .Concat(_config.Current.PublicDesktopIconSets.Keys)
        .Distinct();

    private static string Sanitize(string key)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(key.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private static string FolderFor(string key, DesktopSource source) =>
        Path.Combine(StoreRoot, Sanitize(key), source == DesktopSource.User ? "User" : "Public");

    private void EnsureFolder(string key, DesktopSource source) =>
        Directory.CreateDirectory(FolderFor(key, source));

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

    private Dictionary<string, IconPosition> PositionsFor(string key)
    {
        if (!_config.Current.IconPositions.TryGetValue(key, out var positions))
        {
            positions = new Dictionary<string, IconPosition>(StringComparer.OrdinalIgnoreCase);
            _config.Current.IconPositions[key] = positions;
        }
        return positions;
    }

    private static int NextSlot(Dictionary<string, int> slots) =>
        slots.Values.DefaultIfEmpty(-1).Max() + 1;

    private static (int X, int Y) GridFor(int slot) => IconLayoutMath.GridFor(slot);

    private List<(string Name, DesktopSource Source)> AllIcons(string key)
    {
        var list = new List<(string, DesktopSource)>();
        foreach (var name in SetFor(key, DesktopSource.User)) list.Add((name, DesktopSource.User));
        foreach (var name in SetFor(key, DesktopSource.Public)) list.Add((name, DesktopSource.Public));
        return list;
    }

    private IEnumerable<string> CurrentNames(string key) => AllIcons(key).Select(i => i.Name);

    // ---------------------------------------------------------------- 文件搬移

    private void MoveOut(string key)
    {
        _movingFiles = true;
        try
        {
            foreach (var (name, source) in AllIcons(key))
            {
                var realDesktop = source == DesktopSource.User ? UserDesktop : PublicDesktop;
                var src = Path.Combine(realDesktop, name);
                var dst = Path.Combine(FolderFor(key, source), name);
                try
                {
                    if (File.Exists(src))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                        if (File.Exists(dst)) File.Delete(dst);
                        File.Move(src, dst);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"移出桌面图标 {name} 失败：{ex.Message}");
                    // 文件被占用，实体仍留在桌面。记下它本应归属的桌面，
                    // 让对账逻辑跳过它，避免被重复登记到其它桌面。
                    lock (_sync)
                    {
                        _blockedByLock[name] = key;
                    }
                }
            }
        }
        finally
        {
            _movingFiles = false;
        }
    }

    private void MoveIn(string key)
    {
        _movingFiles = true;
        try
        {
            foreach (var (name, source) in AllIcons(key))
            {
                var realDesktop = source == DesktopSource.User ? UserDesktop : PublicDesktop;
                var src = Path.Combine(FolderFor(key, source), name);
                var dst = Path.Combine(realDesktop, name);
                try
                {
                    if (File.Exists(src) && !File.Exists(dst))
                    {
                        Directory.CreateDirectory(realDesktop);
                        File.Move(src, dst);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"移入桌面图标 {name} 失败：{ex.Message}");
                }
            }
        }
        finally
        {
            _movingFiles = false;
        }
    }

    // ---------------------------------------------------------------- 位置还原

    private List<(string Name, int X, int Y)> BuildTargets(string key)
    {
        var slots = SlotsFor(key);
        var positions = PositionsFor(key);
        var targets = new List<(string, int, int)>();
        foreach (var (name, _) in AllIcons(key))
        {
            if (positions.TryGetValue(name, out var p))
            {
                // 只接受合理坐标，异常值（例如 (-32000,-32000) 最小化的窗口坐标）退化为网格。
                if (IconLayoutMath.IsPositionValid(p.X, p.Y))
                {
                    targets.Add((name, p.X, p.Y));
                    continue;
                }
            }
            if (!slots.TryGetValue(name, out var slot))
            {
                slot = NextSlot(slots);
                slots[name] = slot;
            }
            var (x, y) = GridFor(slot);
            positions[name] = new IconPosition { X = x, Y = y };
            targets.Add((name, x, y));
        }

        // 虚拟项（回收站/此电脑等）全局共用一份坐标，切换后原样还原到记录位置，
        // 防止 Explorer 重排后占住图标格位导致图标整体顺延。只还原确实记录过的项。
        foreach (var (vkey, pt) in _config.Current.VirtualItemPositions)
        {
            if (IconLayoutMath.IsVirtualKey(vkey) && IconLayoutMath.IsPositionValid(pt.X, pt.Y))
            {
                targets.Add((vkey, pt.X, pt.Y));
            }
        }
        return targets;
    }

    /// <summary>
    /// 还原图标位置：逐项定位 + 回读校验，重复到连续两轮无差异（参考 Maroom 同场景实现）。
    /// Explorer 在 MoveIn 后仍会异步把加载慢的图标放到默认槽位，单次设置会被覆盖。
    /// </summary>
    private async Task ApplyPositions(string key)
    {
        var targets = BuildTargets(key);
        var calm = 0;
        var lastRemaining = targets.Count;
        for (var pass = 0; pass < 20 && calm < 2; pass++)
        {
            lastRemaining = _layout.SetPositions(targets);
            calm = lastRemaining == 0 ? calm + 1 : 0;
            await Task.Delay(250);
        }
        // calm=2 表示连续两轮全部到位；否则把剩余未到位数量写进日志便于定位迟到图标。
        var tail = calm >= 2 ? string.Empty : $"，仍有 {lastRemaining}/{targets.Count} 项未到位";
        AppLogger.Info($"图标位置还原完成：{key[..8]} 连续稳定轮数={calm}{tail}");
    }

    private void SavePositions(string key)
    {
        // 切换后 3 秒冷却：Explorer 异步重排期间的位置不是用户真实布局，不能保存。
        if (DateTime.UtcNow - _lastSwitchAt < TimeSpan.FromSeconds(3))
        {
            return;
        }
        var current = _layout.GetAll();
        var saved = PositionsFor(key);
        foreach (var name in CurrentNames(key))
        {
            if (current.TryGetValue(name, out var pt))
            {
                saved[name] = new IconPosition { X = pt.X, Y = pt.Y };
            }
        }
    }

    private void OnDesktopChanged(object? sender, EventArgs e)
    {
        var target = _desktops.CurrentKey;
        if (target == _currentKey)
        {
            return;
        }
        SwitchTo(target);
    }

    private async void SwitchTo(string targetKey)
    {
        await SwitchToAsync(targetKey);
    }

    // ---------------------------------------------------------------- 对外接口

    /// <summary>
    /// 图标库：以"物理上还存在的文件"为准，汇总所有虚拟桌面、两个来源下的图标，
    /// 按"来源+文件名"去重并合并桌面标签。扫描真实桌面（当前桌面）+ 每个桌面的分组
    /// 文件夹，因此即便某图标还没被清单登记、或清单残留但文件已删，结果都与磁盘一致。
    /// SourcePath 指向找到的真实文件（真实桌面优先），可直接拖放。
    /// </summary>
    public IReadOnlyList<ManagedIconInfo> GetManagedIcons()
    {
        // 桌面序号映射：<桌面GUID> -> "桌面 N"
        var idToLabel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ids = _desktops.GetDesktopIds();
        for (var i = 0; i < ids.Count; i++)
        {
            idToLabel[ids[i].ToString("N")] = $"桌面 {i + 1}";
        }
        string LabelFor(string key) =>
            idToLabel.TryGetValue(key, out var l) ? l : key[..Math.Min(8, key.Length)];

        var candidates = new List<IconSyncMath.IconCandidate>();

        // 1) 真实桌面上的文件属于当前桌面（用户桌面 / 公共桌面分别扫描）。
        //    放在最前，合并时 SourcePath 会优先指向这里，拖放体验最好。
        var currentLabel = LabelFor(_currentKey);
        foreach (var name in ScanDesktop(UserDesktop))
        {
            candidates.Add(new IconSyncMath.IconCandidate(
                name, false, currentLabel, Path.Combine(UserDesktop, name)));
        }
        foreach (var name in ScanDesktop(PublicDesktop))
        {
            candidates.Add(new IconSyncMath.IconCandidate(
                name, true, currentLabel, Path.Combine(PublicDesktop, name)));
        }

        // 2) 每个桌面分组文件夹里的文件属于该桌面。
        foreach (var key in AllKeys())
        {
            var label = LabelFor(key);
            foreach (var source in new[] { DesktopSource.User, DesktopSource.Public })
            {
                var isPublic = source == DesktopSource.Public;
                var folder = FolderFor(key, source);
                if (!Directory.Exists(folder))
                {
                    continue;
                }
                foreach (var name in ScanDesktop(folder))
                {
                    candidates.Add(new IconSyncMath.IconCandidate(
                        name, isPublic, label, Path.Combine(folder, name)));
                }
            }
        }

        return IconSyncMath.MergePhysicalIcons(candidates)
            .Select(m => new ManagedIconInfo
            {
                Name = m.Name,
                FileName = m.Name,
                IsPublic = m.IsPublic,
                OriginLabel = m.IsPublic ? "公共桌面" : "用户桌面",
                DesktopsLabel = m.DesktopLabel,
                SourcePath = m.SourcePath,
            })
            .ToList();
    }

    /// <summary>找出某个图标当前真实存在的文件路径，供拖放使用。</summary>
    private string ResolveSourcePath(string name, DesktopSource source, string preferredKey)
    {
        var realDesktop = source == DesktopSource.User ? UserDesktop : PublicDesktop;
        var onDesktop = Path.Combine(realDesktop, name);
        if (File.Exists(onDesktop))
        {
            return onDesktop;
        }
        // 优先用该桌面的分组文件夹，再遍历其他桌面。
        var keys = new[] { preferredKey }.Concat(AllKeys()).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var key in keys)
        {
            var stored = Path.Combine(FolderFor(key, source), name);
            if (File.Exists(stored))
            {
                return stored;
            }
        }
        return string.Empty;
    }

    /// <summary>
    /// 强制把内部状态同步到系统当前虚拟桌面（供设置窗口打开时调用）。
    /// 管理员进程常收不到 COM 切换通知，轮询又有延迟，导致设置窗口可能显示上一个桌面的图标。
    /// 返回同步后稳定的桌面 key。
    /// </summary>
    public async Task<string> EnsureSyncedAsync()
    {
        if (_disposed)
        {
            return _currentKey;
        }
        var actual = _desktops.CurrentKey;
        if (!string.IsNullOrEmpty(actual) && actual != _currentKey && !_switching)
        {
            AppLogger.Info($"打开设置时强制同步桌面：{_currentKey[..8]} -> {actual[..8]}");
            await SwitchToAsync(actual);
        }
        return _currentKey;
    }

    /// <summary>切换桌面的可等待版本（SwitchTo 的 async void 包装改为返回 Task）。</summary>
    private async Task SwitchToAsync(string targetKey)
    {
        if (_disposed || targetKey == _currentKey || _switching)
        {
            return;
        }
        AdoptNewDesktopFiles();
        _switching = true;
        _journal.Write(_currentKey, targetKey, SessionJournal.Phase.SwitchingOut);
        try
        {
            SavePositions(_currentKey);
            MoveOut(_currentKey);
            _journal.Write(_currentKey, targetKey, SessionJournal.Phase.SwitchingIn);
            EnsureFolder(targetKey, DesktopSource.User);
            EnsureFolder(targetKey, DesktopSource.Public);
            SetFor(targetKey, DesktopSource.User);
            SetFor(targetKey, DesktopSource.Public);
            if (IsVisible)
            {
                MoveIn(targetKey);
            }
            DesktopIconLayout.Refresh();
            await Task.Delay(800);
            if (IsVisible)
            {
                await ApplyPositions(targetKey);
            }
            _currentKey = targetKey;
            _lastSwitchAt = DateTime.UtcNow;
            ApplyWallpaperFor(targetKey);
            _journal.Write(_currentKey, string.Empty, SessionJournal.Phase.Running);
            _config.Save();
            IconsChanged?.Invoke();
            DesktopSwitched?.Invoke(targetKey);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"同步桌面失败：{ex.Message}");
        }
        finally
        {
            _switching = false;
        }
    }

    // ---------------------------------------------------------------- 每桌面壁纸

    /// <summary>应用指定桌面的壁纸（若为该桌面配置过且功能启用）。</summary>
    private void ApplyWallpaperFor(string key)
    {
        // Wallpaper Engine 同步：若启用且该桌面配了 WE 壁纸，切换 WE
        if (_config.Current.EnableWallpaperEngineSync &&
            _config.Current.DesktopWeWallpapers.TryGetValue(key, out var wePath) &&
            !string.IsNullOrEmpty(wePath))
        {
            _ = WallpaperEngineService.ApplyWallpaperAsync(wePath);
        }

        // Lively 同步：若启用且该桌面配了 Lively 壁纸，切换 Lively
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
        else
        {
            // 该桌面没配壁纸：恢复原壁纸，避免沿用上一个桌面的
            if (!string.IsNullOrEmpty(_originalWallpaper))
            {
                WallpaperService.Set(_originalWallpaper);
            }
        }
    }

    /// <summary>给指定桌面设置壁纸（传 null 清除该桌面的壁纸）。</summary>
    public bool SetWallpaper(string key, string? path)
    {
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }
        if (path is null)
        {
            _config.Current.DesktopWallpapers.Remove(key);
        }
        else
        {
            if (!WallpaperService.IsValidImage(path))
            {
                return false;
            }
            _config.Current.DesktopWallpapers[key] = path;
            // 若设置的就是当前桌面，立即生效
            if (key == _currentKey && _config.Current.EnableDesktopWallpaper)
            {
                WallpaperService.Set(path);
            }
        }
        _config.Save();
        return true;
    }

    /// <summary>读取指定桌面的壁纸路径。</summary>
    public string? GetWallpaper(string key) =>
        _config.Current.DesktopWallpapers.TryGetValue(key, out var p) ? p : null;

    /// <summary>给指定桌面设置 Wallpaper Engine 壁纸（null 清除）。</summary>
    public bool SetWeWallpaper(string key, string? path)
    {
        if (string.IsNullOrEmpty(key)) return false;
        if (path is null)
        {
            _config.Current.DesktopWeWallpapers.Remove(key);
        }
        else
        {
            if (!File.Exists(path)) return false;
            _config.Current.DesktopWeWallpapers[key] = path;
            if (key == _currentKey && _config.Current.EnableWallpaperEngineSync)
            {
                _ = WallpaperEngineService.ApplyWallpaperAsync(path);
            }
        }
        _config.Save();
        return true;
    }

    /// <summary>读取指定桌面的 WE 壁纸。</summary>
    public string? GetWeWallpaper(string key) =>
        _config.Current.DesktopWeWallpapers.TryGetValue(key, out var p) ? p : null;

    /// <summary>给指定桌面设置 Lively 壁纸（null 清除）。</summary>
    public bool SetLivelyWallpaper(string key, string? path)
    {
        if (string.IsNullOrEmpty(key)) return false;
        if (path is null)
        {
            _config.Current.DesktopLivelyWallpapers.Remove(key);
        }
        else
        {
            if (!Directory.Exists(path) && !File.Exists(path)) return false;
            _config.Current.DesktopLivelyWallpapers[key] = path;
            if (key == _currentKey && _config.Current.EnableLivelySync)
            {
                _ = LivelyWallpaperService.ApplyWallpaperAsync(path);
            }
        }
        _config.Save();
        return true;
    }

    /// <summary>读取指定桌面的 Lively 壁纸。</summary>
    public string? GetLivelyWallpaper(string key) =>
        _config.Current.DesktopLivelyWallpapers.TryGetValue(key, out var p) ? p : null;

    /// <summary>当前桌面的图标（公共桌面的带“（公共）”后缀以便区分）。</summary>
    public IReadOnlyList<string> GetCurrentFiles()
    {
        var result = new List<string>();
        result.AddRange(SetFor(_currentKey, DesktopSource.User));
        foreach (var name in SetFor(_currentKey, DesktopSource.Public))
        {
            result.Add(name + PublicSuffix);
        }
        return result.AsReadOnly();
    }

    /// <summary>
    /// 当前桌面的图标（带真实文件路径，供设置窗口显示图标）。
    /// Name 保留“（公共）”后缀，与 GetCurrentFiles 一致，供删除等操作使用。
    /// </summary>
    public IReadOnlyList<ManagedIconInfo> GetCurrentIconInfos()
    {
        var result = new List<ManagedIconInfo>();
        foreach (var (name, source) in AllIcons(_currentKey))
        {
            var isPublic = source == DesktopSource.Public;
            result.Add(new ManagedIconInfo
            {
                Name = name + (isPublic ? PublicSuffix : string.Empty),
                FileName = name,
                IsPublic = isPublic,
                SourcePath = ResolveSourcePath(name, source, _currentKey),
                OriginLabel = isPublic ? "公共桌面" : "用户桌面",
                DesktopsLabel = "当前桌面",
            });
        }
        return result.AsReadOnly();
    }

    public async Task AddIconAsync(string sourcePath)
    {
        if (!File.Exists(sourcePath))
        {
            return;
        }
        var names = SetFor(_currentKey, DesktopSource.User);
        var ext = Path.GetExtension(sourcePath);
        var baseName = Path.GetFileNameWithoutExtension(sourcePath);
        var fileName = $"{baseName}{ext}";
        var index = 1;
        while (names.Contains(fileName) ||
               File.Exists(Path.Combine(UserDesktop, fileName)) ||
               File.Exists(Path.Combine(PublicDesktop, fileName)))
        {
            fileName = $"{baseName} ({++index}){ext}";
        }

        var folder = FolderFor(_currentKey, DesktopSource.User);
        Directory.CreateDirectory(folder);
        var stored = Path.Combine(folder, fileName);
        try
        {
            if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                CreateShortcut(stored, sourcePath);
            }
            else
            {
                File.Copy(sourcePath, stored);
            }
            names.Add(fileName);
            var slot = NextSlot(SlotsFor(_currentKey));
            SlotsFor(_currentKey)[fileName] = slot;
            var (x, y) = GridFor(slot);
            PositionsFor(_currentKey)[fileName] = new IconPosition { X = x, Y = y };
            File.Copy(stored, Path.Combine(UserDesktop, fileName), true);
            DesktopIconLayout.Refresh();
            await Task.Delay(500);
            _layout.SetPosition(fileName, x, y);
            _config.Save();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"添加图标失败：{ex.Message}");
        }
    }

    private static void CreateShortcut(string shortcutPath, string targetPath)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("无法创建 WScript.Shell 实例。");
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic shortcut = shell.CreateShortcut(shortcutPath);
        shortcut.TargetPath = targetPath;
        shortcut.WorkingDirectory = Path.GetDirectoryName(targetPath) ?? string.Empty;
        shortcut.IconLocation = $"{targetPath},0";
        shortcut.Save();
    }

    /// <summary>删除单个图标（自成一个撤销单元）。</summary>
    public void RemoveIcon(string displayedName) => RemoveIcons(new[] { displayedName });

    /// <summary>
    /// 批量删除：同一次调用里的所有图标共享一个批次号，Ctrl+Z 一次整批恢复。
    /// </summary>
    public void RemoveIcons(IEnumerable<string> displayedNames)
    {
        var batchId = Guid.NewGuid().ToString("N");
        foreach (var displayedName in displayedNames)
        {
            RemoveOne(displayedName, batchId);
        }
    }

    private void RemoveOne(string displayedName, string batchId)
    {
        var isPublic = displayedName.EndsWith(PublicSuffix, StringComparison.Ordinal);
        var name = isPublic
            ? displayedName[..^PublicSuffix.Length]
            : displayedName;
        var source = isPublic ? DesktopSource.Public : DesktopSource.User;
        var names = SetFor(_currentKey, source);
        if (!names.Remove(name))
        {
            return;
        }

        // 删除前先备份文件，并记录原始槽位/位置，供 Ctrl+Z 撤销恢复。
        var entry = new UndoEntry
        {
            BatchId = batchId,
            DesktopKey = _currentKey,
            Source = source,
            Name = name,
            Slot = SlotsFor(_currentKey).TryGetValue(name, out var slot) ? slot : -1,
            Position = PositionsFor(_currentKey).TryGetValue(name, out var pos)
                ? new IconPosition { X = pos.X, Y = pos.Y }
                : null,
        };

        try
        {
            var realDesktop = source == DesktopSource.User ? UserDesktop : PublicDesktop;
            var onDesktop = Path.Combine(realDesktop, name);
            var inStore = Path.Combine(FolderFor(_currentKey, source), name);

            // 备份实际存在的文件（桌面上的优先，否则分组文件夹里的）
            var existing = File.Exists(onDesktop) ? onDesktop : (File.Exists(inStore) ? inStore : null);
            if (existing is not null)
            {
                var backupDir = Path.Combine(UndoRoot, DateTime.UtcNow.Ticks.ToString());
                Directory.CreateDirectory(backupDir);
                var backupPath = Path.Combine(backupDir, name);
                File.Copy(existing, backupPath, true);
                entry.BackupPath = backupPath;
            }

            if (File.Exists(onDesktop)) File.Delete(onDesktop);
            if (File.Exists(inStore)) File.Delete(inStore);
            SlotsFor(_currentKey).Remove(name);
            PositionsFor(_currentKey).Remove(name);

            _undoStack.Add(entry);
            SaveUndoStack();
            DesktopIconLayout.Refresh();
            _config.Save();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"删除图标失败：{ex.Message}");
            // 删除失败则把清单恢复，避免配置与实际不符
            names.Add(name);
        }
    }

    /// <summary>
    /// 撤销上一次删除：恢复整批（一次批量删除的所有图标一起还原）。
    /// 兼容旧数据：批次号为空的历史记录只恢复栈顶一条。
    /// </summary>
    public async Task<bool> UndoLastRemoveAsync()
    {
        if (_undoStack.Count == 0 || _disposed)
        {
            return false;
        }
        var indexes = IconSyncMath.SelectUndoBatchIndexes(
            _undoStack.Select(e => (string?)e.BatchId).ToList());
        var batch = indexes.Select(i => _undoStack[i]).ToList();
        var restored = 0;
        try
        {
            foreach (var entry in batch)
            {
                // 只在文件确实来自备份时才恢复原文件；否则恢复清单/槽位/位置（文件可能已不在，退化为图标库项）
                if (!string.IsNullOrEmpty(entry.BackupPath) && File.Exists(entry.BackupPath))
                {
                    var realDesktop = entry.Source == DesktopSource.User ? UserDesktop : PublicDesktop;
                    var folder = FolderFor(entry.DesktopKey, entry.Source);
                    Directory.CreateDirectory(folder);
                    File.Copy(entry.BackupPath, Path.Combine(folder, entry.Name), true);

                    // 若撤销的正是当前桌面，把文件放回真实桌面
                    if (string.Equals(entry.DesktopKey, _currentKey, StringComparison.OrdinalIgnoreCase) && IsVisible)
                    {
                        var target = Path.Combine(realDesktop, entry.Name);
                        if (!File.Exists(target))
                        {
                            File.Copy(entry.BackupPath, target, true);
                        }
                    }
                }

                var names = SetFor(entry.DesktopKey, entry.Source);
                if (!names.Contains(entry.Name))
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

            // 从栈中移除已恢复的整批（按引用精确移除，避免误删其它批次）
            foreach (var entry in batch)
            {
                _undoStack.Remove(entry);
            }
            SaveUndoStack();
            DesktopIconLayout.Refresh();
            if (batch.Any(e => string.Equals(e.DesktopKey, _currentKey, StringComparison.OrdinalIgnoreCase)) && IsVisible)
            {
                await ApplyPositions(_currentKey);
            }
            _config.Save();
            AppLogger.Info($"撤销删除：恢复 {restored} 个图标");
            return restored > 0;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"撤销删除失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>是否还有可撤销的删除操作。</summary>
    public bool CanUndo => _undoStack.Count > 0 && !_disposed;

    /// <summary>
    /// 把图标移动到目标桌面：从其它所有桌面移除，最终只属于目标桌面。
    /// 同步清单、槽位、位置与物理文件（真实桌面 + 分组文件夹）。
    /// </summary>
    /// <param name="fileName">不含“（公共）”后缀的真实文件名。</param>
    /// <param name="isPublic">图标是否来自公共桌面。</param>
    /// <param name="targetKey">目标桌面 GUID。</param>
    public bool MoveIconToDesktop(string fileName, bool isPublic, string targetKey)
    {
        if (_disposed || _switching || _movingFiles ||
            string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(targetKey))
        {
            return false;
        }
        var source = isPublic ? DesktopSource.Public : DesktopSource.User;
        var realDesktop = isPublic ? PublicDesktop : UserDesktop;
        var onDesktop = Path.Combine(realDesktop, fileName);
        var isTargetCurrent = string.Equals(targetKey, _currentKey, StringComparison.OrdinalIgnoreCase);

        lock (_sync)
        {
            try
            {
                // 找到可复制的物理文件（真实桌面优先，其次任意分组文件夹）
                var fromPath = ResolveSourcePath(fileName, source, targetKey);
                if (string.IsNullOrEmpty(fromPath) || !File.Exists(fromPath))
                {
                    AppLogger.Info($"移动图标失败：找不到文件 {fileName}");
                    return false;
                }

                // 当前持有该图标的桌面
                var holders = AllKeys()
                    .Where(key => SetFor(key, source)
                        .Any(n => n.Equals(fileName, StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                // 保留目标桌面原有的槽位/位置（移动到自己时不应改变排版）
                var slotsTarget = SlotsFor(targetKey);
                var positionsTarget = PositionsFor(targetKey);
                var keepSlot = slotsTarget.TryGetValue(fileName, out var oldSlot) ? (int?)oldSlot : null;
                var keepPos = positionsTarget.TryGetValue(fileName, out var oldPos)
                    ? new IconPosition { X = oldPos.X, Y = oldPos.Y }
                    : null;

                // 从所有持有者的清单/槽位/位置中移除
                foreach (var key in holders)
                {
                    SetFor(key, source).RemoveAll(
                        n => n.Equals(fileName, StringComparison.OrdinalIgnoreCase));
                    SlotsFor(key).Remove(fileName);
                    PositionsFor(key).Remove(fileName);
                }

                // 加入目标桌面（无原槽位时分配末尾槽位）
                var targetNames = SetFor(targetKey, source);
                if (!targetNames.Contains(fileName, StringComparer.OrdinalIgnoreCase))
                {
                    targetNames.Add(fileName);
                }
                var slot = keepSlot ?? NextSlot(slotsTarget);
                slotsTarget[fileName] = slot;
                var (x, y) = keepPos is not null ? (keepPos.X, keepPos.Y) : GridFor(slot);
                positionsTarget[fileName] = new IconPosition { X = x, Y = y };

                // 文件处置：先复制到目标分组文件夹，再删除其它位置的副本。
                var stored = Path.Combine(FolderFor(targetKey, source), fileName);
                var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { stored };
                if (isTargetCurrent)
                {
                    keep.Add(onDesktop);
                }
                var oldLocations = new List<string> { onDesktop };
                oldLocations.AddRange(holders.Select(key => Path.Combine(FolderFor(key, source), fileName)));
                oldLocations.Add(fromPath);

                _movingFiles = true;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
                    var plan = IconSyncMath.ComputeMovePlan(oldLocations, stored);
                    if (plan.NeedsCopy)
                    {
                        File.Copy(plan.SourcePath, stored, true);
                    }
                    foreach (var old in plan.PathsToDelete.Where(p => !keep.Contains(p)))
                    {
                        if (File.Exists(old))
                        {
                            File.Delete(old);
                        }
                    }
                    if (isTargetCurrent && !File.Exists(onDesktop))
                    {
                        File.Copy(stored, onDesktop, true);
                    }
                }
                finally
                {
                    _movingFiles = false;
                }

                _config.Save();
                DesktopIconLayout.Refresh();
                var label = targetKey[..Math.Min(8, targetKey.Length)];
                AppLogger.Info($"移动图标：{fileName} -> {label}（{(isPublic ? "公共桌面" : "用户桌面")}）");
                return true;
            }
            catch (Exception ex)
            {
                _movingFiles = false;
                AppLogger.Info($"移动图标失败：{ex.Message}");
                return false;
            }
        }
    }

    public void MoveIcon(int oldIndex, int newIndex)
    {
        var all = AllIcons(_currentKey);
        if (oldIndex < 0 || newIndex < 0 || oldIndex >= all.Count || newIndex >= all.Count)
        {
            return;
        }
        var item = all[oldIndex];
        all.RemoveAt(oldIndex);
        all.Insert(newIndex, item);

        var user = SetFor(_currentKey, DesktopSource.User);
        var pub = SetFor(_currentKey, DesktopSource.Public);
        user.Clear();
        pub.Clear();
        foreach (var (name, source) in all)
        {
            if (source == DesktopSource.User) user.Add(name); else pub.Add(name);
        }

        // 重新分配槽位并按新顺序落位，保证“上移/下移”在桌面上可见。
        var slots = SlotsFor(_currentKey);
        for (var i = 0; i < all.Count; i++)
        {
            slots[all[i].Name] = i;
            var (x, y) = GridFor(i);
            PositionsFor(_currentKey)[all[i].Name] = new IconPosition { X = x, Y = y };
        }
        _config.Save();
        DesktopIconLayout.Refresh();
        _ = Task.Run(async () =>
        {
            await Task.Delay(300);
            await ApplyPositions(_currentKey);
        });
    }

    public bool IsVisible { get; private set; } = true;

    public async void SetVisible(bool visible)
    {
        if (visible == IsVisible || _switching)
        {
            return;
        }
        if (visible)
        {
            MoveIn(_currentKey);
        }
        else
        {
            SavePositions(_currentKey);
            MoveOut(_currentKey);
        }
        IsVisible = visible;
        DesktopIconLayout.Refresh();
        if (visible)
        {
            await Task.Delay(600);
            await ApplyPositions(_currentKey);
        }
        _config.Save();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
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

        var baseline = _config.Current.BaselineDesktopKey;
        if (!string.IsNullOrEmpty(baseline))
        {
            // 退出时无条件恢复初始桌面：即使当前就是初始桌面，
            // 用户可能按过 Ctrl+Alt+S 隐藏图标（文件已移出），也必须放回去。
            if (baseline != _currentKey)
            {
                SavePositions(_currentKey);
                MoveOut(_currentKey);
                _currentKey = baseline;
            }
            EnsureFolder(baseline, DesktopSource.User);
            EnsureFolder(baseline, DesktopSource.Public);
            SetFor(baseline, DesktopSource.User);
            SetFor(baseline, DesktopSource.Public);
            MoveIn(baseline);
            DesktopIconLayout.Refresh();
        }
        // 恢复用户原壁纸（退出后不留痕迹）
        if (_config.Current.EnableDesktopWallpaper && !string.IsNullOrEmpty(_originalWallpaper))
        {
            WallpaperService.Set(_originalWallpaper);
            AppLogger.Info("退出：已恢复原壁纸");
        }
        _config.Save();
        // 正常退出：清除日志，下次启动就知道无需崩溃恢复
        _journal.Clear();
    }
}
