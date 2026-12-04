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
}
