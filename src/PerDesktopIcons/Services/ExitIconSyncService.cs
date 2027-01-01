using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// 退出同步编排：
/// 1) 正常退出恢复原有桌面后，把其他虚拟桌面分组里的图标临时复制到系统桌面并写入清单；
/// 2) 下次启动时按清单回收未改动的临时副本，恢复到退出前各桌面的图标分配，
///    同时保留用户退出后新加或修改过的同名文件。
/// </summary>
public sealed class ExitIconSyncService
{
    private readonly IconFileMover _mover;
    private readonly ExitSyncJournal _journal;

    public ExitIconSyncService(IconFileMover mover, string configDirectory)
    {
        _mover = mover;
        _journal = new ExitSyncJournal(configDirectory);
    }

    private sealed record CopyPlan(ExitSyncEntry Entry, string SourcePath, string DestinationPath);

    /// <summary>
    /// 启动时回收上次正常退出留下的临时副本。必须在崩溃恢复、基准桌面交接和纳入新图标之前调用。
    /// </summary>
    public void RestoreOnStartup(string activeKey)
    {
        try
        {
            var entries = _journal.Read();
            if (entries.Count == 0)
            {
                return;
            }
            var leftover = new List<ExitSyncEntry>();
            foreach (var entry in entries)
            {
                if (!RestoreEntry(entry, activeKey))
                {
                    leftover.Add(entry);
                }
            }
            if (leftover.Count == 0)
            {
                _journal.Clear();
                AppLogger.Info($"启动时已处理 {entries.Count} 条退出同步记录，桌面已恢复为退出前的桌面图标分配。");
            }
            else
            {
                _journal.Write(leftover);
                AppLogger.Warn($"启动时处理退出同步记录：成功 {entries.Count - leftover.Count} 条，剩余 {leftover.Count} 条待下次重试。");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"启动时回收退出同步图标失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 退出恢复原有桌面后，把所有虚拟桌面分组目录中仍存在的图标临时复制到系统桌面。
    /// 不覆盖桌面已有同名文件、不删除分组副本、不写入桌面配置；先写清单再复制，确保可安全回收。
    /// </summary>
    public void SyncOnExit(string restoredKey, string? lastActiveKey)
    {
        if (!IconSyncMath.IsValidDesktopKey(restoredKey))
        {
            return;
        }
        IReadOnlyList<CopyPlan> plans;
        try
        {
            plans = BuildExitPlan(restoredKey, lastActiveKey);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"退出同步全部图标到系统桌面失败：{ex.Message}");
            return;
        }
        if (plans.Count == 0)
        {
            // 无可同步项：不覆盖可能残留的旧清单（通常启动时已清空），避免丢掉上次处理失败待重试的记录
            return;
        }

        // 上次启动回收失败（例如文件被占用）留下的记录必须继续保留，不能因为本次退出就丢弃，
        // 否则桌面上那些旧临时副本会失去追踪并在下次启动被当成用户新文件纳入当前桌面。
        var previous = _journal.Read()
            .Where(e => e is not null)
            .ToList();
        var plannedEntries = plans.Select(p => p.Entry).ToList();
        var plannedKeys = new HashSet<string>(plannedEntries.Select(EntryKey), StringComparer.OrdinalIgnoreCase);
        var carriedOver = previous.Where(e => !plannedKeys.Contains(EntryKey(e))).ToList();

        // 必须先成功写入清单再复制：否则程序在复制后崩溃/被杀，下次启动将无法区分临时副本与用户新文件。
        if (!_journal.Write(plannedEntries.Concat(carriedOver).ToList()))
        {
            AppLogger.Warn("退出同步：无法写入退出同步清单，已跳过同步以避免下次启动把临时副本并入当前桌面。");
            return;
        }

        var copied = CopyIcons(plans);
        var finalEntries = copied.Concat(carriedOver).ToList();
        if (finalEntries.Count == 0)
        {
            _journal.Clear();
            return;
        }
        // 用实际复制成功的条目刷新清单（复制失败的条目不保留，避免下次无意义重试；旧遗留记录继续保留）
        _journal.Write(finalEntries);
        if (copied.Count == 0)
        {
            return;
        }
        AppLogger.Info($"退出同步：已将 {copied.Count} 个其他桌面图标临时复制到系统桌面（分组副本保留；下次启动自动回收并保留用户新加或修改的文件）。");
    }

    private List<CopyPlan> BuildExitPlan(string restoredKey, string? lastActiveKey)
    {
        var plans = new List<CopyPlan>();
        if (!Directory.Exists(_mover.StoreRoot))
        {
            return plans;
        }
        var candidates = ScanStoredIcons();
        var chosen = ExitSyncMath.PlanExitIconSync(
            candidates,
            IconFileMover.ScanDesktop(_mover.UserDesktop),
            IconFileMover.ScanDesktop(_mover.PublicDesktop),
            restoredKey,
            lastActiveKey);

        foreach (var icon in chosen)
        {
            try
            {
                var info = new FileInfo(icon.SourcePath);
                if (!info.Exists) continue;
                var source = icon.IsPublic ? DesktopSource.Public : DesktopSource.User;
                var entry = new ExitSyncEntry
                {
                    DesktopKey = icon.DesktopKey,
                    IsPublic = icon.IsPublic,
                    Name = icon.Name,
                    Length = info.Length,
                    LastWriteUtcTicks = info.LastWriteTimeUtc.Ticks,
                };
                plans.Add(new CopyPlan(entry, icon.SourcePath, Path.Combine(_mover.RealDesktopFor(source), icon.Name)));
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"退出同步：读取 {icon.Name} 信息失败：{ex.Message}");
            }
        }
        return plans;
    }

    private List<ExitSyncMath.ExitSyncIcon> ScanStoredIcons()
    {
        var candidates = new List<ExitSyncMath.ExitSyncIcon>();
        if (!IconFileMover.IsPathChainFreeOfLinks(_mover.StoreRoot))
        {
            AppLogger.Warn("退出同步：图标存储目录含目录链接，已跳过扫描以保护目录外文件。");
            return candidates;
        }
        string[] keyDirs;
        try
        {
            keyDirs = Directory.GetDirectories(_mover.StoreRoot);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"退出同步：扫描分组图标目录失败：{ex.Message}");
            return candidates;
        }
        foreach (var keyDir in keyDirs)
        {
            try
            {
                var key = Path.GetFileName(keyDir);
                if (!IconSyncMath.IsValidDesktopKey(key)) continue;
                if ((File.GetAttributes(keyDir) & FileAttributes.ReparsePoint) != 0) continue;
                foreach (var (sub, source) in new[] { ("User", DesktopSource.User), ("Public", DesktopSource.Public) })
                {
                    var folder = Path.Combine(keyDir, sub);
                    if (!Directory.Exists(folder)) continue;
                    if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
                    foreach (var name in IconFileMover.ScanDesktop(folder))
                    {
                        var storedPath = Path.Combine(folder, name);
                        // 不把存储目录里的符号链接文件（可能指向目录外文件）复制到系统桌面
                        if (IconFileMover.IsLinkFile(storedPath))
                        {
                            AppLogger.Warn($"退出同步：跳过符号链接文件 {name}");
                            continue;
                        }
                        candidates.Add(new ExitSyncMath.ExitSyncIcon(key, source == DesktopSource.Public, name, storedPath));
                    }
                }
            }
            catch (Exception ex)
            {
                // 单个桌面目录不可读（权限/占用）不应导致其它桌面的图标全部漏同步
                AppLogger.Warn($"退出同步：扫描分组目录 {Path.GetFileName(keyDir)} 失败：{ex.Message}");
            }
        }
        return candidates;
    }

