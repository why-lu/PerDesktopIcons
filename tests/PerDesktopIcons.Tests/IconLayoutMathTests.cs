using PerDesktopIcons.Models;
using Xunit;

namespace PerDesktopIcons.Tests;

/// <summary>
/// 图标布局纯逻辑单元测试：槽位→网格坐标、位置合法性、去重键。
/// 这些是跨桌面切换时决定图标位置的核心计算，出错会导致乱序或图标跑到屏幕外。
/// </summary>
public sealed class IconLayoutMathTests
{
    [Theory]
    [InlineData(0, 24, 24)]
    [InlineData(1, 120, 24)]
    [InlineData(7, 696, 24)]
    [InlineData(8, 24, 136)]     // 第 2 行开头
    [InlineData(9, 120, 136)]
    [InlineData(16, 24, 248)]    // 第 3 行开头
    public void GridFor_ReturnsExpectedCoordinates(int slot, int expectedX, int expectedY)
    {
        var (x, y) = IconLayoutMath.GridFor(slot);
        Assert.Equal(expectedX, x);
        Assert.Equal(expectedY, y);
    }

    [Fact]
    public void GridFor_NegativeSlot_ClampsToFirstCell()
    {
        // 负槽位是异常输入（例如配置损坏），必须退化为第一个格子，不能产生负坐标
        var (x, y) = IconLayoutMath.GridFor(-1);
        Assert.Equal(IconLayoutMath.GridOriginX, x);
        Assert.Equal(IconLayoutMath.GridOriginY, y);
    }

    [Fact]
    public void GridFor_LargeSlot_StillOnGrid()
    {
        // 大槽位（例如 100 个图标）仍应落在合法网格点上
        var (x, y) = IconLayoutMath.GridFor(100);
        Assert.True(x >= 0 && y >= 0);
        Assert.Equal(0, (x - IconLayoutMath.GridOriginX) % IconLayoutMath.GridStepX);
        Assert.Equal(0, (y - IconLayoutMath.GridOriginY) % IconLayoutMath.GridStepY);
    }

    [Theory]
    [InlineData(24, 24, true)]
    [InlineData(0, 0, true)]       // 左上角合法
    [InlineData(1920, 1080, true)] // 大坐标合法
    [InlineData(-32000, -32000, false)] // Explorer 最小化哨兵值
    [InlineData(24, -32000, false)]
    [InlineData(-20000, 24, false)]
    public void IsPositionValid_HandlesSentinelValues(int x, int y, bool expected)
    {
        Assert.Equal(expected, IconLayoutMath.IsPositionValid(x, y));
    }

    [Fact]
    public void DedupeKey_DistinguishesUserAndPublic()
    {
        // 用户桌面和公共桌面可能有同名文件，去重键必须区分来源
        var user = IconLayoutMath.DedupeKey(false, "微信.lnk");
        var pub = IconLayoutMath.DedupeKey(true, "微信.lnk");
        Assert.NotEqual(user, pub);
        Assert.StartsWith("U|", user);
        Assert.StartsWith("P|", pub);
    }

    [Fact]
    public void DedupeKey_SameSourceAndName_Matches()
    {
        Assert.Equal(
            IconLayoutMath.DedupeKey(false, "a.lnk"),
            IconLayoutMath.DedupeKey(false, "a.lnk"));
    }
}
