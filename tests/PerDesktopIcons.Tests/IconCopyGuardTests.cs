using PerDesktopIcons.Services;
using Xunit;

namespace PerDesktopIcons.Tests;

public sealed class IconCopyGuardTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("IconCopyGuard-");

    private string WriteCopy(string name, string content)
    {
        var path = Path.Combine(_directory.FullName, name);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void ExistingCopies_DeduplicatesPathsAndSkipsMissingFiles()
    {
        var first = WriteCopy("first", "data");
        var second = WriteCopy("second", "data");
        var missing = Path.Combine(_directory.FullName, "missing");

        var paths = IconCopyGuard.ExistingCopies(new[] { first, missing, second, first, second });

        Assert.Equal(new[] { first, second }, paths);
        Assert.True(IconCopyGuard.HaveSameContent(paths));
    }

    [Fact]
    public void AddCopy_NewTarget_PreservesOriginal()
    {
        var source = WriteCopy("source", "data");
        var target = Path.Combine(_directory.FullName, "desktop", "target");

        var result = IconCopyGuard.AddCopy(new[] { source }, target, () => true);

        Assert.Equal(IconDesktopResult.Completed, result);
        Assert.Equal("data", File.ReadAllText(source));
        Assert.Equal("data", File.ReadAllText(target));
    }

    [Fact]
    public void AddCopy_ExistingTarget_SkipsWithoutOverwrite()
    {
        var source = WriteCopy("source", "new");
        var target = WriteCopy("target", "old");

        var result = IconCopyGuard.AddCopy(new[] { source }, target, () => true);

        Assert.Equal(IconDesktopResult.AlreadyPresent, result);
        Assert.Equal("new", File.ReadAllText(source));
        Assert.Equal("old", File.ReadAllText(target));
    }

    [Fact]
    public void RestoreFileWithoutOverwrite_PreservesConflictingTargetAndAllowsRetry()
    {
        var source = WriteCopy("backup", "original");
        var target = WriteCopy("target", "newer");

        Assert.False(IconCopyGuard.CanRestoreWithoutOverwrite(source, target));
        Assert.False(IconCopyGuard.RestoreFileWithoutOverwrite(source, target));
        Assert.Equal("newer", File.ReadAllText(target));

        File.Delete(target);
        Assert.True(IconCopyGuard.RestoreFileWithoutOverwrite(source, target));
        Assert.Equal("original", File.ReadAllText(target));
        Assert.True(IconCopyGuard.RestoreFileWithoutOverwrite(source, target));
    }

    [Fact]
    public void KeepOnly_NoSource_DoesNotCreateTarget()
    {
        var target = Path.Combine(_directory.FullName, "target");

        var result = IconCopyGuard.KeepOnly(Array.Empty<string>(), target, () => true);

        Assert.Equal(IconDesktopResult.Failed, result);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void KeepOnly_DifferentContents_PreservesBothVersions()
    {
        var source = WriteCopy("source", "new");
        var target = WriteCopy("target", "old");

        var result = IconCopyGuard.KeepOnly(new[] { source, target }, target, () => true);

        Assert.Equal(IconDesktopResult.Conflict, result);
        Assert.Equal("new", File.ReadAllText(source));
        Assert.Equal("old", File.ReadAllText(target));
    }

    [Fact]
    public void KeepOnly_ExistingIdenticalTarget_RemovesOnlyOtherCopies()
    {
        var first = WriteCopy("first", "data");
        var target = WriteCopy("target", "data");
        var second = WriteCopy("second", "data");

        var result = IconCopyGuard.KeepOnly(new[] { first, target, second }, target, () => true);

        Assert.Equal(IconDesktopResult.Completed, result);
        Assert.Equal("data", File.ReadAllText(target));
        Assert.False(File.Exists(first));
        Assert.False(File.Exists(second));
    }

    [Fact]
    public void KeepOnly_NewTarget_CopiesBeforeRemovingSource()
    {
        var source = WriteCopy("source", "data");
        var target = Path.Combine(_directory.FullName, "desktop", "target");

        var result = IconCopyGuard.KeepOnly(new[] { source }, target, () => true);

        Assert.Equal(IconDesktopResult.Completed, result);
        Assert.Equal("data", File.ReadAllText(target));
        Assert.False(File.Exists(source));
    }

    [Fact]
    public void KeepOnly_DesktopClosedBeforeCopy_LeavesSourceAndTargetUntouched()
    {
        var source = WriteCopy("source", "data");
        var target = Path.Combine(_directory.FullName, "target");

        var result = IconCopyGuard.KeepOnly(new[] { source }, target, () => false);

        Assert.Equal(IconDesktopResult.DesktopChanged, result);
        Assert.Equal("data", File.ReadAllText(source));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void KeepOnly_SourceEditedDuringCopy_LeavesDifferentVersionsIntact()
    {
        var first = WriteCopy("first", "old");
        var second = WriteCopy("second", "old");
        var target = Path.Combine(_directory.FullName, "target");
        var result = IconCopyGuard.KeepOnly(new[] { first, second }, target, () =>
        {
            File.WriteAllText(second, "new");
            return true;
        });

        Assert.Equal(IconDesktopResult.Conflict, result);
        Assert.Equal("old", File.ReadAllText(first));
        Assert.Equal("new", File.ReadAllText(second));
    }

    [Fact]
    public void KeepOnly_LockedLastCopy_PreservesEarlierCopies()
    {
        var first = WriteCopy("first", "data");
        var locked = WriteCopy("locked", "data");
        var target = WriteCopy("target", "data");
        using var stream = File.Open(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var result = IconCopyGuard.KeepOnly(new[] { first, target, locked }, target, () => true);

        Assert.NotEqual(IconDesktopResult.Completed, result);
        Assert.Equal("data", File.ReadAllText(first));
        Assert.Equal("data", File.ReadAllText(target));
    }

    [Fact]
    public void KeepOnly_ReadOnlyOriginals_AreStillRemoved()
    {
        var source = WriteCopy("source", "data");
        var target = Path.Combine(_directory.FullName, "desktop", "target");
        File.SetAttributes(source, FileAttributes.ReadOnly);
        try
        {
            var result = IconCopyGuard.KeepOnly(new[] { source }, target, () => true);

            Assert.Equal(IconDesktopResult.Completed, result);
            Assert.Equal("data", File.ReadAllText(target));
            Assert.False(File.Exists(source));
        }
        finally
        {
            if (File.Exists(source)) File.SetAttributes(source, FileAttributes.Normal);
            if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);
        }
    }

    [Fact]
    public void KeepOnly_DesktopClosedAfterCopy_PreservesAllOriginals()
    {
        var first = WriteCopy("first", "data");
        var second = WriteCopy("second", "data");
        var target = Path.Combine(_directory.FullName, "target");

        var result = IconCopyGuard.KeepOnly(new[] { first, second }, target, () => !File.Exists(target));

        Assert.Equal(IconDesktopResult.DesktopChanged, result);
        Assert.Equal("data", File.ReadAllText(first));
        Assert.Equal("data", File.ReadAllText(second));
    }

    [Fact]
    public void HaveSameContent_NoFiles_ReturnsFalse()
    {
        Assert.False(IconCopyGuard.HaveSameContent(Array.Empty<string>()));
    }

    [Fact]
    public void HaveSameContent_OneReadableFile_ReturnsTrue()
    {
        Assert.True(IconCopyGuard.HaveSameContent(new[] { WriteCopy("a", "data") }));
    }

    [Fact]
    public void HaveSameContent_ThreeIdenticalFiles_ReturnsTrue()
    {
        var content = new string('a', 128 * 1024);
        var paths = new[] { WriteCopy("a", content), WriteCopy("b", content), WriteCopy("c", content) };

        Assert.True(IconCopyGuard.HaveSameContent(paths));
    }

    [Fact]
    public void HaveSameContent_DifferentLengths_ReturnsFalse()
    {
        Assert.False(IconCopyGuard.HaveSameContent(new[] { WriteCopy("a", "abc"), WriteCopy("b", "abcd") }));
    }

    [Fact]
    public void HaveSameContent_EqualLengthDifferentContents_ReturnsFalse()
    {
        Assert.False(IconCopyGuard.HaveSameContent(new[] { WriteCopy("a", "abc"), WriteCopy("b", "abd") }));
    }

    [Fact]
    public void HaveSameContent_OnlyLastByteOfThirdFileDiffers_ReturnsFalse()
    {
        var prefix = new string('a', 128 * 1024);
        var paths = new[] { WriteCopy("a", prefix + "1"), WriteCopy("b", prefix + "1"), WriteCopy("c", prefix + "2") };

        Assert.False(IconCopyGuard.HaveSameContent(paths));
    }

    [Fact]
    public void HaveSameContent_MissingFile_ReturnsFalse()
    {
        var missing = Path.Combine(_directory.FullName, "missing");
        Assert.False(IconCopyGuard.HaveSameContent(new[] { missing }));
        Assert.False(IconCopyGuard.HaveSameContent(new[] { WriteCopy("a", "data"), missing }));
    }

    [Fact]
    public void HaveSameContent_FileLocked_ReturnsFalseUntilReleased()
    {
        var first = WriteCopy("a", "data");
        var second = WriteCopy("b", "data");
        using (File.Open(second, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(IconCopyGuard.HaveSameContent(new[] { second }));
            Assert.False(IconCopyGuard.HaveSameContent(new[] { first, second }));
        }

        Assert.True(IconCopyGuard.HaveSameContent(new[] { first, second }));
    }
}
