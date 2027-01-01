using System.Diagnostics;
using PerDesktopIcons.Services;
using Xunit;

namespace PerDesktopIcons.Tests;

/// <summary>
/// 管理员进程不能经由图标存储目录里的目录联接（junction）读写目录外文件：
/// 存储根/桌面 key 目录/User|Public 子目录任一被替换为链接时，搬移与路径解析都必须拒绝。
/// </summary>
public sealed class StoreLinkSecurityTests : IDisposable
{
    private readonly string _root;
    private readonly string _storeRoot;
    private readonly string _userDesktop;
    private readonly string _publicDesktop;
    private readonly string _outside;
    private readonly IconFileMover _mover;
    private readonly List<string> _junctions = new();

    public StoreLinkSecurityTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "pdi-store-link-" + Guid.NewGuid().ToString("N"));
        _storeRoot = Path.Combine(_root, "Store");
        _userDesktop = Path.Combine(_root, "UserDesktop");
        _publicDesktop = Path.Combine(_root, "PublicDesktop");
        _outside = Path.Combine(_root, "Outside");
        Directory.CreateDirectory(_storeRoot);
        Directory.CreateDirectory(_userDesktop);
        Directory.CreateDirectory(_publicDesktop);
        Directory.CreateDirectory(_outside);
        _mover = new IconFileMover(_storeRoot, _userDesktop, _publicDesktop);
    }

    public void Dispose()
    {
        foreach (var junction in _junctions)
        {
            try
            {
                using var rm = Process.Start(new ProcessStartInfo("cmd.exe", $"/c rmdir \"{junction}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                rm?.WaitForExit(3000);
            }
            catch
            {
                // 清理失败不影响测试结果
            }
        }
        try { Directory.Delete(_root, true); } catch { }
    }

    private static bool TryCreateJunction(string link, string target)
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        if (proc is null) return false;
        proc.WaitForExit(5000);
        return proc.ExitCode == 0 && Directory.Exists(link);
    }

    [Fact]
    public void TryMoveOut_RefusesStoreFolderJunction_AndLeavesOutsideFileUntouched()
    {
        var key = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        Directory.CreateDirectory(Path.Combine(_storeRoot, key));
        var outsideFile = Path.Combine(_outside, "dup.lnk");
        File.WriteAllText(outsideFile, "victim");
        var link = Path.Combine(_storeRoot, key, "User");
        Assert.True(TryCreateJunction(link, _outside));
        _junctions.Add(link);
        var desktopFile = Path.Combine(_userDesktop, "dup.lnk");
        File.WriteAllText(desktopFile, "desktop");

        var locked = new List<string>();
        _mover.MoveOut(key, new[] { ("dup.lnk", DesktopSource.User) }, locked.Add);

        Assert.Single(locked);
        Assert.True(File.Exists(desktopFile));
        Assert.Equal("desktop", File.ReadAllText(desktopFile));
        Assert.Equal("victim", File.ReadAllText(outsideFile));
    }

    [Fact]
    public void MoveIn_RefusesStoreFolderJunction_AndDoesNotImportOutsideFile()
    {
        var key = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        Directory.CreateDirectory(Path.Combine(_storeRoot, key));
        var outsideFile = Path.Combine(_outside, "pub.lnk");
        File.WriteAllText(outsideFile, "outside");
        var link = Path.Combine(_storeRoot, key, "Public");
        Assert.True(TryCreateJunction(link, _outside));
        _junctions.Add(link);

        var ok = _mover.MoveIn(key, new[] { ("pub.lnk", DesktopSource.Public) });

        Assert.False(ok);
        Assert.False(File.Exists(Path.Combine(_publicDesktop, "pub.lnk")));
        Assert.Equal("outside", File.ReadAllText(outsideFile));
    }

    [Fact]
    public void ResolveSourcePath_IgnoresStoredFilesBehindJunction()
    {
        var key = "cccccccccccccccccccccccccccccccc";
        Directory.CreateDirectory(Path.Combine(_storeRoot, key));
        var outsideFile = Path.Combine(_outside, "hidden.lnk");
        File.WriteAllText(outsideFile, "outside");
        var link = Path.Combine(_storeRoot, key, "User");
        Assert.True(TryCreateJunction(link, _outside));
        _junctions.Add(link);

        var resolved = _mover.ResolveSourcePath("hidden.lnk", DesktopSource.User, key, new[] { key });

        Assert.Equal(string.Empty, resolved);
    }

    [Fact]
    public void RestoreOnStartup_SkipsEntryWhoseStoreFolderIsJunction()
    {
        var key = "dddddddddddddddddddddddddddddddd";
        var configDir = Path.Combine(_root, "Config");
        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(Path.Combine(_storeRoot, key));
        var outsideFile = Path.Combine(_outside, "from-sync.lnk");
        File.WriteAllText(outsideFile, "outside");
        var link = Path.Combine(_storeRoot, key, "User");
        Assert.True(TryCreateJunction(link, _outside));
        _junctions.Add(link);

        // 模拟桌面临时副本存在且指纹一致：若未校验链接，回收逻辑会把桌面文件移进 junction 目录
        var desktopFile = Path.Combine(_userDesktop, "from-sync.lnk");
        File.WriteAllText(desktopFile, "outside");
        var info = new FileInfo(desktopFile);
        var journal = new ExitSyncJournal(configDir);
        Assert.True(journal.Write(new[]
        {
            new PerDesktopIcons.Models.ExitSyncEntry
            {
                DesktopKey = key,
                IsPublic = false,
                Name = "from-sync.lnk",
                Length = info.Length,
                LastWriteUtcTicks = info.LastWriteTimeUtc.Ticks,
            },
        }));
        var service = new ExitIconSyncService(_mover, configDir);

        service.RestoreOnStartup("eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee");

        Assert.True(File.Exists(desktopFile));
        Assert.Equal("outside", File.ReadAllText(outsideFile));
        Assert.Single(Directory.GetFiles(_outside));
    }

    [Fact]
    public void IsStoreFolderSafe_RejectsJunctionAncestorOfStoreRoot()
    {
        var link = Path.Combine(_root, "LinkedData");
        Assert.True(TestJunctions.TryCreate(link, _outside));
        _junctions.Add(link);
        var storeRoot = Path.Combine(link, "Store");
        Directory.CreateDirectory(storeRoot);
        var mover = new IconFileMover(storeRoot, _userDesktop, _publicDesktop);
        const string key = "ffffeeeeffffddddffffeeeeffffdddd";

        Assert.False(IconFileMover.IsPathChainFreeOfLinks(storeRoot));
        Assert.False(mover.IsStoreFolderSafe(key, DesktopSource.User));
        Assert.True(IconFileMover.IsPathChainFreeOfLinks(_userDesktop));
    }

    [Fact]
    public void AtomicFileStore_RefusesJunctionTargetDirectory_AndDoesNotTouchOutside()
    {
        var outside = Path.Combine(_outside, "atomic");
        Directory.CreateDirectory(outside);
        var link = Path.Combine(_root, "LinkedConfig");
        Assert.True(TestJunctions.TryCreate(link, outside));
        _junctions.Add(link);

        Assert.Throws<InvalidOperationException>(() =>
            AtomicFileStore.WriteAllTextAtomic(Path.Combine(link, "config.json"), "{}"));
        Assert.Throws<InvalidOperationException>(() =>
            AtomicFileStore.WriteAllTextAtomic(Path.Combine(link, "Sub", "config.json"), "{}"));

        Assert.Empty(Directory.GetFiles(outside));
        Assert.False(Directory.Exists(Path.Combine(outside, "Sub")));
    }

    [Fact]
    public void ConstructAndEnsureFolder_DoNotCreateDirectoriesBehindJunctionStoreRoot()
    {
        var link = Path.Combine(_root, "LinkedStore");
        Assert.True(TestJunctions.TryCreate(link, _outside));
        _junctions.Add(link);
        const string key = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee";
        var storeRoot = Path.Combine(link, "DesktopIcons");

        var mover = new IconFileMover(storeRoot, _userDesktop, _publicDesktop);
        mover.EnsureFolder(key, DesktopSource.User);

        Assert.False(Directory.Exists(Path.Combine(_outside, "DesktopIcons")));
        Assert.False(mover.IsStoreFolderSafe(key, DesktopSource.User));
    }
}
