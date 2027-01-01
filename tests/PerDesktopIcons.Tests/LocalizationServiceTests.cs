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
    [InlineData("zh-TW", "zh-TW")]
    [InlineData("zh-HK", "zh-TW")]
    [InlineData("zh-Hant", "zh-TW")]
    [InlineData("ja", "ja-JP")]
    [InlineData("ja-JP", "ja-JP")]
    [InlineData("ko-KR", "ko-KR")]
    [InlineData("fr-FR", "fr-FR")]
    [InlineData("es-MX", "es-ES")]
    [InlineData("de_DE", "de-DE")]
    [InlineData("pt-PT", "pt-BR")]
    [InlineData("ar-SA", "ar-SA")]
    [InlineData("hi-IN", "hi-IN")]
    [InlineData("x-System", "System")]
    [InlineData("eo", "System")]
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
    [InlineData("", null, "ja-JP", "ja-JP")]
    [InlineData("", null, "de-DE", "de-DE")]
    [InlineData("System", null, "ar-SA", "ar-SA")]
    [InlineData("", null, "eo", "en-US")]
    [InlineData("fr-FR", "ja-JP", "zh-CN", "fr-FR")]
    [InlineData("", "zh-TW", "en-US", "zh-TW")]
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
    public void SupportedLanguages_IncludeWorldMajorLanguagesWithNativeNames()
    {
        var codes = LocalizationService.SupportedLanguages.Select(l => l.Code).ToArray();
        foreach (var expected in new[]
                 {
                     "zh-CN", "zh-TW", "en-US", "ja-JP", "ko-KR", "es-ES", "fr-FR", "de-DE",
                     "pt-BR", "ru-RU", "ar-SA", "hi-IN", "it-IT", "id-ID", "tr-TR", "vi-VN", "th-TH",
                 })
        {
            Assert.Contains(expected, codes);
        }
        Assert.Equal(codes.Length, codes.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(LocalizationService.SupportedLanguages, l => Assert.False(string.IsNullOrWhiteSpace(l.NativeName)));
        Assert.Equal("zh-CN", LocalizationService.NormalizeAppLanguage(LocalizationService.LanguageZhCn));
        Assert.True(LocalizationService.IsRightToLeftLanguage("ar-SA"));
        Assert.True(LocalizationService.IsRightToLeftLanguage("ar"));
        Assert.False(LocalizationService.IsRightToLeftLanguage("zh-CN"));
        Assert.False(LocalizationService.IsRightToLeftLanguage("en-US"));
    }

    [Fact]
    public void TranslationDictionaries_HaveIdenticalKeysAndFormatPlaceholdersForEveryLanguage()
    {
        var zhKeys = LocalizationService.GetKeys(LocalizationService.LanguageZhCn).ToHashSet(StringComparer.Ordinal);
        var placeholderRegex = new Regex(@"\{\d+\}", RegexOptions.Compiled);

        foreach (var language in LocalizationService.SupportedLanguages)
        {
            var keys = LocalizationService.GetKeys(language.Code).ToHashSet(StringComparer.Ordinal);
            Assert.Equal(zhKeys, keys);
            foreach (var key in zhKeys)
            {
                var zh = LocalizationService.GetTemplate(LocalizationService.LanguageZhCn, key)!;
                var localized = LocalizationService.GetTemplate(language.Code, key)!;
                Assert.False(string.IsNullOrWhiteSpace(localized), $"Empty {language.Code} value for key '{key}'");
                var zhPlaceholders = placeholderRegex.Matches(zh).Select(m => m.Value).OrderBy(v => v).ToArray();
                var localizedPlaceholders = placeholderRegex.Matches(localized).Select(m => m.Value).OrderBy(v => v).ToArray();
                Assert.Equal(zhPlaceholders, localizedPlaceholders);
            }
        }
    }
}
