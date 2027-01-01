using System.Runtime.InteropServices;
using System.Text.Json;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

public sealed record IconBackupFile(string DesktopKey, bool IsPublic, string Name, string SourcePath)
{
    public string RelativePath => Path.Combine("DesktopIcons", DesktopKey.ToLowerInvariant(), IsPublic ? "Public" : "User", Name);
}

public sealed class IconChangeBackupManifest
{
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string Reason { get; set; } = string.Empty;
    public List<string> Files { get; set; } = new();
}

/// <summary>
/// Keeps one recovery snapshot and one baseline for detecting Explorer additions/deletions.
/// A generation becomes visible only after every file and the config have been copied.
/// Initial/manual backups are outside this service's root and are never pruned.
/// </summary>
public sealed class IconChangeBackupService
{
    private sealed class BackupState
    {
        public string Baseline { get; set; } = string.Empty;
        public string Latest { get; set; } = string.Empty;
    }

    private readonly string _root;
    private readonly object _gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    public IconChangeBackupService(string root) => _root = Path.GetFullPath(root);

    public string? LatestSnapshotDirectory
    {
        get
        {
            lock (_gate)
            {
                var state = ReadState();
                return string.IsNullOrEmpty(state.Latest) ? null : GenerationPath(state.Latest);
            }
        }
    }

    public IconChangeBackupManifest? GetLatestManifest()
    {
        lock (_gate)
        {
            var path = LatestSnapshotDirectory;
            return path is null ? null : TryReadManifest(path);
        }
    }

    /// <summary>Must succeed before an in-app operation is allowed to change files.</summary>
    public void BeforeChange(IEnumerable<IconBackupFile> files, string configJson, string reason, Func<bool>? stillValid = null)
    {
        lock (_gate)
        {
            var state = ReadState();
            var generation = Capture(files, configJson, reason, stillValid, ReusableGenerations(state));
            state.Latest = generation;
            state.Baseline = generation;
            Commit(state);
        }
    }

    /// <summary>Refresh the baseline after an app operation without replacing its recovery snapshot.</summary>
    public void AfterChange(IEnumerable<IconBackupFile> files, string configJson, Func<bool>? stillValid = null) =>
        UpdateAfterChange(files, configJson, stillValid);

    /// <summary>External deletions are recoverable from the previously captured baseline.</summary>
    public void ObserveChanges(IEnumerable<IconBackupFile> files, string configJson, Func<bool>? stillValid = null) =>
        UpdateBaseline(files, configJson, externalChange: true, stillValid);

