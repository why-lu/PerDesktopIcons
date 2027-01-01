using System.Text.Json;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>单次桌面原始备份的元数据清单。</summary>
public sealed class DesktopBackupManifest
{
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string Kind { get; set; } = "Initial";
    public string UserDesktop { get; set; } = string.Empty;
    public string PublicDesktop { get; set; } = string.Empty;
    public int CopiedCount { get; set; }
    public List<string> SkippedLargeFiles { get; set; } = new();
    public List<string> FailedFiles { get; set; } = new();
    public long MaxFileSizeBytes { get; set; }
}

/// <summary>
/// 首次运行自动备份与手动桌面快照备份服务：
/// 在程序第一次接管桌面图标前，将用户桌面与公共桌面的原始文件原样冷备份到 `PerDesktopIcons\Backups\Initial`，
/// 按单文件大小上限（默认 50 MB）跳过超大文件避免阻塞启动，并在 manifest.json 中完整记录明细。
/// </summary>
public static class InitialBackupService
{
    public const string ManifestFileName = "manifest.json";
    public const string InitialFolderName = "Initial";
    public const long DefaultMaxFileSizeBytes = 50L * 1024 * 1024; // 50 MB

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// 若 `Backups\Initial\manifest.json` 尚不存在，则创建一次性的首次运行原始桌面冷备份；
    /// 已存在时直接返回 null，绝不覆盖原始备份。
    /// </summary>
    public static DesktopBackupManifest? EnsureInitialBackup(
        string userDesktop,
        string publicDesktop,
        string backupsRoot,
        long maxFileSizeBytes = DefaultMaxFileSizeBytes)
    {
        var initialDir = Path.Combine(backupsRoot, InitialFolderName);
        if (File.Exists(Path.Combine(initialDir, ManifestFileName)))
        {
            return null;
        }
        return CreateSnapshot(userDesktop, publicDesktop, initialDir, maxFileSizeBytes, kind: "Initial");
    }

    /// <summary>
    /// 创建带时间戳的手动桌面备份快照（`Backups\Manual-yyyyMMdd-HHmmss[-N]`）。
    /// 同一秒内重复创建时追加序号，避免第二次备份静默覆盖第一次的快照。
    /// </summary>
    public static DesktopBackupManifest CreateManualBackup(
        string userDesktop,
        string publicDesktop,
        string backupsRoot,
        long maxFileSizeBytes = DefaultMaxFileSizeBytes)
    {
        var baseName = $"Manual-{DateTime.Now:yyyyMMdd-HHmmss}";
        var targetDir = Path.Combine(backupsRoot, baseName);
        // 秒级时间戳不足以区分同一秒内的两次备份：CreateSnapshot 用 overwrite:true 复制，
        // 直接复用目录会让后一次备份覆盖前一次的 manifest 与文件。已存在则追加 -2、-3…
        var suffix = 2;
        while (Directory.Exists(targetDir) || File.Exists(Path.Combine(targetDir, ManifestFileName)))
        {
            targetDir = Path.Combine(backupsRoot, $"{baseName}-{suffix++}");
        }
        return CreateSnapshot(userDesktop, publicDesktop, targetDir, maxFileSizeBytes, kind: "Manual");
    }

    /// <summary>将用户桌面与公共桌面的顶层文件备份至目标目录，并原子写入 manifest.json。</summary>
    public static DesktopBackupManifest CreateSnapshot(
        string userDesktop,
        string publicDesktop,
        string targetDir,
        long maxFileSizeBytes = DefaultMaxFileSizeBytes,
        string kind = "Initial")
    {
        // 备份由高权限进程写入：目标目录（或它的上级）若是目录链接，文件会被写到目录外
        if (!IconFileMover.IsPathChainFreeOfLinks(targetDir))
        {
            throw new InvalidOperationException("备份目标目录含目录链接，已拒绝写入。");
        }
        Directory.CreateDirectory(targetDir);
        var manifest = new DesktopBackupManifest
        {
            CreatedAtUtc = DateTime.UtcNow,
            Kind = kind,
            UserDesktop = userDesktop,
            PublicDesktop = publicDesktop,
            MaxFileSizeBytes = maxFileSizeBytes,
        };

        CopyDesktopFiles(userDesktop, Path.Combine(targetDir, "User"), "User", maxFileSizeBytes, manifest);
        CopyDesktopFiles(publicDesktop, Path.Combine(targetDir, "Public"), "Public", maxFileSizeBytes, manifest);

        var manifestPath = Path.Combine(targetDir, ManifestFileName);
        var json = JsonSerializer.Serialize(manifest, JsonOptions);
        AtomicFileStore.WriteAllTextAtomic(manifestPath, json);
        return manifest;
    }

