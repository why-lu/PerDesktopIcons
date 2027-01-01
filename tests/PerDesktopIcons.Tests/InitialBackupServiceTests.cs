using PerDesktopIcons.Services;
using Xunit;

namespace PerDesktopIcons.Tests;

public sealed class InitialBackupServiceTests
{
    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pdi-backup-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void CreateSnapshot_CopiesUserAndPublicFilesAndWritesManifest()
    {
        var root = CreateTempDir();
        try
        {
            var userDesktop = Path.Combine(root, "UserDesktop");
            var publicDesktop = Path.Combine(root, "PublicDesktop");
            var targetDir = Path.Combine(root, "Backups", "Initial");
            Directory.CreateDirectory(userDesktop);
            Directory.CreateDirectory(publicDesktop);

            File.WriteAllText(Path.Combine(userDesktop, "App.lnk"), "lnk-data");
            File.WriteAllText(Path.Combine(userDesktop, "Notes.txt"), "hello");
            File.WriteAllText(Path.Combine(publicDesktop, "Browser.lnk"), "pub-lnk");

            var result = InitialBackupService.CreateSnapshot(userDesktop, publicDesktop, targetDir);

            Assert.Equal(3, result.CopiedCount);
            Assert.Empty(result.SkippedLargeFiles);
            Assert.Empty(result.FailedFiles);
            Assert.True(File.Exists(Path.Combine(targetDir, "User", "App.lnk")));
            Assert.True(File.Exists(Path.Combine(targetDir, "User", "Notes.txt")));
            Assert.True(File.Exists(Path.Combine(targetDir, "Public", "Browser.lnk")));
            Assert.True(File.Exists(Path.Combine(targetDir, InitialBackupService.ManifestFileName)));

            var loaded = InitialBackupService.TryReadManifest(targetDir);
            Assert.NotNull(loaded);
            Assert.Equal(3, loaded!.CopiedCount);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CreateSnapshot_SkipsIgnoredTempFilesAndFilesExceedingSizeLimit()
    {
        var root = CreateTempDir();
        try
        {
            var userDesktop = Path.Combine(root, "UserDesktop");
            var publicDesktop = Path.Combine(root, "PublicDesktop");
            var targetDir = Path.Combine(root, "Backups", "Initial");
            Directory.CreateDirectory(userDesktop);
            Directory.CreateDirectory(publicDesktop);

            File.WriteAllText(Path.Combine(userDesktop, "small.lnk"), "ok");
            File.WriteAllText(Path.Combine(userDesktop, "desktop.ini"), "ignored");
            File.WriteAllText(Path.Combine(userDesktop, "movie.crdownload"), "temp");
            File.WriteAllBytes(Path.Combine(userDesktop, "huge.bin"), new byte[1024]);

            var result = InitialBackupService.CreateSnapshot(
                userDesktop, publicDesktop, targetDir, maxFileSizeBytes: 512);

            Assert.Equal(1, result.CopiedCount);
            Assert.Contains("User/huge.bin", result.SkippedLargeFiles);
            Assert.True(File.Exists(Path.Combine(targetDir, "User", "small.lnk")));
            Assert.False(File.Exists(Path.Combine(targetDir, "User", "desktop.ini")));
            Assert.False(File.Exists(Path.Combine(targetDir, "User", "movie.crdownload")));
            Assert.False(File.Exists(Path.Combine(targetDir, "User", "huge.bin")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void EnsureInitialBackup_RunsOnlyOnceWhenManifestAlreadyExists()
    {
        var root = CreateTempDir();
        try
        {
            var userDesktop = Path.Combine(root, "UserDesktop");
            var publicDesktop = Path.Combine(root, "PublicDesktop");
            var backupsRoot = Path.Combine(root, "Backups");
            Directory.CreateDirectory(userDesktop);
            Directory.CreateDirectory(publicDesktop);

            File.WriteAllText(Path.Combine(userDesktop, "First.lnk"), "v1");
            var first = InitialBackupService.EnsureInitialBackup(userDesktop, publicDesktop, backupsRoot);
            Assert.NotNull(first);
            Assert.Equal(1, first!.CopiedCount);

            // Second run adds another file on desktop -> must NOT overwrite initial snapshot
            File.WriteAllText(Path.Combine(userDesktop, "Later.lnk"), "v2");
            var second = InitialBackupService.EnsureInitialBackup(userDesktop, publicDesktop, backupsRoot);
            Assert.Null(second);
            Assert.False(File.Exists(Path.Combine(backupsRoot, "Initial", "User", "Later.lnk")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CreateManualBackup_TwiceInSameSecond_DoesNotOverwriteFirstSnapshot()
    {
        // 回归：目录名只用秒级时间戳，同一秒内第二次备份会复用同一目录，
        // CreateSnapshot 以 overwrite:true 复制，导致第一次快照被静默覆盖。
        var root = CreateTempDir();
        try
        {
            var userDesktop = Path.Combine(root, "UserDesktop");
            var publicDesktop = Path.Combine(root, "PublicDesktop");
            var backupsRoot = Path.Combine(root, "Backups");
            Directory.CreateDirectory(userDesktop);
            Directory.CreateDirectory(publicDesktop);

            File.WriteAllText(Path.Combine(userDesktop, "First.lnk"), "v1");
            var first = InitialBackupService.CreateManualBackup(userDesktop, publicDesktop, backupsRoot);
            Assert.Equal(1, first.CopiedCount);

            File.WriteAllText(Path.Combine(userDesktop, "Second.lnk"), "v2");
            var second = InitialBackupService.CreateManualBackup(userDesktop, publicDesktop, backupsRoot);
            Assert.Equal(2, second.CopiedCount);

            // 两次快照必须落在不同目录，且第一次的快照内容未被第二次覆盖
            var dirs = Directory.GetDirectories(backupsRoot);
            Assert.Equal(2, dirs.Length);
            Assert.Contains(dirs, d => File.Exists(Path.Combine(d, "User", "First.lnk"))
                                       && !File.Exists(Path.Combine(d, "User", "Second.lnk")));
            Assert.Contains(dirs, d => File.Exists(Path.Combine(d, "User", "First.lnk"))
                                       && File.Exists(Path.Combine(d, "User", "Second.lnk")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CreateSnapshot_HandlesMissingPublicDirectoryGracefully()
    {
        var root = CreateTempDir();
        try
        {
            var userDesktop = Path.Combine(root, "UserDesktop");
            var missingPublic = Path.Combine(root, "DoesNotExist");
            var targetDir = Path.Combine(root, "Backups", "Manual");
            Directory.CreateDirectory(userDesktop);
            File.WriteAllText(Path.Combine(userDesktop, "OnlyUser.lnk"), "ok");

            var result = InitialBackupService.CreateSnapshot(userDesktop, missingPublic, targetDir);

            Assert.Equal(1, result.CopiedCount);
            Assert.Empty(result.FailedFiles);
            Assert.True(File.Exists(Path.Combine(targetDir, "User", "OnlyUser.lnk")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void TryReadManifest_NormalizesNullLists()
    {
        var root = CreateTempDir();
        try
        {
            var dir = Path.Combine(root, "Manual-null");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, InitialBackupService.ManifestFileName),
                "{\"CreatedAtUtc\":\"2026-01-01T00:00:00Z\",\"Kind\":null,\"CopiedCount\":1,\"SkippedLargeFiles\":null,\"FailedFiles\":null}");

            var manifest = InitialBackupService.TryReadManifest(dir);

            Assert.NotNull(manifest);
            Assert.Equal("Initial", manifest!.Kind);
            Assert.NotNull(manifest.SkippedLargeFiles);
            Assert.NotNull(manifest.FailedFiles);
            var (latest, count) = InitialBackupService.GetBackupSummary(root);
            Assert.Equal(1, count);
            Assert.Equal(1, latest!.CopiedCount);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void GetBackupSummary_IgnoresNonDesktopBackupDirectories()
    {
        var root = CreateTempDir();
        try
        {
            var manual = Path.Combine(root, "Manual-20260101-000000");
            Directory.CreateDirectory(manual);
            File.WriteAllText(Path.Combine(manual, InitialBackupService.ManifestFileName),
                "{\"CreatedAtUtc\":\"2026-01-01T00:00:00Z\",\"Kind\":\"Manual\",\"CopiedCount\":2}");

            // Backups\IconChanges 若残留下同名 manifest.json，也不能被当成桌面备份或“最新备份”
            var changes = Path.Combine(root, "IconChanges");
            Directory.CreateDirectory(changes);
            File.WriteAllText(Path.Combine(changes, InitialBackupService.ManifestFileName),
                "{\"CreatedAtUtc\":\"2030-01-01T00:00:00Z\",\"Snapshots\":1}");

            var (latest, count) = InitialBackupService.GetBackupSummary(root);

            Assert.Equal(1, count);
            Assert.NotNull(latest);
            Assert.Equal("Manual", latest!.Kind);
            Assert.Equal(2, latest.CopiedCount);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void GetBackupSummary_IgnoresSnapshotDirectoryBehindJunction()
    {
        var root = CreateTempDir();
        var link = Path.Combine(root, "Manual-linked");
        var createdLink = false;
        try
        {
            var outside = Path.Combine(root, "Outside");
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, InitialBackupService.ManifestFileName),
                "{\"CreatedAtUtc\":\"2030-01-01T00:00:00Z\",\"Kind\":\"Manual\",\"CopiedCount\":9}");
            if (!TestJunctions.TryCreate(link, outside)) return;
            createdLink = true;

            var (latest, count) = InitialBackupService.GetBackupSummary(root);

            Assert.Null(latest);
            Assert.Equal(0, count);
        }
        finally
        {
            if (createdLink) TestJunctions.Remove(link);
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void CreateSnapshot_RejectsTargetBehindJunction()
    {
        var root = CreateTempDir();
        var link = Path.Combine(root, "LinkedBackups");
        var outside = Path.Combine(root, "Outside");
        var createdLink = false;
        try
        {
            var userDesktop = Path.Combine(root, "UserDesktop");
            Directory.CreateDirectory(userDesktop);
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(userDesktop, "App.lnk"), "lnk");
            if (!TestJunctions.TryCreate(link, outside)) return;
            createdLink = true;
            var targetDir = Path.Combine(link, "Manual-1");

            Assert.Throws<InvalidOperationException>(() =>
                InitialBackupService.CreateSnapshot(userDesktop, Path.Combine(root, "NoPublic"), targetDir));
            Assert.Empty(Directory.GetFiles(outside, "*", SearchOption.AllDirectories));
        }
        finally
        {
            if (createdLink) TestJunctions.Remove(link);
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
