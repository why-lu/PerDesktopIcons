using PerDesktopIcons.Models;
using Xunit;

namespace PerDesktopIcons.Tests;

/// <summary>
/// 图标删除检测的回归测试：核心规则是"真实桌面与分组存储两处都不存在"才算用户删除。
/// 这条规则保护了切换桌面/隐藏图标（文件被移入分组文件夹）时不会被误判为删除。
/// </summary>
public sealed class IconSyncMathTests
{
    [Fact]
    public void FindMissingIcons_BothLocationsMissing_ReturnsName()
    {
        var result = IconSyncMath.FindMissingIcons(
            new[] { "deleted.lnk" },
            _ => false,
            _ => false);

        Assert.Equal(new[] { "deleted.lnk" }, result);
    }

    [Fact]
    public void FindMissingIcons_StillOnDesktop_NotMissing()
    {
        // 图标正常显示在真实桌面上，绝不能被清理
        var result = IconSyncMath.FindMissingIcons(
            new[] { "visible.lnk" },
            name => name == "visible.lnk",
            _ => false);

        Assert.Empty(result);
    }

    [Fact]
    public void FindMissingIcons_InStoreOnly_NotMissing()
    {
        // 切换/隐藏后图标存放在分组文件夹，真实桌面没有——同样不能被清理
        var result = IconSyncMath.FindMissingIcons(
            new[] { "hidden.lnk" },
            _ => false,
            name => name == "hidden.lnk");

        Assert.Empty(result);
    }

