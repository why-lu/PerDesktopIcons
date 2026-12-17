using PerDesktopIcons.Services;
using Xunit;

namespace PerDesktopIcons.Tests;

public sealed class IconChangeBackupServiceTests
{
    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pdi-icon-change-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void BeforeChange_CapturesFilesAndConfig_AndKeepsOnlyLatestAndBaseline()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source.lnk");
            File.WriteAllText(source, "before");
            var key = Guid.NewGuid().ToString("N");
            var file = new IconBackupFile(key, false, "App.lnk", source);
            var service = new IconChangeBackupService(Path.Combine(root, "backups"));

            service.BeforeChange(new[] { file }, "{\"version\":1}", "RemoveIcon");
            var first = service.LatestSnapshotDirectory!;
            Assert.Equal("before", File.ReadAllText(Path.Combine(first, file.RelativePath)));
            Assert.Equal("{\"version\":1}", File.ReadAllText(Path.Combine(first, "config.json")));

            File.WriteAllText(source, "after");
            service.AfterChange(new[] { file }, "{\"version\":2}");
            Assert.Equal(first, service.LatestSnapshotDirectory);
            Assert.Equal("before", File.ReadAllText(Path.Combine(service.LatestSnapshotDirectory!, file.RelativePath)));

            service.BeforeChange(new[] { file }, "{\"version\":2}", "RemoveIcon");
            Assert.Equal("after", File.ReadAllText(Path.Combine(service.LatestSnapshotDirectory!, file.RelativePath)));
            Assert.Single(Directory.GetDirectories(Path.Combine(root, "backups", "Snapshots")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ObserveChanges_DeletionKeepsPreviousBaselineForRecovery()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source.lnk");
            File.WriteAllText(source, "recover-me");
            var file = new IconBackupFile(Guid.NewGuid().ToString("N"), false, "App.lnk", source);
            var service = new IconChangeBackupService(Path.Combine(root, "backups"));
            service.ObserveChanges(new[] { file }, "config-v1");
            var beforeDelete = service.LatestSnapshotDirectory!;

            File.Delete(source);
            service.ObserveChanges(Array.Empty<IconBackupFile>(), "config-v2");

            Assert.Equal(beforeDelete, service.LatestSnapshotDirectory);
            Assert.Equal("recover-me", File.ReadAllText(Path.Combine(beforeDelete, file.RelativePath)));
            Assert.Single(service.GetLatestManifest()!.Files);
            Assert.Contains(file.RelativePath, service.GetLatestManifest()!.Files);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void AfterChange_RefreshesBaselineWhenMembershipIsUnchanged()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source.lnk");
            File.WriteAllText(source, "version-one");
            var file = new IconBackupFile(Guid.NewGuid().ToString("N"), false, "App.lnk", source);
            var service = new IconChangeBackupService(Path.Combine(root, "backups"));
            service.ObserveChanges(new[] { file }, "config-v1");

            File.WriteAllText(source, "version-two");
            service.AfterChange(new[] { file }, "config-v2");
            File.Delete(source);
            service.ObserveChanges(Array.Empty<IconBackupFile>(), "config-v3");

            Assert.Equal("version-two", File.ReadAllText(Path.Combine(service.LatestSnapshotDirectory!, file.RelativePath)));
            Assert.Equal("config-v2", File.ReadAllText(Path.Combine(service.LatestSnapshotDirectory!, "config.json")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ObserveChanges_AdditionKeepsAddedIconInLatestSnapshot()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source.lnk");
            var file = new IconBackupFile(Guid.NewGuid().ToString("N"), true, "New.lnk", source);
            var service = new IconChangeBackupService(Path.Combine(root, "backups"));
            service.ObserveChanges(Array.Empty<IconBackupFile>(), "{}");
            File.WriteAllText(source, "added");

            service.ObserveChanges(new[] { file }, "{}");

            Assert.Equal("added", File.ReadAllText(Path.Combine(service.LatestSnapshotDirectory!, file.RelativePath)));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void FailedCapture_DoesNotReplaceLatestSnapshot()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source.lnk");
            File.WriteAllText(source, "good");
            var file = new IconBackupFile(Guid.NewGuid().ToString("N"), false, "App.lnk", source);
            var service = new IconChangeBackupService(Path.Combine(root, "backups"));
            service.BeforeChange(new[] { file }, "{}", "AddIcon");
            var latest = service.LatestSnapshotDirectory;

            Assert.ThrowsAny<IOException>(() => service.BeforeChange(new[] { file with { SourcePath = Path.Combine(root, "missing") } }, "{}", "RemoveIcon"));

            Assert.Equal(latest, service.LatestSnapshotDirectory);
            Assert.Equal("good", File.ReadAllText(Path.Combine(latest!, file.RelativePath)));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void BeforeChange_RejectsInvalidationWithoutChangingLatest()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source.lnk");
            File.WriteAllText(source, "good");
            var file = new IconBackupFile(Guid.NewGuid().ToString("N"), false, "App.lnk", source);
            var service = new IconChangeBackupService(Path.Combine(root, "backups"));
            service.BeforeChange(new[] { file }, "{}", "AddIcon");
            var latest = service.LatestSnapshotDirectory;

            Assert.ThrowsAny<IOException>(() => service.BeforeChange(new[] { file }, "{}", "RemoveIcon", () => false));

            Assert.Equal(latest, service.LatestSnapshotDirectory);
        }
        finally { Directory.Delete(root, true); }
    }
}
