using PerDesktopIcons.Models;
using Xunit;

namespace PerDesktopIcons.Tests;

public sealed class UiStateMathTests
{
    [Theory]
    [InlineData(null, "System")]
    [InlineData("", "System")]
    [InlineData("   ", "System")]
    [InlineData("unknown", "System")]
    [InlineData("system", "System")]
    [InlineData("LIGHT", "Light")]
    [InlineData("dark", "Dark")]
    [InlineData(" Dark ", "Dark")]
    public void NormalizeAppTheme_HandlesNullEmptyCaseAndUnknown(string? raw, string expected)
    {
        Assert.Equal(expected, UiStateMath.NormalizeAppTheme(raw));
    }

    [Fact]
    public void ResolveActiveWallpaperHero_FollowsDesktopZOrderAndRespectsEnableFlags()
    {
        const string bingDir = @"D:\PerDesktopIcons\Wallpapers";
        const string bingFile = @"D:\PerDesktopIcons\Wallpapers\bing_20261204_snow.jpg";
        const string staticFile = @"C:\Windows\Web\Wallpaper\Windows\img0.jpg";
        const string weFile = @"D:\Steam\workshop\123\scene.pkg";
        const string wePreview = @"D:\Steam\workshop\123\preview.jpg";
        const string livelyFile = @"D:\Lively\wallpapers\fluid\index.html";
        const string livelyPreview = @"D:\Lively\wallpapers\fluid\thumb.jpg";

        // 1. All enabled -> Wallpaper Engine wins
        var heroWe = UiStateMath.ResolveActiveWallpaperHero(
            enableWe: true, wePath: weFile, weName: "Cyber City", wePreviewPath: wePreview,
            enableLively: true, livelyPath: livelyFile, livelyName: "Fluid", livelyPreviewPath: livelyPreview,
            enableStatic: true, staticPath: staticFile, bingCacheDir: bingDir);
        Assert.Equal(WallpaperHeroSource.WallpaperEngine, heroWe.Source);
        Assert.Equal("Wallpaper Engine", heroWe.SourceBadge);
        Assert.Equal("Cyber City", heroWe.DisplayName);
        Assert.Equal(wePreview, heroWe.PreviewPath);

        // 2. WE disabled -> Lively wins
        var heroLively = UiStateMath.ResolveActiveWallpaperHero(
            enableWe: false, wePath: weFile, weName: "Cyber City", wePreviewPath: wePreview,
            enableLively: true, livelyPath: livelyFile, livelyName: "Fluid", livelyPreviewPath: livelyPreview,
            enableStatic: true, staticPath: staticFile, bingCacheDir: bingDir);
        Assert.Equal(WallpaperHeroSource.LivelyWallpaper, heroLively.Source);
        Assert.Equal("Lively Wallpaper", heroLively.SourceBadge);
        Assert.Equal("Fluid", heroLively.DisplayName);
        Assert.Equal(livelyPreview, heroLively.PreviewPath);

        // 3. Dynamic disabled, static set -> StaticImage
        var heroStatic = UiStateMath.ResolveActiveWallpaperHero(
            enableWe: false, wePath: weFile, weName: "Cyber City", wePreviewPath: wePreview,
            enableLively: false, livelyPath: livelyFile, livelyName: "Fluid", livelyPreviewPath: livelyPreview,
            enableStatic: true, staticPath: staticFile, bingCacheDir: bingDir);
        Assert.Equal(WallpaperHeroSource.StaticImage, heroStatic.Source);
        Assert.Equal("静态壁纸", heroStatic.SourceBadge);
        Assert.Equal("img0.jpg", heroStatic.DisplayName);
        Assert.Equal(staticFile, heroStatic.PreviewPath);

        // 4. Static path inside Bing cache -> BingDaily badge
        var heroBing = UiStateMath.ResolveActiveWallpaperHero(
            enableWe: false, wePath: null, weName: null, wePreviewPath: null,
            enableLively: false, livelyPath: null, livelyName: null, livelyPreviewPath: null,
            enableStatic: true, staticPath: bingFile, bingCacheDir: bingDir);
        Assert.Equal(WallpaperHeroSource.BingDaily, heroBing.Source);
        Assert.Equal("Bing 壁纸", heroBing.SourceBadge);
        Assert.Equal("bing_20261204_snow.jpg", heroBing.DisplayName);
        Assert.Equal(bingFile, heroBing.PreviewPath);

        // 5. Nothing configured -> None
        var heroNone = UiStateMath.ResolveActiveWallpaperHero(
            enableWe: false, wePath: null, weName: null, wePreviewPath: null,
            enableLively: false, livelyPath: null, livelyName: null, livelyPreviewPath: null,
            enableStatic: false, staticPath: null, bingCacheDir: bingDir);
        Assert.Equal(WallpaperHeroSource.None, heroNone.Source);
        Assert.Equal("系统默认", heroNone.SourceBadge);
        Assert.Equal(string.Empty, heroNone.PreviewPath);
    }

