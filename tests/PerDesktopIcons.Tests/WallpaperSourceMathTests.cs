using PerDesktopIcons.Models;
using Xunit;

namespace PerDesktopIcons.Tests;

public class WallpaperSourceMathTests
{
    [Theory]
    [InlineData(5, "zh-CN", "https://www.bing.com/HPImageArchive.aspx?format=js&idx=0&n=5&mkt=zh-CN")]
    [InlineData(1, "en-US", "https://www.bing.com/HPImageArchive.aspx?format=js&idx=0&n=1&mkt=en-US")]
    public void BingArchiveUrl_BuildsCorrectUrl(int count, string market, string expected)
    {
        Assert.Equal(expected, WallpaperSourceMath.BingArchiveUrl(count, market));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-3, 1)]
    [InlineData(99, 8)]
    public void BingArchiveUrl_ClampsCount(int count, int expectedCount)
    {
        var url = WallpaperSourceMath.BingArchiveUrl(count);
        Assert.Contains($"n={expectedCount}", url);
    }

    [Fact]
    public void BingArchiveUrl_EmptyMarket_DefaultsToZhCN()
    {
        Assert.Contains("mkt=zh-CN", WallpaperSourceMath.BingArchiveUrl(5, ""));
    }

    [Theory]
    [InlineData(7, "idx=7")]
    [InlineData(0, "idx=0")]
    [InlineData(-5, "idx=0")]
    public void BingArchiveUrl_WithOffset_UsesIdx(int offset, string expected)
    {
        var url = WallpaperSourceMath.BingArchiveUrl(8, offset: offset);
        Assert.Contains(expected, url);
        Assert.Contains("n=8", url);
    }

    [Fact]
    public void BingFullUrl_RelativePath_PrependsHost()
    {
        Assert.Equal(
            "https://www.bing.com/th?id=OHR.Test.jpg",
            WallpaperSourceMath.BingFullUrl("/th?id=OHR.Test.jpg"));
    }

    [Fact]
    public void BingFullUrl_RelativeWithoutSlash_PrependsSlash()
    {
        Assert.Equal(
            "https://www.bing.com/th?id=x",
            WallpaperSourceMath.BingFullUrl("th?id=x"));
    }

    [Theory]
    [InlineData("https://example.com/a.jpg")]
    [InlineData("http://example.com/a.jpg")]
    public void BingFullUrl_AbsoluteUrl_Unchanged(string url)
    {
        Assert.Equal(url, WallpaperSourceMath.BingFullUrl(url));
    }

    [Fact]
    public void BingFullUrl_Empty_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, WallpaperSourceMath.BingFullUrl(""));
    }

    [Fact]
    public void BingCacheFileName_UsesDateAndSanitizedTitle()
    {
        var name = WallpaperSourceMath.BingCacheFileName("20261130", "滑移中的 斯凯岛");
        Assert.StartsWith("bing_20261130_", name);
        Assert.EndsWith(".jpg", name);
        Assert.DoesNotContain(" ", name);
    }

    [Fact]
    public void BingCacheFileName_InvalidChars_Removed()
    {
        var name = WallpaperSourceMath.BingCacheFileName("20261130", "a/b\\c:d*e");
        foreach (var c in Path.GetInvalidFileNameChars())
        {
            Assert.DoesNotContain(c, name);
        }
    }

    [Fact]
    public void BingCacheFileName_EmptyTitle_UsesFallback()
    {
        var name = WallpaperSourceMath.BingCacheFileName("", "");
        Assert.StartsWith("bing_unknown_wallpaper", name);
    }

    [Fact]
    public void BingCacheFileName_LongTitle_Truncated()
    {
        var name = WallpaperSourceMath.BingCacheFileName("20261130", new string('a', 200));
        // bing_ (5) + 8 + _ (1) + 40 + .jpg (4) = 58
        Assert.True(name.Length <= 58, $"实际长度 {name.Length}");
    }

    [Fact]
    public void SelectCacheFilesToPrune_PreservesAssignedWallpapersEvenWhenOldest()
    {
        var files = new[]
        {
            @"D:\PerDesktopIcons\Wallpapers\Bing\bing_5.jpg",
            @"D:\PerDesktopIcons\Wallpapers\Bing\bing_4.jpg",
            @"D:\PerDesktopIcons\Wallpapers\Bing\bing_3.jpg",
            @"D:\PerDesktopIcons\Wallpapers\Bing\bing_2.jpg",
            @"D:\PerDesktopIcons\Wallpapers\Bing\bing_1.jpg",
        };
        var protectedPaths = new[] { @"d:\perdesktopicons\wallpapers\bing\bing_1.jpg" };

        var toDelete = WallpaperSourceMath.SelectCacheFilesToPrune(files, maxCount: 2, protectedPaths);

        Assert.DoesNotContain(files[4], toDelete);
        Assert.Equal(new[] { files[2], files[3] }, toDelete);
    }
}