    public static DesktopBackupManifest? TryReadManifest(string snapshotDir)
    {
        try
        {
            // 快照目录或其上级目录被替换成目录联接时拒绝读取，避免经链接读取目录外清单
            if (!IconFileMover.IsPathChainFreeOfLinks(snapshotDir))
            {
                return null;
            }
            var path = Path.Combine(snapshotDir, ManifestFileName);
            if (!File.Exists(path) || IconFileMover.IsLinkFile(path))
            {
                return null;
            }
            var json = File.ReadAllText(path);
            var manifest = JsonSerializer.Deserialize<DesktopBackupManifest>(json, JsonOptions);
            if (manifest is null)
            {
                return null;
            }
            // 旧版/手工编辑的清单可能显式写了 null 字符串或列表，补齐默认值避免设置页统计时 NullReferenceException
            manifest.Kind ??= "Initial";
            manifest.UserDesktop ??= string.Empty;
            manifest.PublicDesktop ??= string.Empty;
            manifest.SkippedLargeFiles ??= new List<string>();
            manifest.FailedFiles ??= new List<string>();
            return manifest;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>扫描 Backups 根目录，返回最近一次备份清单与总备份份数，供设置页展示。</summary>
    public static (DesktopBackupManifest? Latest, int SnapshotCount) GetBackupSummary(string backupsRoot)
    {
        try
        {
            if (!Directory.Exists(backupsRoot))
            {
                return (null, 0);
            }
            // Backups 根目录下除桌面快照（Initial / Manual-*）外还可能有 IconChanges 等子目录，
            // 只统计桌面备份目录，避免其他功能的数据被误计入备份份数或成为“最新备份”。
            var manifests = Directory.GetDirectories(backupsRoot)
                .Where(IsDesktopBackupDirectory)
                .Select(TryReadManifest)
                .Where(m => m is not null)
                .Cast<DesktopBackupManifest>()
                .OrderByDescending(m => m.CreatedAtUtc)
                .ToList();
            return (manifests.FirstOrDefault(), manifests.Count);
        }
        catch
        {
            return (null, 0);
        }
    }

    private static bool IsDesktopBackupDirectory(string directory)
    {
        var name = Path.GetFileName(directory);
        return string.Equals(name, InitialFolderName, StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Manual-", StringComparison.OrdinalIgnoreCase);
    }

    private static void CopyDesktopFiles(
        string sourceDesktop,
        string destFolder,
        string label,
        long maxFileSizeBytes,
        DesktopBackupManifest manifest)
    {
        if (string.IsNullOrWhiteSpace(sourceDesktop) || !Directory.Exists(sourceDesktop))
        {
            return;
        }

        string[] files;
        try
        {
            files = Directory.GetFiles(sourceDesktop);
        }
        catch (Exception ex)
        {
            manifest.FailedFiles.Add($"{label}: {ex.Message}");
            return;
        }

        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            if (string.IsNullOrEmpty(name) || IconSyncMath.IsIgnoredDesktopFile(name))
            {
                continue;
            }
            try
            {
                // 不跟随符号链接复制目标内容：管理员进程的自动冷备份不能成为读取目录外文件的通道
                //（OneDrive 按需占位文件的 LinkTarget 为 null，仍按普通文件备份）。
                if (IconFileMover.IsLinkFile(file))
                {
                    manifest.FailedFiles.Add($"{label}/{name}: symbolic link skipped");
                    continue;
                }
                var info = new FileInfo(file);
                if (maxFileSizeBytes > 0 && info.Length > maxFileSizeBytes)
                {
                    manifest.SkippedLargeFiles.Add($"{label}/{name}");
                    continue;
                }
                Directory.CreateDirectory(destFolder);
                File.Copy(file, Path.Combine(destFolder, name), overwrite: true);
                manifest.CopiedCount++;
            }
            catch (Exception ex)
            {
                manifest.FailedFiles.Add($"{label}/{name}: {ex.Message}");
            }
        }
    }
}
