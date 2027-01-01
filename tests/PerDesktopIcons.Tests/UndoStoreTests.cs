using PerDesktopIcons.Services;
using Xunit;

namespace PerDesktopIcons.Tests;

public sealed class UndoStoreTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "pdi-undo-" + Guid.NewGuid().ToString("N"));

    private string ConfigDir => Path.Combine(_root, "Config");
    private string UndoRoot => Path.Combine(_root, "Undo");

    public UndoStoreTests()
    {
        Directory.CreateDirectory(ConfigDir);
        Directory.CreateDirectory(UndoRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void Load_CleansExpiredReadOnlyBackupDirectory_EvenWithoutUndoFile()
    {
        var batch = Path.Combine(UndoRoot, "old-batch");
        var nested = Path.Combine(batch, "nested");
        Directory.CreateDirectory(nested);
        var backup = Path.Combine(nested, "icon.lnk");
        File.WriteAllText(backup, "data");
        File.SetAttributes(backup, FileAttributes.ReadOnly);
        Directory.SetCreationTimeUtc(batch, DateTime.UtcNow.AddDays(-8));

        var store = new UndoStore(ConfigDir, UndoRoot);
        store.Load();

        Assert.False(Directory.Exists(batch));
    }

    [Fact]
    public void Load_KeepsRecentBackupDirectory_AndSkipsInvalidUndoEntries()
    {
        var batch = Path.Combine(UndoRoot, "recent-batch");
        Directory.CreateDirectory(batch);
        var backup = Path.Combine(batch, "icon.lnk");
        File.WriteAllText(backup, "data");
        var undoFile = Path.Combine(ConfigDir, "undo.json");
        File.WriteAllText(undoFile,
            "[{\"BatchId\":\"b1\",\"DesktopKey\":\"..\\\\bad\",\"Name\":\"icon.lnk\",\"BackupPath\":" +
            System.Text.Json.JsonSerializer.Serialize(backup) + "}," +
            "null]");

        var store = new UndoStore(ConfigDir, UndoRoot);
        store.Load();

        Assert.True(Directory.Exists(batch));
        Assert.False(store.CanUndo);
    }

    [Fact]
    public void Load_IgnoresUndoEntryWhoseBackupLiesOutsideUndoRoot()
    {
        var outside = Path.Combine(_root, "Outside");
        Directory.CreateDirectory(outside);
        var outsideFile = Path.Combine(outside, "secret.txt");
        File.WriteAllText(outsideFile, "not-a-backup");
        var undoFile = Path.Combine(ConfigDir, "undo.json");
        File.WriteAllText(undoFile,
            "[{\"BatchId\":\"b1\",\"DesktopKey\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"Name\":\"icon.lnk\"," +
            "\"SourceName\":\"User\",\"BackupPath\":" +
            System.Text.Json.JsonSerializer.Serialize(outsideFile) + "}]");

        var store = new UndoStore(ConfigDir, UndoRoot);
        store.Load();

        Assert.False(store.CanUndo);
    }

    [Fact]
    public void Load_CorruptUndoFile_BacksUpOriginalAndStartsEmpty()
    {
        var undoFile = Path.Combine(ConfigDir, "undo.json");
        File.WriteAllText(undoFile, "{ not valid json");

        var store = new UndoStore(ConfigDir, UndoRoot);
        store.Load();

        Assert.False(store.CanUndo);
        var backup = Assert.Single(Directory.GetFiles(ConfigDir, "undo.json.corrupt.*"));
        Assert.Equal("{ not valid json", File.ReadAllText(backup));
    }

    [Fact]
    public void BackupFile_RejectsJunctionUndoRoot()
    {
        var outside = Path.Combine(_root, "Outside");
        Directory.CreateDirectory(outside);
        Directory.Delete(UndoRoot, true);
        if (!TestJunctions.TryCreate(UndoRoot, outside)) return;
        try
        {
            var source = Path.Combine(_root, "source.lnk");
            File.WriteAllText(source, "data");
            var store = new UndoStore(ConfigDir, UndoRoot);

            Assert.Throws<InvalidOperationException>(() => store.BackupFile(source, "batch1", "source.lnk"));
            Assert.Empty(Directory.GetFiles(outside, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestJunctions.Remove(UndoRoot);
        }
    }

    [Fact]
    public void Load_DoesNotDeleteOldFoldersBehindJunctionUndoRoot()
    {
        var outside = Path.Combine(_root, "Outside");
        var victim = Path.Combine(outside, "victim");
        Directory.CreateDirectory(victim);
        File.WriteAllText(Path.Combine(victim, "keep.txt"), "important");
        Directory.SetCreationTimeUtc(victim, DateTime.UtcNow.AddDays(-30));
        Directory.Delete(UndoRoot, true);
        if (!TestJunctions.TryCreate(UndoRoot, outside)) return;
        try
        {
            var store = new UndoStore(ConfigDir, UndoRoot);
            store.Load();

            Assert.True(File.Exists(Path.Combine(victim, "keep.txt")));
        }
        finally
        {
            TestJunctions.Remove(UndoRoot);
        }
    }

    [Fact]
    public void Load_RejectsEntriesWhenUndoRootIsJunction()
    {
        var outside = Path.Combine(_root, "Outside");
        var batch = Path.Combine(outside, "batch1");
        Directory.CreateDirectory(batch);
        File.WriteAllText(Path.Combine(batch, "icon.lnk"), "secret");
        var backup = Path.Combine(UndoRoot, "batch1", "icon.lnk");
        Directory.Delete(UndoRoot, true);
        if (!TestJunctions.TryCreate(UndoRoot, outside)) return;
        try
        {
            var undoFile = Path.Combine(ConfigDir, "undo.json");
            File.WriteAllText(undoFile,
                "[{\"BatchId\":\"b1\",\"DesktopKey\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"Name\":\"icon.lnk\"," +
                "\"SourceName\":\"User\",\"BackupPath\":" +
                System.Text.Json.JsonSerializer.Serialize(backup) + "}]");
            var store = new UndoStore(ConfigDir, UndoRoot);

            store.Load();

            Assert.False(store.CanUndo);
        }
        finally
        {
            TestJunctions.Remove(UndoRoot);
        }
    }
}
