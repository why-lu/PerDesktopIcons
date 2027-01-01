using System;
using System.IO;
using PerDesktopIcons.Models;
using PerDesktopIcons.Services;
using Xunit;

namespace PerDesktopIcons.Tests;

/// <summary>
/// 退出同步纯判定与清单测试：验证同步优先级、不覆盖已有文件，
/// 以及下次启动回收时只删除指纹未变且分组仍有原件的临时副本，绝不误删用户文件。
/// </summary>
public sealed class ExitSyncTests
{
    [Fact]
    public void PlanExitIconSync_KeepsExistingDesktopFiles_AndCopiesOtherDesktopIcons()
    {
        var stored = new[]
        {
            new ExitSyncMath.ExitSyncIcon("baseline", false, "已存在.lnk", @"C:\Store\baseline\User\已存在.lnk"),
            new ExitSyncMath.ExitSyncIcon("other", false, "隐藏图标.lnk", @"C:\Store\other\User\隐藏图标.lnk"),
        };

        var plan = ExitSyncMath.PlanExitIconSync(stored, new[] { "已存在.LNK" }, Array.Empty<string>(), "baseline", "baseline");

        var icon = Assert.Single(plan);
        Assert.Equal("隐藏图标.lnk", icon.Name);
        Assert.Equal("other", icon.DesktopKey);
        Assert.False(icon.IsPublic);
    }

    [Fact]
    public void PlanExitIconSync_SameNameAcrossDesktops_PrefersBaselineThenLastActive_ThenKeyOrder()
    {
        var stored = new[]
        {
            new ExitSyncMath.ExitSyncIcon("key-c", false, "同名.lnk", @"C:\Store\key-c\User\同名.lnk"),
            new ExitSyncMath.ExitSyncIcon("key-b", false, "同名.lnk", @"C:\Store\key-b\User\同名.lnk"),
            new ExitSyncMath.ExitSyncIcon("last-active", false, "同名.lnk", @"C:\Store\last-active\User\同名.lnk"),
            new ExitSyncMath.ExitSyncIcon("baseline", false, "同名.lnk", @"C:\Store\baseline\User\同名.lnk"),
        };

        var once = ExitSyncMath.PlanExitIconSync(stored, Array.Empty<string>(), Array.Empty<string>(), "baseline", "last-active");
        var only = Assert.Single(once);
        Assert.Equal("baseline", only.DesktopKey);

        // 基准分组里没有该名字时，优先取退出前所在桌面而不是其余桌面
        var withoutBaseline = ExitSyncMath.PlanExitIconSync(stored.Where(s => s.DesktopKey != "baseline").ToArray(), Array.Empty<string>(), Array.Empty<string>(), "baseline", "last-active");
        Assert.Equal("last-active", Assert.Single(withoutBaseline).DesktopKey);

        // 基准与退出前桌面都没有时，其余桌面按 key 稳定排序取第一个
        var remaining = ExitSyncMath.PlanExitIconSync(
            stored.Where(s => s.DesktopKey is "key-b" or "key-c"),
            Array.Empty<string>(), Array.Empty<string>(), "baseline", "last-active");
        Assert.Equal("key-b", Assert.Single(remaining).DesktopKey);
    }

    [Fact]
    public void PlanExitIconSync_UserAndPublicSameName_AreEvaluatedSeparately()
    {
        var stored = new[]
        {
            new ExitSyncMath.ExitSyncIcon("other", false, "同名.lnk", @"C:\Store\other\User\同名.lnk"),
            new ExitSyncMath.ExitSyncIcon("other", true, "同名.lnk", @"C:\Store\other\Public\同名.lnk"),
        };

        // 真实桌面上只有用户桌面的同名文件：公共桌面的同名图标仍应同步
        var plan = ExitSyncMath.PlanExitIconSync(stored, new[] { "同名.lnk" }, Array.Empty<string>(), "baseline", "baseline");

        var icon = Assert.Single(plan);
        Assert.True(icon.IsPublic);
        Assert.Equal(@"C:\Store\other\Public\同名.lnk", icon.SourcePath);
    }

    [Fact]
    public void PlanExitIconSync_SkipsUnsafeAndTemporaryFiles_AndIsDeterministic()
    {
        var stored = new[]
        {
            new ExitSyncMath.ExitSyncIcon("key-z", false, "b.lnk", @"C:\Store\key-z\User\b.lnk"),
            new ExitSyncMath.ExitSyncIcon("key-z", false, "a.lnk", @"C:\Store\key-z\User\a.lnk"),
            new ExitSyncMath.ExitSyncIcon("key-a", false, "下载.crdownload", @"C:\Store\key-a\User\下载.crdownload"),
            new ExitSyncMath.ExitSyncIcon("key-a", false, "~$文档.docx", @"C:\Store\key-a\User\~$文档.docx"),
            new ExitSyncMath.ExitSyncIcon("key-a", false, "../escape.lnk", @"C:\Store\key-a\User\escape.lnk"),
            new ExitSyncMath.ExitSyncIcon("unknown", false, "c.lnk", @"C:\Store\unknown\User\c.lnk"),
            new ExitSyncMath.ExitSyncIcon("key-a", false, "b.lnk", @"C:\Store\key-a\User\b.lnk"),
            new ExitSyncMath.ExitSyncIcon("key-a", false, "c.lnk", @"C:\Store\key-a\User\c.lnk"),
        };

        var plan = ExitSyncMath.PlanExitIconSync(stored, null, null, "baseline", "last-active");

        // 同优先级先按 key 再按文件名排序：key-a 的 b、c 先于 key-z 的 a、b；
        // b 同名只保留 key-a 的副本；临时文件、越界文件名与无效 key 均被过滤
        Assert.Equal(new[] { "b.lnk", "c.lnk", "a.lnk" }, plan.Select(p => p.Name).ToArray());
        Assert.Equal(new[] { "key-a", "key-a", "key-z" }, plan.Select(p => p.DesktopKey).ToArray());
    }