    [Fact]
    public void ResolveActiveWallpaperHero_FallsBackPreviewPathWhenMissing()
    {
        var hero = UiStateMath.ResolveActiveWallpaperHero(
            enableWe: true, wePath: @"D:\Steam\workshop\456\project.json", weName: null, wePreviewPath: null,
            enableLively: false, livelyPath: null, livelyName: null, livelyPreviewPath: null,
            enableStatic: false, staticPath: null, bingCacheDir: null);

        Assert.Equal(WallpaperHeroSource.WallpaperEngine, hero.Source);
        Assert.Equal("project.json", hero.DisplayName);
        Assert.Equal(string.Empty, hero.PreviewPath);
    }

    [Fact]
    public void MatchesDesktopList_RejectsClosedReplacedOrReorderedDesktop()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var target = UiStateMath.BuildDesktopSummaries(new[] { first, second }, first.ToString("N"), _ => 0)[1];
        Assert.True(target.MatchesDesktopList(new[] { first, second }));
        Assert.False(target.MatchesDesktopList(new[] { first }));
        Assert.False(target.MatchesDesktopList(new[] { first, Guid.NewGuid() }));
        Assert.False(target.MatchesDesktopList(new[] { second, first }));
        Assert.False(target.MatchesDesktopList(Array.Empty<Guid>()));
        Assert.False((target with { Index = 0 }).MatchesDesktopList(new[] { first, second }));
    }

    [Fact]
    public void BuildDesktopSummaries_ProducesOneBasedIndexCurrentFlagAndCounts()
    {
        var d1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var d2 = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var d3 = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var counts = new Dictionary<string, int>
        {
            [d1.ToString("N")] = 12,
            [d2.ToString("N")] = 0,
            [d3.ToString("N")] = 5,
        };

        var items = UiStateMath.BuildDesktopSummaries(
            new[] { d1, d2, d3 },
            d2.ToString("N"),
            k => counts.TryGetValue(k, out var c) ? c : 0);

        Assert.Equal(3, items.Count);
        Assert.Equal(1, items[0].Index);
        Assert.Equal("桌面 1", items[0].Name);
        Assert.Equal("桌面 1", items[0].ComboDisplayName);
        Assert.Equal("桌面 2 · 当前", items[1].ComboDisplayName);
        Assert.Equal(12, items[0].IconCount);
        Assert.False(items[0].IsCurrent);
        Assert.Equal("12 项", items[0].CountLabel);

        Assert.Equal(2, items[1].Index);
        Assert.True(items[1].IsCurrent);
        Assert.Equal("0 项", items[1].CountLabel);

        Assert.Equal(3, items[2].Index);
        Assert.Equal(5, items[2].IconCount);
        Assert.False(items[2].IsCurrent);
    }

    [Fact]
    public void BuildHotkeyDisplayItems_MatchesDefaultAndCustomConflicts()
    {
        var custom = new Dictionary<string, int>
        {
            ["desktop1"] = 0x70, // F1
            ["desktop2"] = 0,    // invalid -> fallback to default Ctrl+Alt+2
            ["toggle"] = -5,     // invalid -> fallback to default Ctrl+Alt+S
        };
        var failed = new[] { "Ctrl+Alt+F1", "Ctrl+Alt+S" };

        var items = UiStateMath.BuildHotkeyDisplayItems(custom, failed);

        Assert.Equal(7, items.Count);
        var d1 = Assert.Single(items, i => i.ActionKey == "desktop1");
        Assert.Equal("Ctrl+Alt+F1", d1.ShortcutLabel);
        Assert.True(d1.IsConflicted);
        Assert.True(d1.IsCustomized);

        var d2 = Assert.Single(items, i => i.ActionKey == "desktop2");
        Assert.Equal("Ctrl+Alt+2", d2.ShortcutLabel);
        Assert.False(d2.IsConflicted);
        Assert.False(d2.IsCustomized);

        var toggle = Assert.Single(items, i => i.ActionKey == "toggle");
        Assert.Equal("Ctrl+Alt+S", toggle.ShortcutLabel);
        Assert.True(toggle.IsConflicted);
    }

    [Theory]
    [InlineData(1040, 96u, 1040)]
    [InlineData(1040, 144u, 1560)]
    [InlineData(860, 144u, 1290)]
    [InlineData(720, 192u, 1440)]
    [InlineData(1040, 0u, 1040)]
    public void ScaleByDpi_ScalesDipsAndGuardsZeroDpi(int dip, uint dpi, int expectedPixels)
    {
        Assert.Equal(expectedPixels, UiStateMath.ScaleByDpi(dip, dpi));
    }

    [Fact]
    public void ComputeFilteredMoveTargetIndex_MovesToAdjacentVisibleItemInFullList()
    {
        // Full list: [A(0), B(1), C(2), D(3), E(4)]
        // Filtered view contains only indices [1 (B), 4 (E)]
        var full = new[] { "A", "B", "C", "D", "E" };
        var visible = new[] { "B", "E" };

        // Moving E (visible index 1, full index 4) up (-1) should target B's full index (1)
        var upTarget = UiStateMath.ComputeFilteredMoveTargetIndex(full, visible, "E", -1);
        Assert.Equal(1, upTarget);

        // Moving B (visible index 0, full index 1) down (+1) should target E's full index (4)
        var downTarget = UiStateMath.ComputeFilteredMoveTargetIndex(full, visible, "B", +1);
        Assert.Equal(4, downTarget);

        // At top/bottom boundary of visible list -> -1
        Assert.Equal(-1, UiStateMath.ComputeFilteredMoveTargetIndex(full, visible, "B", -1));
        Assert.Equal(-1, UiStateMath.ComputeFilteredMoveTargetIndex(full, visible, "E", +1));
    }

    [Theory]
    [InlineData(WallpaperHeroSource.None, "使用系统默认壁纸")]
    [InlineData(WallpaperHeroSource.WallpaperEngine, "暂无缩略图预览")]
    [InlineData(WallpaperHeroSource.LivelyWallpaper, "暂无缩略图预览")]
    [InlineData(WallpaperHeroSource.StaticImage, "暂无缩略图预览")]
    [InlineData(WallpaperHeroSource.BingDaily, "暂无缩略图预览")]
    public void ResolveHeroPlaceholderText_DistinguishesDefaultFromMissingPreview(WallpaperHeroSource source, string expected)
    {
        Assert.Equal(expected, UiStateMath.ResolveHeroPlaceholderText(source));
    }

    [Theory]
    [InlineData(138, 96u, 142)]
    [InlineData(207, 144u, 142)]
    [InlineData(0, 96u, 148)]
    [InlineData(-10, 96u, 148)]
    [InlineData(276, 192u, 142)]
    public void ComputeTitleBarInsetDip_ConvertsPhysicalInsetAndFallsBackSafely(int rightInsetPx, uint dpi, int expectedDip)
    {
        Assert.Equal(expectedDip, UiStateMath.ComputeTitleBarInsetDip(rightInsetPx, dpi));
    }

    [Theory]
    [InlineData("桌面 1", WallpaperHeroSource.StaticImage, true, "桌面 1 · 当前生效壁纸")]
    [InlineData("桌面 1", WallpaperHeroSource.StaticImage, false, "桌面 1 · 已选静态壁纸（同步已关闭）")]
    [InlineData("桌面 2", WallpaperHeroSource.BingDaily, false, "桌面 2 · 已选静态壁纸（同步已关闭）")]
    [InlineData("桌面 1", WallpaperHeroSource.WallpaperEngine, false, "桌面 1 · 当前生效壁纸")]
    [InlineData("桌面 1", WallpaperHeroSource.None, false, "桌面 1 · 当前壁纸")]
    public void FormatHeroDesktopLabel_IndicatesWhenStaticSyncIsDisabled(
        string desktopName, WallpaperHeroSource source, bool enableStatic, string expected)
    {
        Assert.Equal(expected, UiStateMath.FormatHeroDesktopLabel(desktopName, source, enableStatic));
    }

    [Fact]
    public void OrderBySlot_PreservesCrossSourceReorderingAndStableFallback()
    {
        var items = new[]
        {
            (Name: "UserA.lnk", IsPublic: false),
            (Name: "UserB.lnk", IsPublic: false),
            (Name: "PubC.lnk", IsPublic: true),
            (Name: "Unassigned.lnk", IsPublic: true),
        };
        // PubC moved to slot 0 ahead of UserA (slot 1) and UserB (slot 2)
        var slots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["PubC.lnk"] = 0,
            ["UserA.lnk"] = 1,
            ["UserB.lnk"] = 2,
        };

        var ordered = UiStateMath.OrderBySlot(items, x => x.Name, slots);

        Assert.Equal(new[] { "PubC.lnk", "UserA.lnk", "UserB.lnk", "Unassigned.lnk" },
            ordered.Select(x => x.Name).ToArray());
    }

    [Theory]
    [InlineData(1920u, 1080u, 240, 135, 240u, 135u)] // 16:9 exact
    [InlineData(1080u, 1920u, 240, 135, 240u, 427u)] // Portrait cover: width fits 240, height proportional
    [InlineData(1600u, 1200u, 240, 135, 240u, 180u)] // 4:3 cover: width fits 240, height 180
    [InlineData(3840u, 1080u, 240, 135, 480u, 135u)] // Ultrawide 32:9 cover: height fits 135, width 480
    [InlineData(100u, 100u, 240, 135, 100u, 100u)]   // Smaller than target: never upscale
    public void ComputeProportionalThumbnailSize_PreservesAspectRatioWithoutUpscaling(
        uint srcW, uint srcH, int targetW, int targetH, uint expectedW, uint expectedH)
    {
        var (w, h) = UiStateMath.ComputeProportionalThumbnailSize(srcW, srcH, targetW, targetH);
        Assert.Equal(expectedW, w);
        Assert.Equal(expectedH, h);
    }

    private sealed class TestIconRow
    {
        public string Name { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
    }

    [Fact]
    public void SyncCollection_ReusesMatchingItemsAndAppliesReorderingWithoutClear()
    {
        var rowA = new TestIconRow { Name = "A", Tag = "oldA" };
        var rowB = new TestIconRow { Name = "B", Tag = "oldB" };
        var rowC = new TestIconRow { Name = "C", Tag = "oldC" };
        var target = new System.Collections.ObjectModel.ObservableCollection<TestIconRow> { rowA, rowB, rowC };

        var incomingC = new TestIconRow { Name = "C", Tag = "newC" };
        var incomingD = new TestIconRow { Name = "D", Tag = "newD" };
        var incomingA = new TestIconRow { Name = "A", Tag = "newA" };
        var desired = new[] { incomingC, incomingD, incomingA };

        UiStateMath.SyncCollection(
            target,
            desired,
            (x, y) => x.Name == y.Name,
            (existing, inc) => existing.Tag = inc.Tag);

        Assert.Equal(3, target.Count);
        Assert.Same(rowC, target[0]);
        Assert.Equal("newC", target[0].Tag);
        Assert.Same(incomingD, target[1]);
        Assert.Same(rowA, target[2]);
        Assert.Equal("newA", target[2].Tag);
    }

    [Fact]
    public void SyncCollectionWithKey_ReusesMatchingItemsAndAppliesReorderingWithoutClear()
    {
        var rowA = new TestIconRow { Name = "A", Tag = "oldA" };
        var rowB = new TestIconRow { Name = "B", Tag = "oldB" };
        var rowC = new TestIconRow { Name = "C", Tag = "oldC" };
        var target = new System.Collections.ObjectModel.ObservableCollection<TestIconRow> { rowA, rowB, rowC };

        var incomingC = new TestIconRow { Name = "c", Tag = "newC" };
        var incomingD = new TestIconRow { Name = "D", Tag = "newD" };
        var incomingA = new TestIconRow { Name = "A", Tag = "newA" };
        var desired = new[] { incomingC, incomingD, incomingA };

        UiStateMath.SyncCollection(
            target,
            desired,
            item => item.Name,
            (existing, inc) => existing.Tag = inc.Tag,
            StringComparer.OrdinalIgnoreCase);

        Assert.Equal(3, target.Count);
        Assert.Same(rowC, target[0]);
        Assert.Equal("newC", target[0].Tag);
        Assert.Same(incomingD, target[1]);
        Assert.Same(rowA, target[2]);
        Assert.Equal("newA", target[2].Tag);
    }

    [Fact]
    public void MatchesIconFilter_FiltersByOriginAndOptionalDesktopsLabel()
    {
        Assert.True(UiStateMath.MatchesIconFilter(
            "Code", "Code.lnk", "用户桌面", "桌面 1、桌面 2", isPublic: false,
            query: "桌面 2", originFilter: UiStateMath.IconOriginFilter.User, matchDesktopsLabel: true));

        Assert.False(UiStateMath.MatchesIconFilter(
            "Code", "Code.lnk", "用户桌面", "桌面 1、桌面 2", isPublic: false,
            query: "桌面 2", originFilter: UiStateMath.IconOriginFilter.Public, matchDesktopsLabel: true));

        Assert.False(UiStateMath.MatchesIconFilter(
            "Code", "Code.lnk", "用户桌面", "桌面 1、桌面 2", isPublic: false,
            query: "桌面 2", originFilter: UiStateMath.IconOriginFilter.All, matchDesktopsLabel: false));
    }

    [Theory]
    [InlineData("Microsoft Edge.lnk（公共）", "Microsoft Edge.lnk", "Microsoft Edge")]
    [InlineData("微信.lnk (公共)", "", "微信")]
    [InlineData("腾讯视频.url", "腾讯视频.url", "腾讯视频")]
    [InlineData("高等数学.pdf", "高等数学.pdf", "高等数学.pdf")]
    [InlineData("github.lnk", "github.lnk", "github")]
    public void FormatCleanIconDisplayName_StripsShortcutExtensionAndPublicSuffix(string name, string fileName, string expected)
    {
        Assert.Equal(expected, UiStateMath.FormatCleanIconDisplayName(name, fileName));
    }

    [Fact]
    public void ResolveActiveWallpaperHero_FrameRustSitsBetweenLivelyAndStatic()
    {
        const string framePath = @"D://Steam//workshop//431960//3719111841";
        const string framePreview = @"D://Steam//workshop//431960//3719111841//preview.jpg";
        const string livelyPath = @"D://Lively//fluid";
        const string staticPath = @"C://Windows//Web//Wallpaper//img0.jpg";

        // Lively enabled -> Lively wins over frame-rust
        var withLively = UiStateMath.ResolveActiveWallpaperHero(
            enableWe: false, wePath: null, weName: null, wePreviewPath: null,
            enableLively: true, livelyPath: livelyPath, livelyName: "Fluid", livelyPreviewPath: null,
            enableStatic: true, staticPath: staticPath, bingCacheDir: null,
            enableFrameRust: true, frameRustPath: framePath, frameRustName: "Kal'tsit", frameRustPreviewPath: framePreview);
        Assert.Equal(WallpaperHeroSource.LivelyWallpaper, withLively.Source);

        // Lively off -> frame-rust wins over static
        var frameOnly = UiStateMath.ResolveActiveWallpaperHero(
            enableWe: false, wePath: null, weName: null, wePreviewPath: null,
            enableLively: false, livelyPath: livelyPath, livelyName: "Fluid", livelyPreviewPath: null,
            enableStatic: true, staticPath: staticPath, bingCacheDir: null,
            enableFrameRust: true, frameRustPath: framePath, frameRustName: "Kal'tsit", frameRustPreviewPath: framePreview);
        Assert.Equal(WallpaperHeroSource.FrameRust, frameOnly.Source);
        Assert.Equal("frame-rust", frameOnly.SourceBadge);
        Assert.Equal("Kal'tsit", frameOnly.DisplayName);
        Assert.Equal(framePreview, frameOnly.PreviewPath);

        // frame-rust disabled -> static
        var staticOnly = UiStateMath.ResolveActiveWallpaperHero(
            enableWe: false, wePath: null, weName: null, wePreviewPath: null,
            enableLively: false, livelyPath: null, livelyName: null, livelyPreviewPath: null,
            enableStatic: true, staticPath: staticPath, bingCacheDir: null,
            enableFrameRust: false, frameRustPath: framePath, frameRustName: "Kal'tsit", frameRustPreviewPath: framePreview);
        Assert.Equal(WallpaperHeroSource.StaticImage, staticOnly.Source);
    }
}
