using System.Text.RegularExpressions;
using PerDesktopIcons.Services;
using Xunit;

namespace PerDesktopIcons.Tests;

public sealed class LocalizationServiceTests
{
    [Theory]
    [InlineData(null, "System")]
    [InlineData("", "System")]
    [InlineData("system", "System")]
    [InlineData("en", "en-US")]
    [InlineData("en-US", "en-US")]
    [InlineData("en-GB", "en-US")]
    [InlineData("zh", "zh-CN")]
    [InlineData("zh-CN", "zh-CN")]
    [InlineData("zh-Hans", "zh-CN")]
    [InlineData("fr-FR", "System")]
    public void NormalizeAppLanguage_MapsExpectedValues(string? raw, string expected)
    {
        Assert.Equal(expected, LocalizationService.NormalizeAppLanguage(raw));
    }

    [Theory]
    [InlineData("en-US", "zh-CN", "zh-CN", "en-US")]
    [InlineData("zh-CN", "en-US", "en-US", "zh-CN")]
    [InlineData("System", "en-US", "zh-CN", "zh-CN")]
    [InlineData("System", "zh-CN", "en-US", "en-US")]
    [InlineData("", "en-US", "zh-CN", "en-US")]
    [InlineData(null, "zh-CN", "en-US", "zh-CN")]
    [InlineData("", null, "zh-CN", "zh-CN")]
    [InlineData("", null, "en-US", "en-US")]
    [InlineData("", null, "ja-JP", "en-US")]
    public void ResolveEffectiveLanguage_RespectsPriorityOrder(
        string? configured,
        string? installerDefault,
        string? systemCulture,
        string expected)
    {
        var actual = LocalizationService.ResolveEffectiveLanguage(configured, installerDefault, systemCulture);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ReadInstallerDefaultLanguage_ReadsFileWhenPresent()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"pdi-lang-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            Assert.Null(LocalizationService.ReadInstallerDefaultLanguage(dir));

            File.WriteAllText(Path.Combine(dir, LocalizationService.InstallerDefaultLanguageFileName), "en-US\r\n");
            Assert.Equal("en-US", LocalizationService.ReadInstallerDefaultLanguage(dir));

            File.WriteAllText(Path.Combine(dir, LocalizationService.InstallerDefaultLanguageFileName), "zh-CN");
            Assert.Equal("zh-CN", LocalizationService.ReadInstallerDefaultLanguage(dir));

            File.WriteAllText(Path.Combine(dir, LocalizationService.InstallerDefaultLanguageFileName), "invalid");
            Assert.Null(LocalizationService.ReadInstallerDefaultLanguage(dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void TranslationDictionaries_HaveIdenticalKeysAndFormatPlaceholders()
    {
        var zhKeys = LocalizationService.GetKeys(LocalizationService.LanguageZhCn).ToHashSet(StringComparer.Ordinal);
        var enKeys = LocalizationService.GetKeys(LocalizationService.LanguageEnUs).ToHashSet(StringComparer.Ordinal);

        Assert.Equal(zhKeys, enKeys);

        var placeholderRegex = new Regex(@"\{\d+\}", RegexOptions.Compiled);
        foreach (var key in zhKeys)
        {
            var zh = LocalizationService.GetTemplate(LocalizationService.LanguageZhCn, key)!;
            var en = LocalizationService.GetTemplate(LocalizationService.LanguageEnUs, key)!;
            Assert.False(string.IsNullOrWhiteSpace(zh), $"Empty zh-CN value for key '{key}'");
            Assert.False(string.IsNullOrWhiteSpace(en), $"Empty en-US value for key '{key}'");

            var zhPlaceholders = placeholderRegex.Matches(zh).Select(m => m.Value).OrderBy(v => v).ToArray();
            var enPlaceholders = placeholderRegex.Matches(en).Select(m => m.Value).OrderBy(v => v).ToArray();
            Assert.Equal(zhPlaceholders, enPlaceholders);
        }
    }
}