    [Fact]
    public void FindMissingIcons_MixedList_ReturnsOnlyDeletedInOrder()
    {
        var names = new[] { "gone.lnk", "visible.lnk", "hidden.lnk", "also-gone.url" };
        var onDesktop = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "visible.lnk" };
        var inStore = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "hidden.lnk" };

        var result = IconSyncMath.FindMissingIcons(
            names,
            name => onDesktop.Contains(name),
            name => inStore.Contains(name));

        Assert.Equal(new[] { "gone.lnk", "also-gone.url" }, result);
    }

    [Fact]
    public void FindMissingIcons_EmptyAndDuplicateNames_Handled()
    {
        var result = IconSyncMath.FindMissingIcons(
            new[] { "", "dup.lnk", "dup.LNK" },
            _ => false,
            _ => false);

        Assert.Equal(new[] { "dup.lnk" }, result);
    }

    [Fact]
    public void MergePhysicalIcons_SameNameOnTwoDesktops_MergesLabels()
    {
        var candidates = new[]
        {
            new IconSyncMath.IconCandidate("微信.lnk", true, "桌面 1", @"C:\Desktop\微信.lnk"),
            new IconSyncMath.IconCandidate("微信.lnk", true, "桌面 3", @"D:\Store\微信.lnk"),
            new IconSyncMath.IconCandidate("笔记.lnk", false, "桌面 2", @"C:\Desktop\笔记.lnk"),
        };

        var result = IconSyncMath.MergePhysicalIcons(candidates);

        Assert.Equal(2, result.Count);
        var wechat = result.Single(m => m.Name == "微信.lnk");
        Assert.Equal("桌面 1、桌面 3", wechat.DesktopLabel);
        Assert.True(wechat.IsPublic);
        Assert.Equal(@"C:\Desktop\微信.lnk", wechat.SourcePath); // 真实桌面优先
        Assert.False(result.Single(m => m.Name == "笔记.lnk").IsPublic);
    }

    [Fact]
    public void MergePhysicalIcons_TwoUnknownDesktops_ShowsCountAndKeepsFullKeysInDetails()
    {
        const string first = "aabbccdd-1234-4321-8888-111111111111";
        const string second = "aabbccdd-1234-4321-8888-222222222222";
        var candidates = new[]
        {
            new IconSyncMath.IconCandidate("a.lnk", false, "其他桌面", @"D:\Store1\a.lnk", first),
            new IconSyncMath.IconCandidate("a.lnk", false, "其他桌面", @"D:\Store2\a.lnk", second),
        };

        var icon = Assert.Single(IconSyncMath.MergePhysicalIcons(candidates));

        Assert.Equal("其他桌面（2 个）", icon.DesktopLabel);
        Assert.Equal($"{first}、{second}", icon.UnknownDesktopDetails);
        Assert.Equal(new[] { first, second }, icon.DesktopKeys);
        Assert.Equal(@"D:\Store1\a.lnk", icon.SourcePath);
    }

    [Fact]
    public void MergePhysicalIcons_UnknownKeyCaseVariants_DeduplicatesWithinEachSource()
    {
        var candidates = new[]
        {
            new IconSyncMath.IconCandidate("a.lnk", false, "其他桌面", @"C:\Desktop\a.lnk", "key-A"),
            new IconSyncMath.IconCandidate("a.lnk", true, "其他桌面", @"C:\Public\a.lnk", "KEY-A"),
            new IconSyncMath.IconCandidate("a.lnk", false, "其他桌面", @"D:\Store\a.lnk", "KEY-A"),
            new IconSyncMath.IconCandidate("a.lnk", true, "其他桌面", @"D:\Public\a.lnk", "key-B"),
        };

        var icons = IconSyncMath.MergePhysicalIcons(candidates);

        Assert.Equal(2, icons.Count);
        var user = icons.Single(i => !i.IsPublic);
        Assert.Equal("其他桌面", user.DesktopLabel);
        Assert.Equal("key-A", user.UnknownDesktopDetails);
        Assert.Equal(new[] { "key-A" }, user.DesktopKeys);
        Assert.Equal(@"C:\Desktop\a.lnk", user.SourcePath);

        var shared = icons.Single(i => i.IsPublic);
        Assert.Equal("其他桌面（2 个）", shared.DesktopLabel);
        Assert.Equal("KEY-A、key-B", shared.UnknownDesktopDetails);
        Assert.Equal(new[] { "KEY-A", "key-B" }, shared.DesktopKeys);
        Assert.Equal(@"C:\Public\a.lnk", shared.SourcePath);
    }

    [Fact]
    public void MergePhysicalIcons_KnownAndUnknownDesktops_KeepsScanOrderAndFirstUsablePath()
    {
        var candidates = new[]
        {
            new IconSyncMath.IconCandidate("a.lnk", false, "桌面 2", " ", "known-2"),
            new IconSyncMath.IconCandidate("a.lnk", false, "其他桌面", @"D:\Store1\a.lnk", "unknown-B"),
            new IconSyncMath.IconCandidate("a.lnk", false, "桌面 1", @"D:\Store2\a.lnk", "known-1"),
            new IconSyncMath.IconCandidate("a.lnk", false, "其他桌面", @"D:\Store3\a.lnk", "unknown-A"),
        };

        var icon = Assert.Single(IconSyncMath.MergePhysicalIcons(candidates));

        Assert.Equal("桌面 2、其他桌面（2 个）、桌面 1", icon.DesktopLabel);
        Assert.Equal("unknown-B、unknown-A", icon.UnknownDesktopDetails);
        Assert.Equal(new[] { "known-2", "unknown-B", "known-1", "unknown-A" }, icon.DesktopKeys);
        Assert.Equal(@"D:\Store1\a.lnk", icon.SourcePath);
    }

    [Fact]
    public void MergePhysicalIcons_SameNameDifferentSource_KeptSeparate()
    {
        // 用户桌面与公共桌面同名文件必须分成两项（桌面不允许同一目录重名，但来源不同）
        var candidates = new[]
        {
            new IconSyncMath.IconCandidate("readme.txt", false, "桌面 1", @"C:\U\readme.txt"),
            new IconSyncMath.IconCandidate("readme.txt", true, "桌面 1", @"C:\P\readme.txt"),
            new IconSyncMath.IconCandidate("", false, "桌面 1", @"C:\U\.lnk"),
        };

        var result = IconSyncMath.MergePhysicalIcons(candidates);

        Assert.Equal(2, result.Count);
        Assert.Equal(new[] { false, true }, result.Select(m => m.IsPublic).OrderBy(b => b));
    }

    [Fact]
    public void MergePhysicalIcons_DuplicateLabelOnSameDesktop_NotRepeated()
    {
        // 真实桌面与分组文件夹都扫到同一个当前桌面图标时，标签不应重复
        var candidates = new[]
        {
            new IconSyncMath.IconCandidate("a.lnk", false, "桌面 1", @"C:\Desktop\a.lnk"),
            new IconSyncMath.IconCandidate("a.lnk", false, "桌面 1", @"D:\Store\a.lnk"),
        };

        var result = IconSyncMath.MergePhysicalIcons(candidates);

        Assert.Single(result);
        Assert.Equal("桌面 1", result[0].DesktopLabel);
    }

    [Fact]
    public void MergePhysicalIcons_LabelIsPrefixOfAnother_StillAppended()
    {
        // 回归：曾用 labels.Contains(label) 子串判断，"桌面 11".Contains("桌面 1") 为真，
        // 导致 ≥10 个虚拟桌面时 "桌面 1" 被误判为已存在而漏标。必须按 "、" 拆分精确匹配。
        var candidates = new[]
        {
            new IconSyncMath.IconCandidate("a.lnk", false, "桌面 11", @"D:\Store11\a.lnk"),
            new IconSyncMath.IconCandidate("a.lnk", false, "桌面 1", @"C:\Desktop\a.lnk"),
        };

        var result = IconSyncMath.MergePhysicalIcons(candidates);

        Assert.Single(result);
        Assert.Equal("桌面 11、桌面 1", result[0].DesktopLabel);
    }

    [Fact]
    public void MergePhysicalIcons_ExactDuplicateLabel_NotRepeated()
    {
        // 精确重复仍必须去重，避免拆分匹配把原有的去重行为改坏
        var candidates = new[]
        {
            new IconSyncMath.IconCandidate("a.lnk", false, "桌面 11", @"C:\Desktop\a.lnk"),
            new IconSyncMath.IconCandidate("a.lnk", false, "桌面 11", @"D:\Store11\a.lnk"),
            new IconSyncMath.IconCandidate("a.lnk", false, "桌面 1", @"D:\Store1\a.lnk"),
        };

        var result = IconSyncMath.MergePhysicalIcons(candidates);

        Assert.Single(result);
        Assert.Equal("桌面 11、桌面 1", result[0].DesktopLabel);
    }

    [Fact]
    public void ComputeMovePlan_TargetAbsent_CopiesFromSourceDeletesOld()
    {
        var plan = IconSyncMath.ComputeMovePlan(
            new[] { @"C:\Desktop\a.lnk", @"D:\Store1\a.lnk" },
            @"D:\Store2\a.lnk");

        Assert.Equal(@"C:\Desktop\a.lnk", plan.SourcePath);
        Assert.True(plan.NeedsCopy);
        Assert.Equal(2, plan.PathsToDelete.Count);
        Assert.DoesNotContain(@"D:\Store2\a.lnk", plan.PathsToDelete);
    }

    [Fact]
    public void ComputeMovePlan_TargetAlreadyExists_NoCopyKeepTarget()
    {
        var plan = IconSyncMath.ComputeMovePlan(
            new[] { @"C:\Desktop\a.lnk", @"D:\Store1\a.lnk" },
            @"D:\Store1\a.lnk");

        Assert.Equal(@"D:\Store1\a.lnk", plan.SourcePath);
        Assert.False(plan.NeedsCopy);
        Assert.Equal(new[] { @"C:\Desktop\a.lnk" }, plan.PathsToDelete);
    }

    [Fact]
    public void ComputeMovePlan_NoExistingFile_DoesNotCopy()
    {
        var plan = IconSyncMath.ComputeMovePlan(Array.Empty<string>(), @"D:\Store2\a.lnk");

        Assert.False(plan.NeedsCopy);
        Assert.Empty(plan.PathsToDelete);
    }

    [Fact]
    public void SelectUndoBatchIndexes_OneBatch_RestoresWholeBatch()
    {
        // 一次批量删除 15 个：15 条共享批次号，Ctrl+Z 应一次全部恢复
        var batchIds = Enumerable.Repeat<string?>("batch-A", 15).ToList();

        var indexes = IconSyncMath.SelectUndoBatchIndexes(batchIds);

        Assert.Equal(Enumerable.Range(0, 15), indexes);
    }

    [Fact]
    public void SelectUndoBatchIndexes_MultipleBatches_RestoresOnlyTopBatch()
    {
        var batchIds = new string?[] { "old-1", "old-1", "batch-B", "batch-B", "batch-B" };

        var indexes = IconSyncMath.SelectUndoBatchIndexes(batchIds);

        Assert.Equal(new[] { 2, 3, 4 }, indexes);
    }

    [Fact]
    public void SelectUndoBatchIndexes_LegacyNoBatchId_RestoresOnlyTopOne()
    {
        // 旧版撤销记录没有批次号，保持原来的“一次撤销一个”行为
        var batchIds = new string?[] { null, "", null };

        var indexes = IconSyncMath.SelectUndoBatchIndexes(batchIds);

        Assert.Equal(new[] { 2 }, indexes);
    }

    [Fact]
    public void SelectUndoBatchIndexes_EmptyStack_ReturnsEmpty()
    {
        Assert.Empty(IconSyncMath.SelectUndoBatchIndexes(Array.Empty<string?>()));
    }

    [Fact]
    public void ShouldAdoptAsNewIcon_NormalNewFile_Adopts()
    {
        // 用户新放到桌面的文件：未登记、未被占用，应正常纳入
        Assert.True(IconSyncMath.ShouldAdoptAsNewIcon("新建文件.docx", false, false));
    }

    [Fact]
    public void ShouldAdoptAsNewIcon_BlockedByLock_Skips()
    {
        // 回归测试：WPS 等程序占用文件导致切换时没能搬走，
        // 对账时不能把它当作新图标纳入当前桌面（否则同一文件被登记到多个桌面）
        Assert.False(IconSyncMath.ShouldAdoptAsNewIcon("实验报告模板.docx", false, true));
    }

    [Fact]
    public void ShouldAdoptAsNewIcon_AlreadyKnown_Skips()
    {
        // 清单里已有的图标不重复纳入
        Assert.False(IconSyncMath.ShouldAdoptAsNewIcon("已有图标.lnk", true, false));
    }

    [Fact]
    public void ShouldAdoptAsNewIcon_BlankName_Skips()
    {
        Assert.False(IconSyncMath.ShouldAdoptAsNewIcon("", false, false));
        Assert.False(IconSyncMath.ShouldAdoptAsNewIcon("   ", false, false));
    }

    [Theory]
    [InlineData("unknown", "unknown")]
    [InlineData("1234567890abcdef", "12345678")]
    [InlineData("", "-")]
    [InlineData(null, "-")]
    public void ShortKey_NeverThrowsOnShortOrEmptyInput(string? key, string expected)
    {
        Assert.Equal(expected, IconSyncMath.ShortKey(key));
    }

    [Fact]
    public void ResolveAddedIconFileName_ExeBecomesLnkAndHandlesCollisions()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Code.lnk" };

        var resolvedExe = IconSyncMath.ResolveAddedIconFileName(@"C:\Apps\Code.exe", existing.Contains);
        Assert.Equal("Code (2).lnk", resolvedExe);

        var resolvedDoc = IconSyncMath.ResolveAddedIconFileName(@"C:\Docs\notes.txt", existing.Contains);
        Assert.Equal("notes.txt", resolvedDoc);
    }

    [Theory]
    [InlineData("11111111222222223333333344444444", true)]
    [InlineData(" 11111111222222223333333344444444", false)]
    [InlineData("11111111222222223333333344444444 ", false)]
    [InlineData("unknown", false)]
    [InlineData("UNKNOWN", false)]
    [InlineData(" unknown ", false)]
    [InlineData("CON", false)]
    [InlineData("nul", false)]
    [InlineData("COM1.x", false)]
    [InlineData("LPT1", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    public void IsValidDesktopKey_RejectsEmptyAndUnknownSentinel(string? key, bool expected)
    {
        Assert.Equal(expected, IconSyncMath.IsValidDesktopKey(key));
    }

    [Theory]
    [InlineData("desktop-b", null, true)]
    [InlineData("desktop-b", "", true)]
    [InlineData("desktop-b", "desktop-b", true)]
    [InlineData("desktop-b", "DESKTOP-B", true)]
    [InlineData("desktop-b", "desktop-a", false)]
    public void CanMoveOutIcon_BlocksStealingOtherDesktopLockedFile(string desktopKey, string? blockedOwner, bool expected)
    {
        Assert.Equal(expected, IconSyncMath.CanMoveOutIcon(desktopKey, blockedOwner));
    }

    // EnsurePublicSets 的初始化判定回归：只有污染条目（unknown）时不得判定为"已初始化"。
    // 早期版本用 sets.Count > 0 判定，导致合法基准桌面的公共图标清单永远不被建立。
    [Fact]
    public void HasAnyValidDesktopKey_OnlyUnknownPollution_ReturnsFalse()
    {
        Assert.False(IconSyncMath.HasAnyValidDesktopKey(new[] { "unknown" }));
        Assert.False(IconSyncMath.HasAnyValidDesktopKey(new[] { "unknown", " ", null }));
    }

    [Fact]
    public void HasAnyValidDesktopKey_EmptyCollection_ReturnsFalse()
    {
        Assert.False(IconSyncMath.HasAnyValidDesktopKey(Array.Empty<string>()));
    }

    [Fact]
    public void HasAnyValidDesktopKey_ContainsValidKey_ReturnsTrue()
    {
        // 即使混入污染条目，只要存在一个合法 key 就应视为已初始化，避免重复扫描覆盖用户调整。
        Assert.True(IconSyncMath.HasAnyValidDesktopKey(new[] { "unknown", "11111111222222223333333344444444" }));
    }

    [Theory]
    [InlineData(false, "desktop-2", "desktop-3", true)]
    [InlineData(false, "desktop-2", "DESKTOP-2", false)]
    [InlineData(true, "desktop-2", "desktop-3", false)]
    [InlineData(false, "", "desktop-3", false)]
    [InlineData(false, "unknown", "desktop-3", false)]
    [InlineData(false, "desktop-2", "unknown", false)]
    public void NeedsStartupBaselineHandoff_DetectsCleanStartOnNonBaselineDesktop(
        bool recoveredFromCrash, string? baselineKey, string? initialKey, bool expected)
    {
        Assert.Equal(expected, IconSyncMath.NeedsStartupBaselineHandoff(recoveredFromCrash, baselineKey, initialKey));
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public void ShouldMoveOutStaleCrashIcon_PreservesSharedIconOnlyWhenActiveStoreLacksCopy(
        bool isInActiveSet, bool activeStoreHasOwnCopy, bool expected)
    {
        Assert.Equal(expected, IconSyncMath.ShouldMoveOutStaleCrashIcon(isInActiveSet, activeStoreHasOwnCopy));
    }

    [Fact]
    public void ResolveExitBaselineKey_KeepsBaselineWhenLiveOrUnknown_PromotesCurrentWhenDeleted()
    {
        var live = new[] { "desktop-1", "desktop-3" };

        // 原基准仍在系统中：保持不变
        Assert.Equal("desktop-1", IconSyncMath.ResolveExitBaselineKey("desktop-1", "desktop-3", live));
        // 枚举失败（空列表）：保守保持原基准
        Assert.Equal("desktop-2", IconSyncMath.ResolveExitBaselineKey("desktop-2", "desktop-3", Array.Empty<string>()));
        // 原基准 desktop-2 已被用户删除：升级为当前有效桌面 desktop-3
        Assert.Equal("desktop-3", IconSyncMath.ResolveExitBaselineKey("desktop-2", "desktop-3", live));
        // 原基准与当前均不在列表时，退回首个存活桌面
        Assert.Equal("desktop-1", IconSyncMath.ResolveExitBaselineKey("desktop-2", "unknown", live));
    }

    [Theory]
    [InlineData("normal.lnk", true)]
    [InlineData("带空格 名称.docx", true)]
    [InlineData("CONSOLE.lnk", true)]
    [InlineData("trailing.", false)]
    [InlineData("trailing ", false)]
    [InlineData("CON", false)]
    [InlineData("con.txt", false)]
    [InlineData("NUL.lnk", false)]
    [InlineData("COM1.log", false)]
    [InlineData("../evil.lnk", false)]
    [InlineData("dir\\evil.lnk", false)]
    [InlineData("..", false)]
    [InlineData("", false)]
    public void IsSafeIconFileName_RejectsWin32AliasesAndDeviceNames(string? name, bool expected)
    {
        Assert.Equal(expected, IconSyncMath.IsSafeIconFileName(name));
    }

    [Fact]
    public void MergePhysicalIcons_UsesProvidedLabelSeparator()
    {
        var candidates = new[]
        {
            new IconSyncMath.IconCandidate("app.lnk", false, "Desktop 1", @"D://Store1//app.lnk", "key-1"),
            new IconSyncMath.IconCandidate("app.lnk", false, "Desktop 2", @"D://Store2//app.lnk", "key-2"),
        };

        var icon = Assert.Single(IconSyncMath.MergePhysicalIcons(
            candidates, "Other Desktop", "{0} ({1})", ", "));

        Assert.Equal("Desktop 1, Desktop 2", icon.DesktopLabel);
    }

    [Fact]
    public void MergePhysicalIcons_LocalizedUnknownDesktopLabel_StillCollectsKeysAndCount()
    {
        var candidates = new[]
        {
            new IconSyncMath.IconCandidate("a.lnk", false, "Other Desktop", @"D://Store1//a.lnk", "key-1"),
            new IconSyncMath.IconCandidate("a.lnk", false, "Other Desktop", @"D://Store2//a.lnk", "key-2"),
        };

        var icon = Assert.Single(IconSyncMath.MergePhysicalIcons(candidates, "Other Desktop", "{0} ({1})"));

        Assert.Equal("Other Desktop (2)", icon.DesktopLabel);
        Assert.Equal("key-1、key-2", icon.UnknownDesktopDetails);
    }
}
