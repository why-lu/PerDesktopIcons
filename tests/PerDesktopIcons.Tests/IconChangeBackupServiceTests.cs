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
    public void CorruptStateJson_SelfHealsAndAllowsNewCapture()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source.lnk");
            File.WriteAllText(source, "recovered");
            var backupRoot = Path.Combine(root, "backups");
            Directory.CreateDirectory(backupRoot);
            File.WriteAllText(Path.Combine(backupRoot, "state.json"), "{ not valid json");

            var file = new IconBackupFile(Guid.NewGuid().ToString("N"), false, "App.lnk", source);
            var service = new IconChangeBackupService(backupRoot);
            service.BeforeChange(new[] { file }, "{}", "AddIcon");

            var latest = service.LatestSnapshotDirectory;
            Assert.NotNull(latest);
            Assert.Equal("recovered", File.ReadAllText(Path.Combine(latest!, file.RelativePath)));
            Assert.NotNull(service.GetLatestManifest());

            // 损坏的 state.json 被替换前先保留 .corrupt 备份
            var backup = Assert.Single(Directory.GetFiles(backupRoot, "state.json.corrupt.*"));
            Assert.Equal("{ not valid json", File.ReadAllText(backup));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void MissingReferencedSnapshot_SelfHealsAndAllowsNewCapture()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source.lnk");
            File.WriteAllText(source, "fresh");
            var backupRoot = Path.Combine(root, "backups");
            Directory.CreateDirectory(Path.Combine(backupRoot, "Snapshots"));
            var missingId = Guid.NewGuid().ToString("N");
            File.WriteAllText(Path.Combine(backupRoot, "state.json"),
                $"{{\"Latest\":\"{missingId}\",\"Baseline\":\"{missingId}\"}}");

            var file = new IconBackupFile(Guid.NewGuid().ToString("N"), false, "App.lnk", source);
            var service = new IconChangeBackupService(backupRoot);
            Assert.Null(service.LatestSnapshotDirectory);
            Assert.Null(service.GetLatestManifest());

            // 引用不存在的快照时不能抛异常卡死后续所有图标操作，应重新建立有效快照
            service.BeforeChange(new[] { file }, "{}", "RemoveIcon");
            var latest = service.LatestSnapshotDirectory;
            Assert.NotNull(latest);
            Assert.Equal("fresh", File.ReadAllText(Path.Combine(latest!, file.RelativePath)));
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

    [Fact]
    public void BeforeChange_RejectsBackupRootBehindJunction()
    {
        var root = CreateTempDir();
        var link = Path.Combine(root, "Linked");
        var outside = Path.Combine(root, "Outside");
        var created = false;
        try
        {
            var source = Path.Combine(root, "source.lnk");
            File.WriteAllText(source, "data");
            Directory.CreateDirectory(outside);
            if (!TestJunctions.TryCreate(link, outside)) return;
            created = true;
            var service = new IconChangeBackupService(Path.Combine(link, "backups"));
            var file = new IconBackupFile(Guid.NewGuid().ToString("N"), false, "App.lnk", source);

            Assert.Throws<InvalidDataException>(() => service.BeforeChange(new[] { file }, "{}", "AddIcon"));
            Assert.DoesNotContain(Directory.GetFiles(outside, "*", SearchOption.AllDirectories),
                f => Path.GetFileName(f) == "source.lnk");
            // 校验必须先于建目录：不能在目录联接目标（目录外）里留下 backups/Snapshots 空目录
            Assert.False(Directory.Exists(Path.Combine(outside, "backups")));
        }
        finally
        {
            if (created) TestJunctions.Remove(link);
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void AfterChange_RejectsJunctionWithoutCreatingDirectoriesOutside()
    {
        var root = CreateTempDir();
        var link = Path.Combine(root, "Linked");
        var outside = Path.Combine(root, "Outside");
        var created = false;
        try
        {
            Directory.CreateDirectory(outside);
            if (!TestJunctions.TryCreate(link, outside)) return;
            created = true;
            var service = new IconChangeBackupService(Path.Combine(link, "IconChanges"));

            Assert.Throws<InvalidDataException>(() => service.AfterChange(Array.Empty<IconBackupFile>(), "{}"));

            Assert.False(Directory.Exists(Path.Combine(outside, "IconChanges")));
        }
        finally
        {
            if (created) TestJunctions.Remove(link);
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task BeforeChange_RetriesTransientStateFileLock()
    {
        var root = CreateTempDir();
        try
        {
            var service = new IconChangeBackupService(Path.Combine(root, "IconChanges"));
            service.BeforeChange(Array.Empty<IconBackupFile>(), "{}", "Baseline");
            var statePath = Path.Combine(root, "IconChanges", "state.json");
            Assert.True(File.Exists(statePath));

            // 模拟杀毒/索引器短暂独占 state.json：BeforeChange 应重试读取而不是直接失败
            var lockEntered = new ManualResetEventSlim(false);
            var holdTask = Task.Run(() =>
            {
                using var hold = new FileStream(statePath, FileMode.Open, FileAccess.Read, FileShare.None);
                lockEntered.Set();
                Thread.Sleep(45);
            });
            Assert.True(lockEntered.Wait(TimeSpan.FromSeconds(2)));
            service.BeforeChange(Array.Empty<IconBackupFile>(), "{\"v\":2}", "AddIcon");
            await holdTask;

            var manifest = service.GetLatestManifest();
            Assert.NotNull(manifest);
            Assert.Equal("AddIcon", manifest!.Reason);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void BeforeChange_ReusesUnchangedFilesViaHardLink()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source.lnk");
            File.WriteAllText(source, "v1");
            var file = new IconBackupFile(Guid.NewGuid().ToString("N"), false, "App.lnk", source);
            var snapshots = Path.Combine(root, "backups", "Snapshots");
            var service = new IconChangeBackupService(Path.Combine(root, "backups"));

            // 第一次变更前快照成为 Latest；变更后基线刷新为新一代（源文件未变，应硬链接复用 Latest 的副本）
            service.BeforeChange(new[] { file }, "{\"v\":1}", "RemoveIcon");
            var first = service.LatestSnapshotDirectory!;
            service.AfterChange(new[] { file }, "{\"v\":2}");
            var second = Directory.GetDirectories(snapshots).Single(d => !string.Equals(d, first, StringComparison.OrdinalIgnoreCase));

            var firstCopy = Path.Combine(first, file.RelativePath);
            var secondCopy = Path.Combine(second, file.RelativePath);
            Assert.Equal("v1", File.ReadAllText(secondCopy));
            // 两代快照共享同一份硬链接数据：原地改写第一代会同步体现在第二代，证明未重复复制文件内容
            File.WriteAllText(firstCopy, "mutated-in-place");
            Assert.Equal("mutated-in-place", File.ReadAllText(secondCopy));

            // 源文件内容变化后必须重新复制，而不是继续链接旧内容
            File.WriteAllText(source, "v2-new-content");
            service.AfterChange(new[] { file }, "{\"v\":3}");
            var third = Directory.GetDirectories(snapshots).Single(d => !string.Equals(d, first, StringComparison.OrdinalIgnoreCase));
            Assert.Equal("v2-new-content", File.ReadAllText(Path.Combine(third, file.RelativePath)));
            // 旧代 (Baseline) 已被裁剪，Latest 仍保留原快照内容，不受源文件修改影响
            Assert.Equal("mutated-in-place", File.ReadAllText(firstCopy));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