    [Theory]
    // 原桌面非当前桌面：副本未改动且分组有原件 -> 删除桌面临时副本
    [InlineData(false, true, true, true, ExitSyncMath.RestoreAction.RemoveDesktopDuplicate)]
    // 原桌面非当前桌面：副本未改动但分组原件缺失 -> 移回原桌面分组，不丢图标
    [InlineData(false, true, true, false, ExitSyncMath.RestoreAction.MoveBackToOwnerStore)]
    // 原桌面非当前桌面：桌面文件指纹变了（用户改过/同名新文件） -> 保留为用户文件
    [InlineData(false, true, false, true, ExitSyncMath.RestoreAction.KeepAsUserFile)]
    [InlineData(false, true, false, false, ExitSyncMath.RestoreAction.KeepAsUserFile)]
    // 原桌面非当前桌面：桌面文件已不存在 -> 跳过
    [InlineData(false, false, false, true, ExitSyncMath.RestoreAction.SkipMissing)]
    [InlineData(false, false, false, false, ExitSyncMath.RestoreAction.SkipMissing)]
    // 原桌面就是当前桌面：桌面有文件则留在桌面（分组重复副本由调用方清理）
    [InlineData(true, true, true, true, ExitSyncMath.RestoreAction.KeepActiveDesktop)]
    [InlineData(true, true, false, false, ExitSyncMath.RestoreAction.KeepActiveDesktop)]
    // 原桌面就是当前桌面：桌面文件缺失但分组有原件 -> 恢复到桌面
    [InlineData(true, false, false, true, ExitSyncMath.RestoreAction.RestoreActiveFromStore)]
    [InlineData(true, false, false, false, ExitSyncMath.RestoreAction.SkipMissing)]
    public void DecideRestore_NeverDeletesNewOrModifiedFiles_AndRestoresPreviousDesktopAssignment(
        bool ownerIsActive, bool desktopExists, bool fingerprintMatches, bool ownerStoreExists,
        ExitSyncMath.RestoreAction expected)
    {
        Assert.Equal(expected, ExitSyncMath.DecideRestore(
            ownerIsActive, desktopExists, fingerprintMatches, ownerStoreExists));
    }

    [Fact]
    public void MatchesFingerprint_RequiresBothLengthAndLastWriteTicks()
    {
        var entry = new ExitSyncEntry { Length = 123, LastWriteUtcTicks = 456 };

        Assert.True(ExitSyncMath.MatchesFingerprint(123, 456, entry));
        Assert.False(ExitSyncMath.MatchesFingerprint(124, 456, entry));
        Assert.False(ExitSyncMath.MatchesFingerprint(123, 457, entry));
    }

    [Fact]
    public void ExitSyncJournal_WriteReadClear_RoundTripsEntries()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pdi-exitsync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var journal = new ExitSyncJournal(dir);
            Assert.Empty(journal.Read());

            var entries = new[]
            {
                new ExitSyncEntry { DesktopKey = "desktop-a", IsPublic = false, Name = "a.lnk", Length = 10, LastWriteUtcTicks = 111 },
                new ExitSyncEntry { DesktopKey = "desktop-b", IsPublic = true, Name = "b.lnk", Length = 20, LastWriteUtcTicks = 222 },
            };
            Assert.True(journal.Write(entries));

            var read = journal.Read();
            Assert.Equal(2, read.Count);
            Assert.Equal("desktop-a", read[0].DesktopKey);
            Assert.False(read[0].IsPublic);
            Assert.Equal(10, read[0].Length);
            Assert.Equal(111, read[0].LastWriteUtcTicks);
            Assert.Equal("desktop-b", read[1].DesktopKey);
            Assert.True(read[1].IsPublic);
            Assert.Equal("b.lnk", read[1].Name);

            journal.Clear();
            Assert.Empty(journal.Read());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ExitSyncJournal_CorruptFile_ReturnsEmptyWithoutThrowing()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pdi-exitsync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "exit-sync.json"), "{not-json");
            var journal = new ExitSyncJournal(dir);

            Assert.Empty(journal.Read());

            // 损坏的原清单必须先留一份 .corrupt 备份，避免被后续退出同步覆盖后无从排查
            var backup = Assert.Single(Directory.GetFiles(dir, "exit-sync.json.corrupt.*"));
            Assert.Equal("{not-json", File.ReadAllText(backup));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
