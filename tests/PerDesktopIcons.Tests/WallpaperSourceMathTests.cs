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

    [Fact]
    public void ResolveSwitchPlan_StaticWallpaperWhileBothDynamicRunning_ClosesBothWeAndLively()
    {
        var plan = WallpaperSourceMath.ResolveSwitchPlan(
            enableWe: true,
            wePath: null,
            enableLively: true,
            livelyPath: null,
            enableStatic: true,
            staticPath: @"D:\Bing\bing_today.jpg",
            originalStaticWallpaper: @"C:\Windows\Web\Wallpaper\img0.jpg",
            originalWeWallpaper: @"D:\WE\scene.pkg",
            originalLivelyWallpaper: @"D:\Lively\fluid",
            isWeRunning: true,
            weSuppressedByUs: false,
            weControlledByUs: false,
            isLivelyRunning: true,
            livelySuppressedByUs: false,
            livelyControlledByUs: false);

        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Close, plan.WeAction);
        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Close, plan.LivelyAction);
        Assert.Equal(@"D:\Bing\bing_today.jpg", plan.StaticWallpaperPath);
    }

    [Fact]
    public void ResolveSwitchPlan_StaticToStaticAlreadySuppressed_SkipsDuplicateCloseUnlessForced()
    {
        var normal = WallpaperSourceMath.ResolveSwitchPlan(
            enableWe: true,
            wePath: null,
            enableLively: true,
            livelyPath: null,
            enableStatic: true,
            staticPath: @"C:\Windows\Web\Wallpaper\img1.jpg",
            originalStaticWallpaper: @"C:\Windows\Web\Wallpaper\img0.jpg",
            originalWeWallpaper: @"D:\WE\scene.pkg",
            originalLivelyWallpaper: @"D:\Lively\fluid",
            isWeRunning: true,
            weSuppressedByUs: true,
            weControlledByUs: false,
            isLivelyRunning: true,
            livelySuppressedByUs: true,
            livelyControlledByUs: false,
            forceCloseDynamic: false);

        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.None, normal.WeAction);
        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.None, normal.LivelyAction);
        Assert.Equal(@"C:\Windows\Web\Wallpaper\img1.jpg", normal.StaticWallpaperPath);

        var forced = WallpaperSourceMath.ResolveSwitchPlan(
            enableWe: true,
            wePath: null,
            enableLively: true,
            livelyPath: null,
            enableStatic: true,
            staticPath: @"C:\Windows\Web\Wallpaper\img1.jpg",
            originalStaticWallpaper: @"C:\Windows\Web\Wallpaper\img0.jpg",
            originalWeWallpaper: @"D:\WE\scene.pkg",
            originalLivelyWallpaper: @"D:\Lively\fluid",
            isWeRunning: true,
            weSuppressedByUs: true,
            weControlledByUs: false,
            isLivelyRunning: true,
            livelySuppressedByUs: true,
            livelyControlledByUs: false,
            forceCloseDynamic: true);

        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Close, forced.WeAction);
        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Close, forced.LivelyAction);
    }

    [Fact]
    public void ResolveSwitchPlan_StaticWallpaperWhenNoDynamicRunning_DoesNotTouchEngines()
    {
        var plan = WallpaperSourceMath.ResolveSwitchPlan(
            enableWe: false,
            wePath: null,
            enableLively: false,
            livelyPath: null,
            enableStatic: true,
            staticPath: @"D:\Bing\bing_today.jpg",
            originalStaticWallpaper: @"C:\Windows\Web\Wallpaper\img0.jpg",
            originalWeWallpaper: null,
            originalLivelyWallpaper: null,
            isWeRunning: false,
            weSuppressedByUs: false,
            weControlledByUs: false,
            isLivelyRunning: false,
            livelySuppressedByUs: false,
            livelyControlledByUs: false);

        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.None, plan.WeAction);
        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.None, plan.LivelyAction);
        Assert.Equal(@"D:\Bing\bing_today.jpg", plan.StaticWallpaperPath);
    }

    [Fact]
    public void ResolveSwitchPlan_SwitchToWeWhileLivelyRunning_ClosesLivelyAndOpensWe()
    {
        var plan = WallpaperSourceMath.ResolveSwitchPlan(
            enableWe: true,
            wePath: @"D:\WE\desktop1\scene.pkg",
            enableLively: true,
            livelyPath: null,
            enableStatic: true,
            staticPath: null,
            originalStaticWallpaper: @"C:\Windows\Web\Wallpaper\img0.jpg",
            originalWeWallpaper: @"D:\WE\orig\scene.pkg",
            originalLivelyWallpaper: @"D:\Lively\orig",
            isWeRunning: true,
            weSuppressedByUs: true,
            weControlledByUs: false,
            isLivelyRunning: true,
            livelySuppressedByUs: false,
            livelyControlledByUs: true);

        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Open, plan.WeAction);
        Assert.Equal(@"D:\WE\desktop1\scene.pkg", plan.WeWallpaperPath);
        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Close, plan.LivelyAction);
        Assert.Null(plan.StaticWallpaperPath);
    }

    [Fact]
    public void ResolveSwitchPlan_SwitchToLivelyWhileWeRunning_ClosesWeAndOpensLively()
    {
        var plan = WallpaperSourceMath.ResolveSwitchPlan(
            enableWe: true,
            wePath: null,
            enableLively: true,
            livelyPath: @"D:\Lively\fluid",
            enableStatic: true,
            staticPath: null,
            originalStaticWallpaper: null,
            originalWeWallpaper: @"D:\WE\orig\scene.pkg",
            originalLivelyWallpaper: @"D:\Lively\orig",
            isWeRunning: true,
            weSuppressedByUs: false,
            weControlledByUs: true,
            isLivelyRunning: true,
            livelySuppressedByUs: true,
            livelyControlledByUs: false);

        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Close, plan.WeAction);
        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Open, plan.LivelyAction);
        Assert.Equal(@"D:\Lively\fluid", plan.LivelyWallpaperPath);
    }

    [Fact]
    public void ResolveSwitchPlan_UnassignedDesktopAfterSuppressingWe_RestoresOriginalWeAndClosesActiveLively()
    {
        var plan = WallpaperSourceMath.ResolveSwitchPlan(
            enableWe: false,
            wePath: null,
            enableLively: false,
            livelyPath: null,
            enableStatic: true,
            staticPath: null,
            originalStaticWallpaper: @"C:\Windows\Web\Wallpaper\img0.jpg",
            originalWeWallpaper: @"D:\WE\orig\scene.pkg",
            originalLivelyWallpaper: @"D:\Lively\orig",
            isWeRunning: true,
            weSuppressedByUs: true,
            weControlledByUs: false,
            isLivelyRunning: true,
            livelySuppressedByUs: false,
            livelyControlledByUs: true);

        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Open, plan.WeAction);
        Assert.Equal(@"D:\WE\orig\scene.pkg", plan.WeWallpaperPath);
        Assert.True(plan.IsRestoringOriginalWe);
        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Close, plan.LivelyAction);
        Assert.Equal(@"C:\Windows\Web\Wallpaper\img0.jpg", plan.StaticWallpaperPath);
    }

    [Fact]
    public void ResolveSwitchPlan_UnassignedDesktopAfterSuppressingLivelyOnly_RestoresOriginalLively()
    {
        var plan = WallpaperSourceMath.ResolveSwitchPlan(
            enableWe: false,
            wePath: null,
            enableLively: false,
            livelyPath: null,
            enableStatic: true,
            staticPath: null,
            originalStaticWallpaper: @"C:\Windows\Web\Wallpaper\img0.jpg",
            originalWeWallpaper: null,
            originalLivelyWallpaper: @"D:\Lively\orig",
            isWeRunning: false,
            weSuppressedByUs: false,
            weControlledByUs: false,
            isLivelyRunning: true,
            livelySuppressedByUs: true,
            livelyControlledByUs: false);

        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.None, plan.WeAction);
        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Open, plan.LivelyAction);
        Assert.Equal(@"D:\Lively\orig", plan.LivelyWallpaperPath);
        Assert.True(plan.IsRestoringOriginalLively);
        Assert.Equal(@"C:\Windows\Web\Wallpaper\img0.jpg", plan.StaticWallpaperPath);
    }

    [Fact]
    public void ResolveSwitchPlan_ClearedWeDesktopWithNoOriginalWe_ClosesWeToReturnSystemDefault()
    {
        var plan = WallpaperSourceMath.ResolveSwitchPlan(
            enableWe: true,
            wePath: null,
            enableLively: false,
            livelyPath: null,
            enableStatic: true,
            staticPath: null,
            originalStaticWallpaper: @"C:\Windows\Web\Wallpaper\img0.jpg",
            originalWeWallpaper: null,
            originalLivelyWallpaper: null,
            isWeRunning: true,
            weSuppressedByUs: false,
            weControlledByUs: true,
            isLivelyRunning: false,
            livelySuppressedByUs: false,
            livelyControlledByUs: false);

        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Close, plan.WeAction);
        Assert.Equal(@"C:\Windows\Web\Wallpaper\img0.jpg", plan.StaticWallpaperPath);
    }

    [Fact]
    public void ParseFrameRustCurrentWallpaper_ReadsDefaultThenFirstMonitor()
    {
        var withDefault = """
            {"monitors":{"default":{"wallpaper_path":"D:/wp/default"},"D1":{"wallpaper_path":"D:/wp/d1"}}}
            """;
        var firstOnly = """
            {"monitors":{"D1":{"wallpaper_path":"D:/wp/d1"}}}
            """;
        Assert.Equal(@"D:/wp/default", WallpaperSourceMath.ParseFrameRustCurrentWallpaper(withDefault));
        Assert.Equal(@"D:/wp/d1", WallpaperSourceMath.ParseFrameRustCurrentWallpaper(firstOnly));
        Assert.Null(WallpaperSourceMath.ParseFrameRustCurrentWallpaper("{not-json"));
        Assert.Null(WallpaperSourceMath.ParseFrameRustCurrentWallpaper("""{"monitors":{}}"""));
    }

    [Fact]
    public void BuildFrameRustWorkerArguments_UsesAllDisplaysOrExplicitMonitor()
    {
        var all = WallpaperSourceMath.BuildFrameRustWorkerArguments(@"D:/wp/scene", "default", "per_monitor");
        Assert.Equal(new[] { "run-wallpaper", @"D:/wp/scene", "--no-tray", "--all-displays" }, all);

        var span = WallpaperSourceMath.BuildFrameRustWorkerArguments(@"D:/wp/scene", "default", "span");
        Assert.Equal(new[] { "run-wallpaper", @"D:/wp/scene", "--no-tray", "--all-displays", "--span" }, span);

        var monitor = WallpaperSourceMath.BuildFrameRustWorkerArguments(@"D:/wp/scene", "DISPLAY1", "per_monitor");
        Assert.Equal(new[] { "run-wallpaper", @"D:/wp/scene", "--no-tray", "--monitor", "DISPLAY1" }, monitor);
    }

    [Fact]
    public void BuildFrameRustWorkerArguments_AppendsReadyEventLast()
    {
        // 回归：桌面上存在最大化/全屏窗口时 frame-rust 会暂停渲染，必须像 frame-rust 管理器那样传 --ready-event，
        // 让 worker 以隐藏窗口启动、首帧画完先显示再暂停；否则 worker 永远不绘制首帧，点击壁纸桌面不会切换。
        var args = WallpaperSourceMath.BuildFrameRustWorkerArguments(
            @"D:/wp/scene", "default", "per_monitor", "Local\\PerDesktopIcons-frame-rust-ready-1-1");
        Assert.Equal(
            new[]
            {
                "run-wallpaper", @"D:/wp/scene", "--no-tray", "--all-displays",
                "--ready-event", "Local\\PerDesktopIcons-frame-rust-ready-1-1",
            },
            args);

        var blank = WallpaperSourceMath.BuildFrameRustWorkerArguments(@"D:/wp/scene", "default", "per_monitor", "   ");
        Assert.DoesNotContain("--ready-event", blank);
    }

    [Fact]
    public void ResolveSwitchPlan_FrameRustTarget_ClosesWeAndLivelyThenOpensFrameRust()
    {
        var plan = WallpaperSourceMath.ResolveSwitchPlan(
            enableWe: true, wePath: null,
            enableLively: true, livelyPath: null,
            enableStatic: true, staticPath: @"C:/Windows/Web/Wallpaper/img0.jpg",
            originalStaticWallpaper: @"C:/Windows/Web/Wallpaper/img0.jpg",
            originalWeWallpaper: @"D:/WE/orig/scene.pkg",
            originalLivelyWallpaper: @"D:/Lively/orig",
            isWeRunning: true, weSuppressedByUs: false, weControlledByUs: false,
            isLivelyRunning: true, livelySuppressedByUs: false, livelyControlledByUs: false,
            forceCloseDynamic: false,
            enableFrameRust: true, frameRustPath: @"D:/Steam/workshop/431960/3719111841",
            originalFrameRustWallpaper: @"D:/Steam/workshop/431960/orig",
            isFrameRustRunning: true, frameRustSuppressedByUs: true, frameRustControlledByUs: false);

        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Close, plan.WeAction);
        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Close, plan.LivelyAction);
        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Open, plan.FrameRustAction);
        Assert.Equal(@"D:/Steam/workshop/431960/3719111841", plan.FrameRustWallpaperPath);
        Assert.Null(plan.StaticWallpaperPath);
    }

    [Fact]
    public void ResolveSwitchPlan_StaticWhileFrameRustRunning_ClosesFrameRust()
    {
        var plan = WallpaperSourceMath.ResolveSwitchPlan(
            enableWe: false, wePath: null,
            enableLively: false, livelyPath: null,
            enableStatic: true, staticPath: @"D:/Bing/today.jpg",
            originalStaticWallpaper: null, originalWeWallpaper: null, originalLivelyWallpaper: null,
            isWeRunning: false, weSuppressedByUs: false, weControlledByUs: false,
            isLivelyRunning: false, livelySuppressedByUs: false, livelyControlledByUs: false,
            forceCloseDynamic: false,
            enableFrameRust: true, frameRustPath: null,
            originalFrameRustWallpaper: @"D:/frame/orig",
            isFrameRustRunning: true, frameRustSuppressedByUs: false, frameRustControlledByUs: false);

        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Close, plan.FrameRustAction);
        Assert.Equal(@"D:/Bing/today.jpg", plan.StaticWallpaperPath);
    }

    [Fact]
    public void ResolveSwitchPlan_UnassignedDesktopAfterTouchingFrameRust_RestoresOriginalFrameRust()
    {
        var plan = WallpaperSourceMath.ResolveSwitchPlan(
            enableWe: false, wePath: null,
            enableLively: false, livelyPath: null,
            enableStatic: true, staticPath: null,
            originalStaticWallpaper: @"C:/Windows/Web/Wallpaper/img0.jpg",
            originalWeWallpaper: null, originalLivelyWallpaper: null,
            isWeRunning: false, weSuppressedByUs: false, weControlledByUs: false,
            isLivelyRunning: false, livelySuppressedByUs: false, livelyControlledByUs: false,
            forceCloseDynamic: false,
            enableFrameRust: false, frameRustPath: null,
            originalFrameRustWallpaper: @"D:/frame/orig",
            isFrameRustRunning: false, frameRustSuppressedByUs: false, frameRustControlledByUs: true);

        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Open, plan.FrameRustAction);
        Assert.Equal(@"D:/frame/orig", plan.FrameRustWallpaperPath);
        Assert.True(plan.IsRestoringOriginalFrameRust);
        Assert.Equal(@"C:/Windows/Web/Wallpaper/img0.jpg", plan.StaticWallpaperPath);
    }

    [Fact]
    public void ResolveSwitchPlan_WeTarget_ClosesFrameRustToo()
    {
        var plan = WallpaperSourceMath.ResolveSwitchPlan(
            enableWe: true, wePath: @"D:/WE/scene.pkg",
            enableLively: false, livelyPath: null,
            enableStatic: false, staticPath: null,
            originalStaticWallpaper: null, originalWeWallpaper: null, originalLivelyWallpaper: null,
            isWeRunning: false, weSuppressedByUs: false, weControlledByUs: false,
            isLivelyRunning: false, livelySuppressedByUs: false, livelyControlledByUs: false,
            forceCloseDynamic: false,
            enableFrameRust: false, frameRustPath: null,
            originalFrameRustWallpaper: null,
            isFrameRustRunning: true, frameRustSuppressedByUs: false, frameRustControlledByUs: false);

        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Open, plan.WeAction);
        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Close, plan.FrameRustAction);
    }

    [Fact]
    public void BingCacheFileName_SanitizesDateAndNeverEscapesCacheDirectory()
    {
        var name = WallpaperSourceMath.BingCacheFileName("../../2026:11/30", "标题");
        Assert.Equal(Path.GetFileName(name), name);
        Assert.StartsWith("bing_", name);
        Assert.DoesNotContain("..", name);
        foreach (var c in Path.GetInvalidFileNameChars())
        {
            Assert.DoesNotContain(c, name);
        }
    }

    [Fact]
    public void ParseFrameRustCurrentWallpaper_PrefersConfiguredMonitorThenDefault()
    {
        var json = """
            {"monitors":{"default":{"wallpaper_path":"D:/wp/default"},"DISPLAY2":{"wallpaper_path":"D:/wp/d2"}}}
            """;
        Assert.Equal(@"D:/wp/d2", WallpaperSourceMath.ParseFrameRustCurrentWallpaper(json, "display2"));
        Assert.Equal(@"D:/wp/default", WallpaperSourceMath.ParseFrameRustCurrentWallpaper(json, "DISPLAY9"));
        Assert.Equal(@"D:/wp/default", WallpaperSourceMath.ParseFrameRustCurrentWallpaper(json));
    }

    [Fact]
    public void ResolveSwitchPlan_FrameRustControlledWithoutOriginal_ClosesOrphanWorkerInsteadOfLaunching()
    {
        var plan = WallpaperSourceMath.ResolveSwitchPlan(
            enableWe: false, wePath: null,
            enableLively: false, livelyPath: null,
            enableStatic: true, staticPath: null,
            originalStaticWallpaper: @"C:/Windows/Web/Wallpaper/img0.jpg",
            originalWeWallpaper: null, originalLivelyWallpaper: null,
            isWeRunning: false, weSuppressedByUs: false, weControlledByUs: false,
            isLivelyRunning: false, livelySuppressedByUs: false, livelyControlledByUs: false,
            forceCloseDynamic: false,
            enableFrameRust: false, frameRustPath: null,
            originalFrameRustWallpaper: null,
            isFrameRustRunning: true, frameRustSuppressedByUs: false, frameRustControlledByUs: true);

        Assert.Equal(WallpaperSourceMath.DynamicWallpaperAction.Close, plan.FrameRustAction);
        Assert.Null(plan.FrameRustWallpaperPath);
        Assert.False(plan.IsRestoringOriginalFrameRust);
        Assert.Equal(@"C:/Windows/Web/Wallpaper/img0.jpg", plan.StaticWallpaperPath);
    }

    [Fact]
    public void ShouldRefreshOriginalWallpaper_KeepsStoredOriginalOnlyAfterUncleanSession()
    {
        Assert.True(WallpaperSourceMath.ShouldRefreshOriginalWallpaper(false, false, true, false));
        Assert.True(WallpaperSourceMath.ShouldRefreshOriginalWallpaper(true, false, true, false));
        Assert.True(WallpaperSourceMath.ShouldRefreshOriginalWallpaper(true, true, false, false));
        Assert.True(WallpaperSourceMath.ShouldRefreshOriginalWallpaper(true, true, true, true));
        Assert.False(WallpaperSourceMath.ShouldRefreshOriginalWallpaper(true, true, true, false));
    }

    [Fact]
    public void SelectCacheFilesToPrune_NormalizesProtectedPathFormats()
    {
        var files = new[]
        {
            @"D://PerDesktopIcons//Wallpapers//Bing//bing_3.jpg",
            @"D://PerDesktopIcons//Wallpapers//Bing//bing_2.jpg",
            @"D://PerDesktopIcons//Wallpapers//Bing//bing_1.jpg",
        };
        // 配置里可能带正斜杠/相对路径段/不同大小写；规范化后仍应匹配受保护的旧壁纸。
        var protectedPaths = new[] { "d:/PerDesktopIcons/Wallpapers/Bing/../Bing/bing_1.jpg" };

        var toDelete = WallpaperSourceMath.SelectCacheFilesToPrune(files, maxCount: 1, protectedPaths);

        Assert.DoesNotContain(files[2], toDelete);
        Assert.Equal(new[] { files[1] }, toDelete);
    }
}
