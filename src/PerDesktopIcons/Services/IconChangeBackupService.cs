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
            return path is null ? null : ReadManifest(path);
        }
    }

    /// <summary>Must succeed before an in-app operation is allowed to change files.</summary>
    public void BeforeChange(IEnumerable<IconBackupFile> files, string configJson, string reason, Func<bool>? stillValid = null)
    {
        lock (_gate)
        {
            var state = ReadState();
            var generation = Capture(files, configJson, reason, stillValid);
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
                previous = ReadManifest(GenerationPath(state.Baseline));
                if (previous.Files.SequenceEqual(entries.Select(f => f.RelativePath), StringComparer.OrdinalIgnoreCase)) return;
            }
            var generation = Capture(entries, configJson, externalChange ? "ExplorerChange" : "CurrentState", stillValid);
            if (externalChange && !string.IsNullOrEmpty(state.Baseline))
            {
                var currentPaths = entries.Select(f => f.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var deletedAny = previous!.Files.Any(path => !currentPaths.Contains(path));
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
            var generation = Capture(entries, configJson, "CurrentState", stillValid);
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

    private string Capture(IEnumerable<IconBackupFile> files, string configJson, string reason, Func<bool>? stillValid)
    {
        EnsureSafeBackupDirectories(create: true);
        var entries = ValidateFiles(files);
        var generation = Guid.NewGuid().ToString("N");
        var directory = GenerationPath(generation);
        Directory.CreateDirectory(directory);
        try
        {
            foreach (var file in entries)
            {
                // File links are not followed by an elevated backup process.
                if ((File.GetAttributes(file.SourcePath) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Cannot back up a linked file: {file.Name}");
                var destination = Path.Combine(directory, file.RelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                // Disallow concurrent writes/deletion while reading this individual file.
                using var source = File.Open(file.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                source.CopyTo(target);
                target.Flush(flushToDisk: true);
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

    private BackupState ReadState()
    {
        EnsureSafeBackupDirectories(create: false);
        var path = Path.Combine(_root, "state.json");
        if (!File.Exists(path)) return new BackupState();
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Automatic backup state cannot be a linked file.");
        var state = JsonSerializer.Deserialize<BackupState>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Invalid automatic backup state.");
        foreach (var id in new[] { state.Latest, state.Baseline }.Where(id => !string.IsNullOrEmpty(id)))
        {
            var directory = GenerationPath(id);
            if (!File.Exists(Path.Combine(directory, "manifest.json")))
                throw new InvalidDataException("Automatic backup snapshot is missing its manifest.");
        }
        return state;
    }

    private static IconChangeBackupManifest ReadManifest(string path)
    {
        var manifest = JsonSerializer.Deserialize<IconChangeBackupManifest>(File.ReadAllText(Path.Combine(path, "manifest.json")))
            ?? throw new InvalidDataException("Invalid automatic backup manifest.");
        manifest.Files ??= new List<string>();
        return manifest;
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
        if (create)
        {
            Directory.CreateDirectory(_root);
            Directory.CreateDirectory(snapshots);
        }
        if (Directory.Exists(_root) && (File.GetAttributes(_root) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Automatic backup root cannot be a linked directory.");
        if (Directory.Exists(snapshots) && (File.GetAttributes(snapshots) & FileAttributes.ReparsePoint) != 0)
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