    private void UpdateBaseline(IEnumerable<IconBackupFile> files, string configJson, bool externalChange, Func<bool>? stillValid)
    {
        lock (_gate)
        {
            var entries = ValidateFiles(files);
            var state = ReadState();
            IconChangeBackupManifest? previous = null;
            if (!string.IsNullOrEmpty(state.Baseline))
            {
                previous = TryReadManifest(GenerationPath(state.Baseline));
                if (previous is not null &&
                    !string.IsNullOrEmpty(state.Latest) &&
                    previous.Files.SequenceEqual(entries.Select(f => f.RelativePath), StringComparer.OrdinalIgnoreCase)) return;
            }
            var generation = Capture(entries, configJson, externalChange ? "ExplorerChange" : "CurrentState", stillValid, ReusableGenerations(state));
            if (externalChange && !string.IsNullOrEmpty(state.Baseline) && previous is not null)
            {
                var currentPaths = entries.Select(f => f.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var deletedAny = previous.Files.Any(path => !currentPaths.Contains(path));
                // Deletions keep the pre-change snapshot for recovery. Pure additions keep the
                // newly added icon in Latest so it can be recovered if immediately removed.
                state.Latest = deletedAny ? state.Baseline : generation;
            }
            if (string.IsNullOrEmpty(state.Latest)) state.Latest = generation;
            state.Baseline = generation;
            Commit(state);
        }
    }

    private void UpdateAfterChange(IEnumerable<IconBackupFile> files, string configJson, Func<bool>? stillValid)
    {
        lock (_gate)
        {
            var entries = ValidateFiles(files);
            var state = ReadState();
            var generation = Capture(entries, configJson, "CurrentState", stillValid, ReusableGenerations(state));
            if (string.IsNullOrEmpty(state.Latest)) state.Latest = generation;
            state.Baseline = generation;
            Commit(state);
        }
    }

    private static IconBackupFile[] ValidateFiles(IEnumerable<IconBackupFile> files)
    {
        var result = files.ToArray();
        foreach (var file in result)
        {
            if (!IconSyncMath.IsValidDesktopKey(file.DesktopKey) || !IconSyncMath.IsSafeIconFileName(file.Name))
                throw new InvalidDataException("Invalid desktop key or icon file name in backup.");
        }
        if (result.Select(f => f.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Length)
            throw new InvalidDataException("Duplicate logical icon path in backup.");
        return result.OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string[] ReusableGenerations(BackupState state)
    {
        var list = new List<string>(2);
        if (!string.IsNullOrEmpty(state.Latest)) list.Add(state.Latest);
        if (!string.IsNullOrEmpty(state.Baseline) && !string.Equals(state.Baseline, state.Latest, StringComparison.OrdinalIgnoreCase))
        {
            list.Add(state.Baseline);
        }
        return list.ToArray();
    }

    private string Capture(IEnumerable<IconBackupFile> files, string configJson, string reason, Func<bool>? stillValid,
        string[]? reusableGenerations = null)
    {
        EnsureSafeBackupDirectories(create: true);
        var entries = ValidateFiles(files);
        var generation = Guid.NewGuid().ToString("N");
        var directory = GenerationPath(generation);
        Directory.CreateDirectory(directory);
        var reuseRoots = (reusableGenerations ?? Array.Empty<string>())
            .Where(g => !string.IsNullOrEmpty(g))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(GenerationPath)
            .Where(Directory.Exists)
            .ToArray();
        try
        {
            foreach (var file in entries)
            {
                // File links are not followed by an elevated backup process.
                // 只用 LinkTarget 判定真正的符号链接，避免把 OneDrive 按需占位文件误判成链接而阻断所有图标操作。
                if (IconFileMover.IsLinkFile(file.SourcePath))
                    throw new IOException($"Cannot back up a linked file: {file.Name}");
                var destination = Path.Combine(directory, file.RelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                // 未变化的文件直接硬链接到已有快照副本：快照从不原地修改，硬链接与复制等价，
                // 但删除/添加一个图标时不再把桌面上可能存在的 GB 级大文件整份复制一遍。
                if (TryHardLinkUnchanged(file.SourcePath, destination, file.RelativePath, reuseRoots))
                {
                    continue;
                }
                // Disallow concurrent writes/deletion while reading this individual file.
                using var source = File.Open(file.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                source.CopyTo(target);
                target.Flush(flushToDisk: true);
                // 快照副本对齐源文件修改时间，下次捕获才能按「长度 + 修改时间」识别内容未变并复用。
                try
                {
                    File.SetLastWriteTimeUtc(destination, File.GetLastWriteTimeUtc(file.SourcePath));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 对齐失败只会让下次捕获退化为普通复制，不影响快照正确性
                }
            }
            AtomicFileStore.WriteAllTextAtomic(Path.Combine(directory, "config.json"), configJson);
            var manifest = new IconChangeBackupManifest { Reason = reason, Files = entries.Select(f => f.RelativePath).ToList() };
            AtomicFileStore.WriteAllTextAtomic(Path.Combine(directory, "manifest.json"), JsonSerializer.Serialize(manifest, JsonOptions));
            if (stillValid is not null && !stillValid()) throw new IOException("Desktop changed during backup. Retry the operation.");
            return generation;
        }
        catch
        {
            TryDeleteGeneration(generation);
            throw;
        }
    }

    /// <summary>
    /// 若已有快照里存在同一逻辑路径、长度与修改时间完全一致的副本，则硬链接到新代快照目录（同卷瞬时完成、不占额外空间）。
    /// 卷不支持硬链接（FAT/exFAT）或候选不匹配时返回 false，调用方回退为普通复制。
    /// </summary>
    private static bool TryHardLinkUnchanged(string sourcePath, string destination, string relativePath, string[] reuseRoots)
    {
        if (reuseRoots.Length == 0)
        {
            return false;
        }
        try
        {
            var sourceInfo = new FileInfo(sourcePath);
            if (!sourceInfo.Exists)
            {
                return false;
            }
            var length = sourceInfo.Length;
            var ticks = sourceInfo.LastWriteTimeUtc.Ticks;
            foreach (var root in reuseRoots)
            {
                var candidate = Path.Combine(root, relativePath);
                var candidateInfo = new FileInfo(candidate);
                if (!candidateInfo.Exists || candidateInfo.Length != length || candidateInfo.LastWriteTimeUtc.Ticks != ticks)
                {
                    continue;
                }
                return CreateHardLinkW(destination, candidate, IntPtr.Zero);
            }
        }
        catch
        {
            // 硬链接失败按未命中处理，回退普通复制
        }
        return false;
    }

    private BackupState ReadState()
    {
        EnsureSafeBackupDirectories(create: false);
        var path = Path.Combine(_root, "state.json");
        if (!File.Exists(path)) return new BackupState();
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Automatic backup state cannot be a linked file.");
        string text;
        try
        {
            text = ReadStateFileWithRetry(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 瞬时占用（杀毒/索引器/备份软件）重试后仍读不到：抛出而不是当成空状态，
            // 否则 Capture+Commit 会覆盖 state.json 并清理掉仍然有效的旧快照。
            throw new IOException($"无法读取自动备份状态：{ex.Message}", ex);
        }
        BackupState? state;
        try
        {
            state = JsonSerializer.Deserialize<BackupState>(text);
        }
        catch (JsonException ex)
        {
            // state.json 被手工编辑坏或磁盘异常截断时先备份原文件，再按空状态自愈：
            // 否则 ReadState 抛异常会让所有后续添加/删除/撤销操作因“备份失败”被永久取消。
            var backup = AtomicFileStore.BackupCorruptFile(path);
            if (backup is not null)
            {
                // 已保留损坏原件后移除坏状态文件：避免每次读取都重复生成 .corrupt 备份
                try { if (File.Exists(path)) IconFileMover.DeleteFileForce(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            AppLogger.Warn(backup is null
                ? $"自动备份状态文件损坏，按空状态自愈：{ex.Message}"
                : $"自动备份状态文件损坏，已备份至 {Path.GetFileName(backup)} 并按空状态自愈：{ex.Message}");
            state = null;
        }
        if (state is null) return new BackupState();
        // 快照目录被用户清理或损坏时同样丢弃无效引用；下一次 Capture + Commit 会写入新的有效状态。
        if (!string.IsNullOrEmpty(state.Latest) && !IsValidGeneration(state.Latest)) state.Latest = string.Empty;
        if (!string.IsNullOrEmpty(state.Baseline) && !IsValidGeneration(state.Baseline)) state.Baseline = string.Empty;
        return state;
    }

    private static string ReadStateFileWithRetry(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return File.ReadAllText(path);
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 2)
            {
                Thread.Sleep(30);
            }
        }
    }

    private bool IsValidGeneration(string generation)
    {
        try
        {
            return Guid.TryParseExact(generation, "N", out _) &&
                   TryReadManifest(GenerationPath(generation)) is not null;
        }
        catch
        {
            return false;
        }
    }

    private static IconChangeBackupManifest? TryReadManifest(string path)
    {
        try
        {
            var manifestPath = Path.Combine(path, "manifest.json");
            if (!File.Exists(manifestPath) || IconFileMover.IsLinkFile(manifestPath)) return null;
            var manifest = JsonSerializer.Deserialize<IconChangeBackupManifest>(File.ReadAllText(manifestPath));
            if (manifest is null) return null;
            manifest.Files ??= new List<string>();
            return manifest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                   or InvalidDataException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private string GenerationPath(string generation)
    {
        if (!Guid.TryParseExact(generation, "N", out _)) throw new InvalidDataException("Invalid backup generation.");
        return Path.Combine(_root, "Snapshots", generation);
    }

    private void Commit(BackupState state)
    {
        EnsureSafeBackupDirectories(create: true);
        // Atomic replacement leaves the previous state usable if the commit fails.
        AtomicFileStore.WriteAllTextAtomic(Path.Combine(_root, "state.json"), JsonSerializer.Serialize(state, JsonOptions));
        try
        {
            foreach (var path in Directory.GetDirectories(Path.Combine(_root, "Snapshots")))
            {
                var id = Path.GetFileName(path);
                if (id != state.Latest && id != state.Baseline && Guid.TryParseExact(id, "N", out _)) TryDeleteGeneration(id);
            }
        }
        catch (IOException) { /* Retry pruning on the next successful backup. */ }
        catch (UnauthorizedAccessException) { /* Keep the committed backup. */ }
    }

    private void EnsureSafeBackupDirectories(bool create)
    {
        var snapshots = Path.Combine(_root, "Snapshots");
        // 必须先校验再建目录：如果上级 Backups 被替换成目录联接，先 CreateDirectory
        // 会在链接目标（目录外）里创建出 IconChanges/Snapshots 目录后才抛异常。
        if (!IconFileMover.IsPathChainFreeOfLinks(_root))
            throw new InvalidDataException("Automatic backup root cannot be a linked directory.");
        if (create)
        {
            Directory.CreateDirectory(_root);
            Directory.CreateDirectory(snapshots);
        }
        if (Directory.Exists(snapshots) && !IconFileMover.IsPathChainFreeOfLinks(snapshots))
            throw new InvalidDataException("Automatic backup snapshot folder cannot be a linked directory.");
    }

    private void TryDeleteGeneration(string generation)
    {
        try
        {
            var path = GenerationPath(generation);
            if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                Directory.Delete(path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