    private List<ExitSyncEntry> CopyIcons(IReadOnlyList<CopyPlan> plans)
    {
        var copied = new List<ExitSyncEntry>();
        foreach (var item in plans)
        {
            var tempPath = TempPathFor(item.DestinationPath);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(item.DestinationPath)!);
                // 先复制到同目录临时文件再原子改名就位：若复制途中崩溃/断电，桌面上只会留下被扫描忽略的
                // .tmp 临时文件，不会出现半截同名文件被下次启动误判为“用户修改过的文件”而保留下来。
                if (File.Exists(tempPath))
                {
                    IconFileMover.DeleteFileForce(tempPath);
                }
                File.Copy(item.SourcePath, tempPath, overwrite: false);
                try
                {
                    File.Move(tempPath, item.DestinationPath, overwrite: false);
                }
                catch
                {
                    try { if (File.Exists(tempPath)) IconFileMover.DeleteFileForce(tempPath); } catch { }
                    throw;
                }
                // 显式对齐修改时间，确保目标文件指纹与清单记录一致（下次启动才能识别为同步副本）。
                // 只读源文件复制出的目标也是只读，改时间可能失败；此时按实际文件指纹登记，绝不能把已复制的文件漏出清单。
                try
                {
                    File.SetLastWriteTimeUtc(item.DestinationPath, new DateTime(item.Entry.LastWriteUtcTicks, DateTimeKind.Utc));
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"退出同步：对齐 {item.Entry.Name} 修改时间失败（按实际指纹记录）：{ex.Message}");
                }
                long length = item.Entry.Length;
                long lastWriteTicks = item.Entry.LastWriteUtcTicks;
                try
                {
                    var info = new FileInfo(item.DestinationPath);
                    if (info.Exists)
                    {
                        length = info.Length;
                        lastWriteTicks = info.LastWriteTimeUtc.Ticks;
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"退出同步：读取 {item.Entry.Name} 目标指纹失败（沿用计划指纹）：{ex.Message}");
                }
                copied.Add(new ExitSyncEntry
                {
                    DesktopKey = item.Entry.DesktopKey,
                    IsPublic = item.Entry.IsPublic,
                    Name = item.Entry.Name,
                    Length = length,
                    LastWriteUtcTicks = lastWriteTicks,
                });
                AppLogger.Info($"退出同步：{item.Entry.Name}（{IconSyncMath.ShortKey(item.Entry.DesktopKey)}）已复制到系统桌面");
            }
            catch (IOException) when (File.Exists(item.DestinationPath))
            {
                // 复制途中桌面出现了同名文件：按“不覆盖已有文件”跳过
                TryDeleteTemp(tempPath);
                AppLogger.Info($"退出同步：跳过已存在的桌面文件 {item.Entry.Name}");
            }
            catch (Exception ex)
            {
                // 复制中途失败（源文件被占用/磁盘不足等）会留下半截 .tmp，必须立即清理而不是等下次启动
                TryDeleteTemp(tempPath);
                AppLogger.Warn($"退出同步：复制 {item.Entry.Name} 到系统桌面失败：{ex.Message}");
            }
        }
        return copied;
    }

    /// <summary>回收一条记录；返回 false 表示处理失败，应保留在清单中供下次重试。</summary>
    private bool RestoreEntry(ExitSyncEntry entry, string activeKey)
    {
        if (entry is null) return true;
        if (!IconSyncMath.IsValidDesktopKey(entry.DesktopKey) ||
            !IconSyncMath.IsSafeIconFileName(entry.Name) ||
            IconSyncMath.IsIgnoredDesktopFile(entry.Name))
        {
            AppLogger.Warn($"退出同步恢复：忽略非法记录 {entry.Name}");
            return true;
        }

        var source = entry.IsPublic ? DesktopSource.Public : DesktopSource.User;
        var ownerKey = entry.DesktopKey.Trim();
        string desktopPath;
        string storePath;
        try
        {
            desktopPath = Path.Combine(_mover.RealDesktopFor(source), entry.Name);
            storePath = Path.Combine(_mover.FolderFor(ownerKey, source), entry.Name);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"退出同步恢复：解析 {entry.Name} 路径失败：{ex.Message}");
            return true;
        }
        if (!_mover.IsStoreFolderSafe(ownerKey, source))
        {
            AppLogger.Warn($"退出同步恢复：分组目录是目录链接，跳过对 {entry.Name} 的自动回收以保护目录外文件。");
            return true;
        }

        // 清理上次同步途中崩溃可能留下的临时文件（位于真实桌面、扩展名 .tmp，不会被纳入桌面图标）。
        try
        {
            var staleTemp = TempPathFor(desktopPath);
            if (File.Exists(staleTemp)) IconFileMover.DeleteFileForce(staleTemp);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"退出同步恢复：清理临时文件 {entry.Name} 失败：{ex.Message}");
        }

        var desktopExists = File.Exists(desktopPath);
        var storeExists = File.Exists(storePath);
        var ownerIsActive = IconSyncMath.IsValidDesktopKey(activeKey) &&
                            string.Equals(ownerKey, activeKey.Trim(), StringComparison.OrdinalIgnoreCase);
        var fingerprintMatches = desktopExists && MatchesFingerprint(desktopPath, entry);
        var action = ExitSyncMath.DecideRestore(ownerIsActive, desktopExists, fingerprintMatches, storeExists);

        try
        {
            switch (action)
            {
                case ExitSyncMath.RestoreAction.SkipMissing:
                    break;
                case ExitSyncMath.RestoreAction.RemoveDesktopDuplicate:
                    IconFileMover.DeleteFileForce(desktopPath);
                    AppLogger.Info($"退出同步恢复：{entry.Name} 临时副本已从桌面移除（原属 {IconSyncMath.ShortKey(ownerKey)}）");
                    break;
                case ExitSyncMath.RestoreAction.MoveBackToOwnerStore:
                    Directory.CreateDirectory(Path.GetDirectoryName(storePath)!);
                    File.Move(desktopPath, storePath);
                    AppLogger.Info($"退出同步恢复：{entry.Name} 已移回原桌面分组（{IconSyncMath.ShortKey(ownerKey)}）");
                    break;
                case ExitSyncMath.RestoreAction.KeepAsUserFile:
                    AppLogger.Info($"退出同步恢复：保留用户修改过的桌面文件 {entry.Name}（不再按临时副本删除）");
                    break;
                case ExitSyncMath.RestoreAction.KeepActiveDesktop:
                    // 只有桌面副本仍与同步时指纹一致，才能确认它是分组原件的完整拷贝，此时才删除分组重复副本；
                    // 若桌面文件已被用户修改/替换（或复制中途崩溃），保留分组原件作为兜底，避免唯一原件被误删。
                    if (storeExists && fingerprintMatches)
                    {
                        IconFileMover.DeleteFileForce(storePath);
                        AppLogger.Info($"退出同步恢复：{entry.Name} 留在当前桌面，已移除分组内重复副本（{IconSyncMath.ShortKey(ownerKey)}）");
                    }
                    if (!fingerprintMatches)
                    {
                        AppLogger.Info(storeExists
                            ? $"退出同步恢复：保留用户修改过的当前桌面文件 {entry.Name}（分组原件仍保留）"
                            : $"退出同步恢复：保留用户修改过的当前桌面文件 {entry.Name}");
                    }
                    break;
                case ExitSyncMath.RestoreAction.RestoreActiveFromStore:
                    Directory.CreateDirectory(Path.GetDirectoryName(desktopPath)!);
                    File.Move(storePath, desktopPath);
                    AppLogger.Info($"退出同步恢复：{entry.Name} 已从分组恢复到当前桌面（{IconSyncMath.ShortKey(ownerKey)}）");
                    break;
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"退出同步恢复：处理 {entry.Name} 失败（保留记录待下次重试）：{ex.Message}");
            return false;
        }
    }

    private static string TempPathFor(string destinationPath) => destinationPath + ".pdi-sync.tmp";

    private static void TryDeleteTemp(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath)) IconFileMover.DeleteFileForce(tempPath);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"退出同步：清理临时文件失败 {Path.GetFileName(tempPath)}：{ex.Message}");
        }
    }

    private static string EntryKey(ExitSyncEntry entry) =>
        $"{(entry.IsPublic ? "P" : "U")}|{entry.Name}";

    private static bool MatchesFingerprint(string desktopPath, ExitSyncEntry entry)
    {
        try
        {
            var info = new FileInfo(desktopPath);
            return ExitSyncMath.MatchesFingerprint(info.Length, info.LastWriteTimeUtc.Ticks, entry);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"退出同步恢复：读取桌面文件 {entry.Name} 指纹失败：{ex.Message}");
            return false;
        }
    }
}
