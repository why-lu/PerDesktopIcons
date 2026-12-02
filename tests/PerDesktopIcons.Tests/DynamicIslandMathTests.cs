using PerDesktopIcons.Models;
using Xunit;

namespace PerDesktopIcons.Tests;

/// <summary>灵动岛推送内容的纯逻辑测试。</summary>
public sealed class DynamicIslandMathTests
{
    [Fact]
    public void BuildTitle_ShowsDesktopAndIconCount()
    {
        Assert.Equal("桌面 2 · 12 个图标", DynamicIslandMath.BuildTitle(2, 12));
        Assert.Equal("桌面 1 · 0 个图标", DynamicIslandMath.BuildTitle(1, 0));
    }

    [Fact]
    public void BuildTitle_NegativeValues_Clamped()
    {
        Assert.Equal("桌面 1 · 0 个图标", DynamicIslandMath.BuildTitle(0, -5));
    }

    [Fact]
    public void PushUrl_UsesLoopbackAndPort()
    {
        Assert.Equal("http://127.0.0.1:9840/v1/island/push", DynamicIslandMath.PushUrl(9840));
        Assert.Equal("http://127.0.0.1:1234/v1/island/push", DynamicIslandMath.PushUrl(1234));
    }

    [Fact]
    public void PushUrl_InvalidPort_FallsBackToDefault()
    {
        Assert.Equal("http://127.0.0.1:9840/v1/island/push", DynamicIslandMath.PushUrl(0));
        Assert.Equal("http://127.0.0.1:9840/v1/island/push", DynamicIslandMath.PushUrl(70000));
    }

    [Fact]
    public void HealthUrl_UsesLoopbackAndPort()
    {
        Assert.Equal("http://127.0.0.1:9840/v1/health", DynamicIslandMath.HealthUrl(9840));
    }
}
