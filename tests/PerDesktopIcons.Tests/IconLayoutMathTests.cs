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

    // ---- FindUnpositioned：位置还原的"完成判定"核心 ----

    [Fact]
    public void FindUnpositioned_AllAtTarget_ReturnsEmpty()
    {
        var targets = new Dictionary<string, (int, int)>
        {
            ["a.lnk"] = (21, 149),
            ["b.lnk"] = (136, 149),
        };
        var observed = new Dictionary<string, (int, int)>(targets);

        Assert.Empty(IconLayoutMath.FindUnpositioned(targets, observed));
    }

    [Fact]
    public void FindUnpositioned_LateIconAbsentFromView_IsCounted()
    {
        // 关键回归：迟到的图标还没出现在桌面视图里，必须算"未到位"。
        // 若漏掉它，调用方会误判全部到位而提前结束，随后 Explorer 把它放到默认槽位 → 乱序。
        var targets = new Dictionary<string, (int, int)>
        {
            ["a.lnk"] = (21, 149),
            ["late.lnk"] = (136, 149),
        };
        var observed = new Dictionary<string, (int, int)>
        {
            ["a.lnk"] = (21, 149),   // 已到位
            // late.lnk 未出现
        };

        var result = IconLayoutMath.FindUnpositioned(targets, observed);
        Assert.Equal(new[] { "late.lnk" }, result);
    }

    [Fact]
    public void FindUnpositioned_WrongCoordinate_IsCounted()
    {
        var targets = new Dictionary<string, (int, int)> { ["a.lnk"] = (21, 149) };
        var observed = new Dictionary<string, (int, int)> { ["a.lnk"] = (21, 590) };

        Assert.Equal(new[] { "a.lnk" }, IconLayoutMath.FindUnpositioned(targets, observed));
    }

    [Fact]
    public void FindUnpositioned_Mixed_ReturnsOnlyUnpositionedInTargetOrder()
    {
        var targets = new Dictionary<string, (int, int)>
        {
            ["ok.lnk"] = (21, 2),
            ["late.lnk"] = (136, 149),
            ["wrong.lnk"] = (21, 590),
            ["ok2.lnk"] = (251, 296),
        };
        var observed = new Dictionary<string, (int, int)>
        {
            ["ok.lnk"] = (21, 2),
            ["wrong.lnk"] = (21, 443),
            ["ok2.lnk"] = (251, 296),
            ["extra.lnk"] = (0, 0), // 视图里多出的项不在目标里，应忽略
        };

        Assert.Equal(
            new[] { "late.lnk", "wrong.lnk" },
            IconLayoutMath.FindUnpositioned(targets, observed));
    }

    [Fact]
    public void FindUnpositioned_EmptyTargets_ReturnsEmpty()
    {
        Assert.Empty(IconLayoutMath.FindUnpositioned(
            new Dictionary<string, (int, int)>(),
            new Dictionary<string, (int, int)> { ["x.lnk"] = (0, 0) }));
    }

    // ---- 虚拟项 key：回收站/此电脑等，避免与真实文件名冲突 ----

    [Fact]
    public void VirtualKey_RoundTrips()
    {
        var key = IconLayoutMath.VirtualKey("回收站");
        Assert.True(IconLayoutMath.IsVirtualKey(key));
    }

    [Fact]
    public void IsVirtualKey_RealFileName_False()
    {
        Assert.False(IconLayoutMath.IsVirtualKey("回收站.lnk"));
        Assert.False(IconLayoutMath.IsVirtualKey("微信.lnk"));
        Assert.False(IconLayoutMath.IsVirtualKey(""));
    }

    [Fact]
    public void VirtualKey_DifferentNames_DifferentKeys()
    {
        Assert.NotEqual(IconLayoutMath.VirtualKey("回收站"), IconLayoutMath.VirtualKey("此电脑"));
    }
}
