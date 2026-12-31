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
}
