using PerDesktopIcons.Services;
using Xunit;

namespace PerDesktopIcons.Tests;

public sealed class CustomWallpaperServiceTests
{
    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pdi-custom-wallpaper-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Theory]
    [InlineData("a.jpg", true)]
    [InlineData("a.JPEG", true)]
    [InlineData("a.png", true)]
    [InlineData("a.bmp", true)]
    [InlineData("a.WebP", true)]
    [InlineData("a.gif", false)]
    [InlineData("a.txt", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSupportedExtension_MatchesImageTypes(string? path, bool expected)
    {
        Assert.Equal(expected, CustomWallpaperService.IsSupportedExtension(path));
    }

    [Fact]
    public void SanitizeBaseName_ReplacesInvalidChars_TrimsDotsAndFallsBack()
    {
        Assert.Equal("wallpaper", CustomWallpaperService.SanitizeBaseName(null));
        Assert.Equal("wallpaper", CustomWallpaperService.SanitizeBaseName("   "));
        Assert.Equal("wallpaper", CustomWallpaperService.SanitizeBaseName("..."));
        Assert.Equal("sunset-beach_2", CustomWallpaperService.SanitizeBaseName("  sunset-beach_2  "));
        var invalid = Path.GetInvalidFileNameChars()[0];
        Assert.Equal("a_b", CustomWallpaperService.SanitizeBaseName("a" + invalid + "b"));
        var longName = new string('x', 120);
        Assert.Equal(60, CustomWallpaperService.SanitizeBaseName(longName).Length);
    }

    [Fact]
    public void GetDisplayName_StripsInternalPrefixAndKeepsReadableName()
    {
        Assert.Equal("Sunset", CustomWallpaperService.GetDisplayName("custom_Sunset.jpg"));
        Assert.Equal("My Photo", CustomWallpaperService.GetDisplayName(@"D://Wallpapers//Custom//custom_My Photo.png"));
        Assert.Equal("custom_", CustomWallpaperService.GetDisplayName("custom_.jpg"));
        Assert.Equal("plain", CustomWallpaperService.GetDisplayName("plain.webp"));
        Assert.Equal("wallpaper", CustomWallpaperService.GetDisplayName(""));
    }

    [Fact]
    public void BuildUniqueDestinationPath_AddsPrefixSuffixAndLowercaseExtension()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pdi-wallpapers");
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(dir, "custom_sunset.jpg"),
            Path.Combine(dir, "custom_sunset_2.jpg"),
        };
        var result = CustomWallpaperService.BuildUniqueDestinationPath(dir, "Sunset.JPG", taken.Contains);
        Assert.Equal(Path.Combine(dir, "custom_Sunset_3.jpg"), result);

        var fresh = CustomWallpaperService.BuildUniqueDestinationPath(dir, "Ocean.PNG", _ => false);
        Assert.Equal(Path.Combine(dir, "custom_Ocean.png"), fresh);
    }

    [Fact]
    public void IsPathInsideLibrary_RequiresDirectChildOfLibrary()
    {
        var root = Path.Combine(Path.GetTempPath(), "pdi-lib-" + Guid.NewGuid().ToString("N"));
        var library = Path.Combine(root, "Custom");
        Assert.True(CustomWallpaperService.IsPathInsideLibrary(Path.Combine(library, "a.jpg"), library));
        Assert.False(CustomWallpaperService.IsPathInsideLibrary(Path.Combine(library, "sub", "a.jpg"), library));
        Assert.False(CustomWallpaperService.IsPathInsideLibrary(Path.Combine(root, "a.jpg"), library));
        Assert.False(CustomWallpaperService.IsPathInsideLibrary(Path.Combine(library, "..", "a.jpg"), library));
        Assert.False(CustomWallpaperService.IsPathInsideLibrary("", library));
    }

    [Fact]
    public void ImportFiles_CopiesValidImagesWithUniqueNames_AndSkipsInvalidSources()
    {
        var root = CreateTempDir();
        try
        {
            var src = Path.Combine(root, "src");
            var library = Path.Combine(root, "Custom");
            Directory.CreateDirectory(src);
            var first = Path.Combine(src, "My Photo.jpg");
            var second = Path.Combine(src, "another.PNG");
            var invalid = Path.Combine(src, "notes.txt");
            var disguised = Path.Combine(src, "renamed.jpg");
            var jpgBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46 };
            var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00 };
            File.WriteAllBytes(first, jpgBytes);
            File.WriteAllBytes(second, pngBytes);
            File.WriteAllText(invalid, "not an image");
            File.WriteAllText(disguised, "plain text pretending to be an image");

            var result = CustomWallpaperService.ImportFiles(
                new[] { first, first, second, invalid, disguised, Path.Combine(src, "missing.jpg") },
                library);

            Assert.Equal(3, result.Imported.Count);
            Assert.Equal(3, result.Skipped);
            Assert.All(result.Imported, p => Assert.True(File.Exists(p)));
            Assert.Contains(result.Imported, p => Path.GetFileName(p) == "custom_My Photo.jpg");
            Assert.Contains(result.Imported, p => Path.GetFileName(p) == "custom_My Photo_2.jpg");
            Assert.Contains(result.Imported, p => Path.GetFileName(p) == "custom_another.png");
            Assert.Equal(jpgBytes, File.ReadAllBytes(result.Imported[0]));

            var listed = CustomWallpaperService.ListWallpaperPaths(library);
            Assert.Equal(3, listed.Count);
            Assert.DoesNotContain(listed, p => p.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));

            // 再次导入来自壁纸库自身的文件：沿用原文件，不产生 custom_custom_* 副本
            var reimport = CustomWallpaperService.ImportFiles(new[] { result.Imported[0] }, library);
            Assert.Single(reimport.Imported);
            Assert.Equal(Path.GetFullPath(result.Imported[0]), reimport.Imported[0]);
            Assert.Equal(0, reimport.Skipped);
            Assert.Equal(3, CustomWallpaperService.ListWallpaperPaths(library).Count);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void HasRecognizedImageSignature_AcceptsKnownHeaders_AndRejectsTextOrTruncated()
    {
        var root = CreateTempDir();
        try
        {
            string Write(string name, byte[] bytes)
            {
                var path = Path.Combine(root, name);
                File.WriteAllBytes(path, bytes);
                return path;
            }
            Assert.True(CustomWallpaperService.HasRecognizedImageSignature(Write("a.jpg", new byte[] { 0xFF, 0xD8, 0xFF, 0xE1 })));
            Assert.True(CustomWallpaperService.HasRecognizedImageSignature(Write("a.png",
                new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })));
            Assert.True(CustomWallpaperService.HasRecognizedImageSignature(Write("a.bmp", new byte[] { 0x42, 0x4D, 0x40, 0x00 })));
            Assert.True(CustomWallpaperService.HasRecognizedImageSignature(Write("a.webp",
                System.Text.Encoding.ASCII.GetBytes("RIFF\0\0\0\0WEBPVP8 "))));
            Assert.False(CustomWallpaperService.HasRecognizedImageSignature(Write("fake.jpg",
                System.Text.Encoding.UTF8.GetBytes("hello world"))));
            Assert.False(CustomWallpaperService.HasRecognizedImageSignature(Write("short.png", new byte[] { 0xFF, 0xD8 })));
            Assert.False(CustomWallpaperService.HasRecognizedImageSignature(Write("riff.jpg",
                System.Text.Encoding.ASCII.GetBytes("RIFF\0\0\0\0WAVEfmt "))));
            Assert.False(CustomWallpaperService.HasRecognizedImageSignature(Path.Combine(root, "missing.jpg")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ImportFiles_RejectsLibraryRedirectedByJunction()
    {
        var root = CreateTempDir();
        try
        {
            var target = Path.Combine(root, "target");
            var link = Path.Combine(root, "Custom");
            Directory.CreateDirectory(target);
            if (!TestJunctions.TryCreate(link, target))
            {
                return;
            }
            try
            {
                var source = Path.Combine(root, "pic.jpg");
                File.WriteAllBytes(source, new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 });
                var result = CustomWallpaperService.ImportFiles(new[] { source }, link);
                Assert.Empty(result.Imported);
                Assert.Equal(1, result.Skipped);
                Assert.Empty(Directory.GetFiles(target));
                Assert.Empty(CustomWallpaperService.ListWallpaperPaths(link));
            }
            finally
            {
                TestJunctions.Remove(link);
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
