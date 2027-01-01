using System.Text.Json;
using System.Text.Json.Serialization;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>图标来源：用户桌面或公共桌面。</summary>
public enum DesktopSource
{
    User,
    Public,
}

/// <summary>删除撤销栈的一条记录（同一次批量删除共享 BatchId，Ctrl+Z 整批还原）。</summary>
public sealed class UndoEntry
{
    public string BatchId { get; set; } = string.Empty;
    public string DesktopKey { get; set; } = string.Empty;

    [JsonIgnore]
    public DesktopSource Source { get; set; }

    public string Name { get; set; } = string.Empty;
    public int Slot { get; set; }
    public IconPosition? Position { get; set; }
    public string BackupPath { get; set; } = string.Empty;

    public string SourceName
    {
        get => Source == DesktopSource.User ? "User" : "Public";
        set => Source = value == "Public" ? DesktopSource.Public : DesktopSource.User;
    }
}

/// <summary>
/// 误删撤销存储：管理磁盘备份（按 BatchId 分目录，7 天自动清理）和 undo.json 原子持久化。
/// </summary>
public sealed class UndoStore
{
    private readonly string _undoFilePath;
    private readonly string _undoRoot;
    private readonly object _lock = new();
    private readonly List<UndoEntry> _stack = new();

    public UndoStore(string configDirectory, string undoRoot)
    {
        _undoFilePath = Path.Combine(configDirectory, "undo.json");
        _undoRoot = undoRoot;
    }

    public bool CanUndo
    {
        get
        {
            lock (_lock)
            {
                return _stack.Count > 0;
            }
        }
    }

    public void Load()
    {
        lock (_lock)
        {
            try
            {
                // 撤销根目录被替换成目录联接时不能信任其中的 undo.json/备份路径，
                // 否则高权限进程可能顺着链接读取并恢复目录外文件。
                if (!IconFileMover.IsPathChainFreeOfLinks(_undoRoot) ||
                    !IconFileMover.IsPathChainFreeOfLinks(_undoFilePath))
                {
                    _stack.Clear();
                    AppLogger.Warn("撤销备份根目录或撤销清单含目录链接，已跳过加载撤销记录。");
                    return;
                }
                if (File.Exists(_undoFilePath))
                {
                    var json = File.ReadAllText(_undoFilePath);
                    var items = JsonSerializer.Deserialize<List<UndoEntry>>(json);
                    if (items is not null)
                    {
                        _stack.Clear();
                        _stack.AddRange(items.Where(i =>
                            i is not null &&
                            !string.IsNullOrEmpty(i.BackupPath) && File.Exists(i.BackupPath) &&
                            IsInsideUndoRoot(i.BackupPath) &&
                            IconFileMover.IsPathChainFreeOfLinks(i.BackupPath) &&
                            IconSyncMath.IsValidDesktopKey(i.DesktopKey) &&
                            IconSyncMath.IsSafeIconFileName(i.Name)));
                    }
                }
            }
            catch (JsonException ex)
            {
                // undo.json 损坏时先保留一份 .corrupt 备份，后续 SaveLocked 覆盖原文件后仍可人工恢复
                var backup = AtomicFileStore.BackupCorruptFile(_undoFilePath);
                _stack.Clear();
                AppLogger.Warn(backup is null
                    ? $"加载撤销栈失败（JSON 损坏，且备份损坏文件失败）：{ex.Message}"
                    : $"加载撤销栈失败（JSON 损坏），已备份至 {Path.GetFileName(backup)}：{ex.Message}");
            }
            catch (Exception ex)
            {
                AppLogger.Info($"加载撤销栈失败：{ex.Message}");
            }
            finally
            {
                // undo.json 不存在或损坏时也要清理过期备份目录，避免旧备份永久占用空间
                CleanupOldBackupsLocked();
            }
        }
    }

