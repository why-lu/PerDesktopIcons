using PerDesktopIcons.Models;
using PerDesktopIcons.Services;
using Xunit;

namespace PerDesktopIcons.Tests;

/// <summary>
/// 退出同步服务落盘与启动回收测试：验证同步不覆盖桌面已有文件、不删分组副本，
/// 下次启动只回收指纹未变的副本，用户新加或修改过的同名文件绝不被误删。
/// </summary>
public sealed class ExitSyncFileMoverTests : IDisposable
{
    private readonly string _root;
    private readonly string _configDir;
    private readonly string _storeRoot;
    private readonly string _userDesktop;
    private readonly string _publicDesktop;
    private readonly IconFileMover _mover;
    private readonly ExitIconSyncService _service;
    private readonly ExitSyncJournal _journal;

    public ExitSyncFileMoverTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "pdi-exitsync-files-" + Guid.NewGuid().ToString("N"));
        _configDir = Path.Combine(_root, "Config");
        _storeRoot = Path.Combine(_root, "Store");
        _userDesktop = Path.Combine(_root, "UserDesktop");
        _publicDesktop = Path.Combine(_root, "PublicDesktop");
        Directory.CreateDirectory(_configDir);
        Directory.CreateDirectory(_storeRoot);
        Directory.CreateDirectory(_userDesktop);
        Directory.CreateDirectory(_publicDesktop);
        _mover = new IconFileMover(_storeRoot, _userDesktop, _publicDesktop);
        _service = new ExitIconSyncService(_mover, _configDir);
        _journal = new ExitSyncJournal(_configDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private string StoreFile(string key, DesktopSource source, string name, string content)
    {
        var dir = Path.Combine(_storeRoot, key, source == DesktopSource.User ? "User" : "Public");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void SyncOnExit_DoesNotOverwriteExistingDesktopFile_KeepsStoreCopies_AndWritesManifest()
    {
        File.WriteAllText(Path.Combine(_userDesktop, "baseline.lnk"), "baseline");
        StoreFile("key-2", DesktopSource.User, "hidden.lnk", "hidden-b");
        StoreFile("key-2", DesktopSource.Public, "pub.lnk", "hidden-p");

        _service.SyncOnExit("key-1", "key-2");

        Assert.Equal("baseline", File.ReadAllText(Path.Combine(_userDesktop, "baseline.lnk")));
        Assert.Equal("hidden-b", File.ReadAllText(Path.Combine(_userDesktop, "hidden.lnk")));
        Assert.Equal("hidden-p", File.ReadAllText(Path.Combine(_publicDesktop, "pub.lnk")));
        // 分组目录中的原件保留
        Assert.True(File.Exists(Path.Combine(_storeRoot, "key-2", "User", "hidden.lnk")));
        Assert.True(File.Exists(Path.Combine(_storeRoot, "key-2", "Public", "pub.lnk")));

        var entries = _journal.Read();
        Assert.Equal(new[] { "hidden.lnk", "pub.lnk" }, entries.Select(e => e.Name).OrderBy(n => n).ToArray());
        Assert.DoesNotContain(entries, e => e.Name == "baseline.lnk");
    }

    [Fact]
    public void RestoreOnStartup_RemovesUnchangedInactiveCopies_ButPreservesUserNewAndModifiedFiles()
    {
        StoreFile("key-2", DesktopSource.User, "from-other.lnk", "other-icon");
        StoreFile("key-3", DesktopSource.User, "modified.lnk", "original");
        _service.SyncOnExit("key-1", "key-2");
        Assert.Equal(2, _journal.Read().Count);

        // 退出后用户行为：新增一个桌面文件；把另一个同步副本原地改掉（同名但内容已变）
        File.WriteAllText(Path.Combine(_userDesktop, "新文件.txt"), "user-new");
        File.WriteAllText(Path.Combine(_userDesktop, "modified.lnk"), "user-edited-longer-content");

        // 下次在基准桌面 key-1 启动：key-2/key-3 都不是当前桌面
        _service.RestoreOnStartup("key-1");

        // 未改动的临时副本被回收，原桌面分组仍保留原件
        Assert.False(File.Exists(Path.Combine(_userDesktop, "from-other.lnk")));
        Assert.Equal("other-icon", File.ReadAllText(Path.Combine(_storeRoot, "key-2", "User", "from-other.lnk")));
        // 用户修改过的同名文件与全新文件都被保留
        Assert.Equal("user-edited-longer-content", File.ReadAllText(Path.Combine(_userDesktop, "modified.lnk")));
        Assert.Equal("user-new", File.ReadAllText(Path.Combine(_userDesktop, "新文件.txt")));
        Assert.Empty(_journal.Read());
    }

    [Fact]
    public void RestoreOnStartup_WhenOwnerIsActiveDesktop_KeepsDesktopFileAndRemovesStoreDuplicate()
    {
        var storePath = StoreFile("key-2", DesktopSource.User, "mine.lnk", "mine");
        _service.SyncOnExit("key-1", "key-2");

        // 下次启动时 Windows 正好停在 key-2：该图标属于当前桌面，应留在桌面，只清掉分组重复副本
        _service.RestoreOnStartup("key-2");

        Assert.Equal("mine", File.ReadAllText(Path.Combine(_userDesktop, "mine.lnk")));
        Assert.False(File.Exists(storePath));
        Assert.Empty(_journal.Read());
    }

    [Fact]
    public void RestoreOnStartup_WhenOwnerStoreMissing_MovesCopyBackToOwnerStore_InsteadOfDeletingIt()
    {
        var storePath = StoreFile("key-4", DesktopSource.User, "orphan.lnk", "only-copy");
        _service.SyncOnExit("key-1", "key-1");
        Assert.Single(_journal.Read());

        // 模拟原桌面分组原件在退出后被移除：桌面副本是唯一一份，回收时不得直接删除
        File.Delete(storePath);

        _service.RestoreOnStartup("key-1");

        Assert.False(File.Exists(Path.Combine(_userDesktop, "orphan.lnk")));
        Assert.Equal("only-copy", File.ReadAllText(storePath));
        Assert.Empty(_journal.Read());
    }

    [Fact]
    public void SyncOnExit_PreservesPendingLeftoverEntries_FromPreviousExit()
    {
        StoreFile("key-2", DesktopSource.User, "old.lnk", "old-icon");
        _service.SyncOnExit("key-1", "key-2");
        Assert.Single(_journal.Read());

        // 模拟上次启动回收失败留下清单后再次正常退出：本次只新增 new.lnk，旧记录不能丢失
        StoreFile("key-3", DesktopSource.User, "new.lnk", "new-icon");
        _service.SyncOnExit("key-1", "key-2");

        var names = _journal.Read().Select(e => e.Name).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "new.lnk", "old.lnk" }, names);
        Assert.True(File.Exists(Path.Combine(_userDesktop, "old.lnk")));
        Assert.True(File.Exists(Path.Combine(_userDesktop, "new.lnk")));

        _service.RestoreOnStartup("key-1");
        Assert.False(File.Exists(Path.Combine(_userDesktop, "old.lnk")));
        Assert.False(File.Exists(Path.Combine(_userDesktop, "new.lnk")));
        Assert.Empty(_journal.Read());
    }

    [Fact]
    public void SyncOnExit_ReadOnlyStoredIcon_IsStillTrackedAndCanBeRecovered()
    {
        var storePath = StoreFile("key-2", DesktopSource.User, "readonly.lnk", "ro-data");
        File.SetAttributes(storePath, FileAttributes.ReadOnly);
        try
        {
            _service.SyncOnExit("key-1", "key-2");

            var entry = Assert.Single(_journal.Read());
            Assert.Equal("readonly.lnk", entry.Name);
            Assert.True(File.Exists(Path.Combine(_userDesktop, "readonly.lnk")));

            _service.RestoreOnStartup("key-1");

            Assert.False(File.Exists(Path.Combine(_userDesktop, "readonly.lnk")));
            Assert.Empty(_journal.Read());
            Assert.Equal("ro-data", File.ReadAllText(storePath));
        }
        finally
        {
            if (File.Exists(storePath)) File.SetAttributes(storePath, FileAttributes.Normal);
        }
    }

    [Fact]
    public void RestoreOnStartup_WhenActiveOwnerModifiedDesktopFile_KeepsStoreOriginalAsFallback()
    {
        var storePath = StoreFile("key-2", DesktopSource.User, "edited.lnk", "store-original");
        _service.SyncOnExit("key-1", "key-2");
        var desktopPath = Path.Combine(_userDesktop, "edited.lnk");
        File.WriteAllText(desktopPath, "user-changed-content-longer");

        // 当前桌面就是原桌面：桌面副本已被修改，不能确认它还是分组原件的完整拷贝，
        // 必须保留分组原件兜底，同时保留用户修改过的桌面文件。
        _service.RestoreOnStartup("key-2");

        Assert.Equal("user-changed-content-longer", File.ReadAllText(desktopPath));
        Assert.True(File.Exists(storePath));
        Assert.Equal("store-original", File.ReadAllText(storePath));
        Assert.Empty(_journal.Read());
    }

    [Fact]
    public void SyncOnExit_AndRestore_CleanUpInterruptedTempCopies()
    {
        StoreFile("key-2", DesktopSource.User, "atomic.lnk", "atomic-data");
        var tempPath = Path.Combine(_userDesktop, "atomic.lnk.pdi-sync.tmp");
        File.WriteAllText(tempPath, "half-copied");

        // 上次同步中断留下的临时文件在下次同步前被清理，且同步本身不残留临时文件
        _service.SyncOnExit("key-1", "key-2");
        Assert.False(File.Exists(tempPath));
        Assert.Equal("atomic-data", File.ReadAllText(Path.Combine(_userDesktop, "atomic.lnk")));

        // 再次模拟复制途中崩溃留下临时文件，启动回收时一并清理
        File.WriteAllText(tempPath, "half-copied-again");
        _service.RestoreOnStartup("key-1");
        Assert.False(File.Exists(tempPath));
        Assert.False(File.Exists(Path.Combine(_userDesktop, "atomic.lnk")));
        Assert.Empty(_journal.Read());
    }

    [Fact]
    public void MoveIn_ReportsFailureWithoutOverwritingExistingDesktopFile()
    {
        StoreFile("key-1", DesktopSource.User, "dup.lnk", "from-store");
        StoreFile("key-1", DesktopSource.User, "ok.lnk", "from-store-ok");
        var desktopFile = Path.Combine(_userDesktop, "dup.lnk");
        File.WriteAllText(desktopFile, "user-desktop");

        var ok = _mover.MoveIn("key-1", new[]
        {
            ("dup.lnk", DesktopSource.User),
            ("ok.lnk", DesktopSource.User),
        });

        Assert.False(ok);
        Assert.Equal("user-desktop", File.ReadAllText(desktopFile));
        Assert.Equal("from-store", File.ReadAllText(Path.Combine(_storeRoot, "key-1", "User", "dup.lnk")));
        Assert.Equal("from-store-ok", File.ReadAllText(Path.Combine(_userDesktop, "ok.lnk")));
        Assert.False(File.Exists(Path.Combine(_storeRoot, "key-1", "User", "ok.lnk")));
    }

    [Fact]
    public void MigrateLegacyStores_MovesReadOnlyLegacyFileIntoUserFolder()
    {
        var key = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var legacyDir = Path.Combine(_storeRoot, IconFileMover.Sanitize(key));
        Directory.CreateDirectory(legacyDir);
        var legacyFile = Path.Combine(legacyDir, "old.lnk");
        File.WriteAllText(legacyFile, "legacy-data");
        File.SetAttributes(legacyFile, FileAttributes.ReadOnly);
        try
        {
            _mover.MigrateLegacyStores(new[] { key }, string.Empty);

            var migrated = Path.Combine(_storeRoot, key, "User", "old.lnk");
            Assert.True(File.Exists(migrated));
            Assert.Equal("legacy-data", File.ReadAllText(migrated));
            Assert.False(File.Exists(legacyFile));
        }
        finally
        {
            var migrated = Path.Combine(_storeRoot, key, "User", "old.lnk");
            if (File.Exists(migrated)) File.SetAttributes(migrated, FileAttributes.Normal);
        }
    }

    [Fact]
    public void DeleteFileForce_RemovesReadOnlyFileAndIsIdempotent()
    {
        var path = Path.Combine(_userDesktop, "readonly.lnk");
        File.WriteAllText(path, "data");
        File.SetAttributes(path, FileAttributes.ReadOnly);

        IconFileMover.DeleteFileForce(path);
        Assert.False(File.Exists(path));

        IconFileMover.DeleteFileForce(path);
    }

    [Fact]
    public void MoveOut_OverwritesStaleReadOnlyStoreDuplicate_SoIconDoesNotStayStuckOnDesktop()
    {
        var desktopFile = Path.Combine(_userDesktop, "dup.lnk");
        File.WriteAllText(desktopFile, "desktop-current");
        var staleStoreCopy = StoreFile("key-1", DesktopSource.User, "dup.lnk", "store-old");
        File.SetAttributes(staleStoreCopy, FileAttributes.ReadOnly);
        try
        {
            var locked = new List<string>();
            _mover.MoveOut("key-1", new[] { ("dup.lnk", DesktopSource.User) }, locked.Add);

            Assert.Empty(locked);
            Assert.False(File.Exists(desktopFile));
            Assert.Equal("desktop-current", File.ReadAllText(staleStoreCopy));
        }
        finally
        {
            if (File.Exists(staleStoreCopy)) File.SetAttributes(staleStoreCopy, FileAttributes.Normal);
        }
    }

    [Fact]
    public void SyncOnExit_CopyFailure_LeavesNoTempFile()
    {
        StoreFile("key-2", DesktopSource.User, "blocked.lnk", "data");
        // 同名目录占位会让临时文件改名就位失败（桌面扫描只看文件，所以仍会进入复制计划）
        Directory.CreateDirectory(Path.Combine(_userDesktop, "blocked.lnk"));

        _service.SyncOnExit("key-1", "key-2");

        Assert.Empty(Directory.GetFiles(_userDesktop, "*.pdi-sync.tmp"));
        Assert.Empty(_journal.Read());
    }
}
