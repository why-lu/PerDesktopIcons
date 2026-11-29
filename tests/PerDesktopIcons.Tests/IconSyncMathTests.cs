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
}
