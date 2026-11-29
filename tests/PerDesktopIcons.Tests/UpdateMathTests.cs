using PerDesktopIcons.Models;
using Xunit;

namespace PerDesktopIcons.Tests;

/// <summary>版本比较的回归测试：确保带 v 前缀的 tag 能正确判断是否比当前版本新。</summary>
public sealed class UpdateMathTests
{
    [Theory]
    [InlineData("v1.0.2", "1.0.1", true)]   // 新版本
    [InlineData("v1.0.1", "1.0.1", false)]  // 相同
    [InlineData("v1.0.0", "1.0.1", false)]  // 旧版本
    [InlineData("1.1.0", "1.0.9", true)]    // 次版本升级
    [InlineData("V2.0.0", "1.9.9", true)]   // 大写 V 前缀
    [InlineData("v1.0.10", "1.0.9", true)]  // 修订号数值比较，不是字符串
    public void IsNewer_ComparesCorrectly(string latest, string current, bool expected)
    {
        Assert.Equal(expected, UpdateMath.IsNewer(latest, current));
    }

    [Theory]
    [InlineData("", "1.0.1")]
    [InlineData("not-a-version", "1.0.1")]
    [InlineData("1.0.2", "")]
    public void IsNewer_InvalidVersion_ReturnsFalse(string latest, string current)
    {
        // 异常数据不应误报“有新版本”
        Assert.False(UpdateMath.IsNewer(latest, current));
    }

    [Fact]
    public void NormalizeVersion_StripsVPrefix()
    {
        Assert.Equal("1.0.2", UpdateMath.NormalizeVersion("v1.0.2"));
        Assert.Equal("1.0.2", UpdateMath.NormalizeVersion("V1.0.2"));
        Assert.Equal("1.0.2", UpdateMath.NormalizeVersion(" 1.0.2 "));
        Assert.Equal("1.0.2", UpdateMath.NormalizeVersion("1.0.2"));
    }
}