    /// <summary>把即将删除的文件备份到批次专属目录，避免快速循环内 Ticks 撞名。</summary>
    public string BackupFile(string existingPath, string batchId, string fileName)
    {
        if (!IconFileMover.IsPathChainFreeOfLinks(_undoRoot))
        {
            throw new InvalidOperationException("撤销备份目录含目录链接，已拒绝写入。");
        }
        var batchFolder = string.IsNullOrWhiteSpace(batchId)
            ? Guid.NewGuid().ToString("N")
            : batchId;
        var backupDir = Path.Combine(_undoRoot, batchFolder);
        Directory.CreateDirectory(backupDir);
        if (!IconFileMover.IsPathChainFreeOfLinks(backupDir))
        {
            throw new InvalidOperationException("撤销备份批次目录含目录链接，已拒绝写入。");
        }
        if (IconFileMover.IsLinkFile(existingPath))
        {
            throw new InvalidOperationException("拒绝将符号链接文件复制到撤销备份。");
        }
        var backupPath = Path.Combine(backupDir, fileName);
        if (File.Exists(backupPath))
        {
            // 同批次里用户桌面与公共桌面万一有同名文件，追加唯一子目录隔离
            backupDir = Path.Combine(backupDir, Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(backupDir);
            backupPath = Path.Combine(backupDir, fileName);
        }
        File.Copy(existingPath, backupPath, overwrite: true);
        return backupPath;
    }

    public void Push(UndoEntry entry)
    {
        lock (_lock)
        {
            _stack.Add(entry);
            SaveLocked();
        }
    }

    public IReadOnlyList<UndoEntry> PeekTopBatch()
    {
        lock (_lock)
        {
            if (_stack.Count == 0)
            {
                return Array.Empty<UndoEntry>();
            }
            var indexes = IconSyncMath.SelectUndoBatchIndexes(
                _stack.Select(e => (string?)e.BatchId).ToList());
            return indexes.Select(i => _stack[i]).ToList();
        }
    }

    public void RemoveBatch(IEnumerable<UndoEntry> entries)
    {
        lock (_lock)
        {
            foreach (var entry in entries)
            {
                _stack.Remove(entry);
            }
            SaveLocked();
        }
    }

    private void CleanupOldBackupsLocked()
    {
        try
        {
            if (!Directory.Exists(_undoRoot))
            {
                return;
            }
            // 备份根目录若是目录链接，删除旧目录会穿透链接删到目录外文件
            if (!IconFileMover.IsPathChainFreeOfLinks(_undoRoot))
            {
                AppLogger.Warn("撤销备份根目录是目录链接，跳过自动清理以保护目录外文件。");
                return;
            }
            var cutoff = DateTime.UtcNow.AddDays(-7);
            var removed = 0;
            foreach (var dir in Directory.GetDirectories(_undoRoot))
            {
                try
                {
                    // 链接目录自身绝不递归进入（DeleteDirectoryForce 会跟随链接遍历到目录外）
                    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }
                    if (new DirectoryInfo(dir).CreationTimeUtc < cutoff)
                    {
                        DeleteDirectoryForce(dir);
                        removed++;
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"清理备份 {dir} 失败：{ex.Message}");
                }
            }
            var before = _stack.Count;
            _stack.RemoveAll(i => !string.IsNullOrEmpty(i.BackupPath) && !File.Exists(i.BackupPath));
            if (removed > 0 || _stack.Count != before)
            {
                AppLogger.Info($"清理旧备份 {removed} 个目录，撤销项 {before}->{_stack.Count}");
                SaveLocked();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"清理备份失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 递归删除目录（含只读文件/目录）：撤销备份由 File.Copy 从只读源文件复制而来会继承只读属性，
    /// 直接用 Directory.Delete 会因访问被拒绝而永远清不掉旧备份。
    /// </summary>
    private static void DeleteDirectoryForce(string directory)
    {
        foreach (var file in Directory.GetFiles(directory))
        {
            IconFileMover.DeleteFileForce(file);
        }
        foreach (var sub in Directory.GetDirectories(directory))
        {
            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
            {
                Directory.Delete(sub);
                continue;
            }
            DeleteDirectoryForce(sub);
        }
        var attributes = File.GetAttributes(directory);
        if ((attributes & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(directory, attributes & ~FileAttributes.ReadOnly);
        }
        Directory.Delete(directory, recursive: false);
    }

    /// <summary>撤销记录里的备份路径必须位于撤销备份根目录内，防止被篡改的 undo.json 让高权限进程复制/恢复任意文件。</summary>
    private bool IsInsideUndoRoot(string path)
    {
        try
        {
            var fullRoot = Path.GetFullPath(_undoRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                           + Path.DirectorySeparatorChar;
            var fullPath = Path.GetFullPath(path);
            return fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private void SaveLocked()
    {
        try
        {
            var json = JsonSerializer.Serialize(_stack);
            AtomicFileStore.WriteAllTextAtomic(_undoFilePath, json);
        }
        catch (Exception ex)
        {
            AppLogger.Info($"保存撤销栈失败：{ex.Message}");
        }
    }
}
