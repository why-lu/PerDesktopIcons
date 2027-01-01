using System.Text.Json;
using PerDesktopIcons.Models;
using Xunit;

namespace PerDesktopIcons.Tests;

public sealed class HotkeyMathTests
{
    private static HotkeyBinding B(int modifiers, int vk) =>
        new() { Modifiers = modifiers, VirtualKey = vk };

    [Fact]
    public void ResolveBindings_UsesDefaultsWhenNothingConfigured()
    {
        var bindings = HotkeyMath.ResolveBindings(null);

        Assert.Equal(7, bindings.Count);
        Assert.Equal("Ctrl+Alt+1", HotkeyMath.FormatBinding(bindings["desktop1"]));
        Assert.Equal("Ctrl+Alt+2", HotkeyMath.FormatBinding(bindings["desktop2"]));
        Assert.Equal("Ctrl+Alt+3", HotkeyMath.FormatBinding(bindings["desktop3"]));
        Assert.Equal("Ctrl+Alt+4", HotkeyMath.FormatBinding(bindings["desktop4"]));
        Assert.Equal("Ctrl+Alt+Left", HotkeyMath.FormatBinding(bindings["prev"]));
        Assert.Equal("Ctrl+Alt+Right", HotkeyMath.FormatBinding(bindings["next"]));
        Assert.Equal("Ctrl+Alt+S", HotkeyMath.FormatBinding(bindings["toggle"]));
    }

    [Fact]
    public void ResolveBindings_PrefersConfiguredThenLegacyThenDefault()
    {
        var configured = new Dictionary<string, HotkeyBinding>(StringComparer.OrdinalIgnoreCase)
        {
            ["Desktop1"] = B(HotkeyMath.ModControl | HotkeyMath.ModShift, 0x70), // Ctrl+Shift+F1
            ["desktop2"] = B(HotkeyMath.ModShift, 0x41),                         // 仅 Shift+A：不接受
            ["desktop3"] = B(HotkeyMath.ModAlt, 0x57),                           // Alt+W
            ["desktop4"] = B(0x4000 | HotkeyMath.ModControl, 0x34),              // 含非法修饰位
            ["unknown-action"] = B(HotkeyMath.ModControl, 0x41),
        };
        var legacy = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["desktop1"] = 0x31, // 被新配置覆盖
            ["desktop2"] = 0x70, // 旧版 Ctrl+Alt+F1
            ["desktop3"] = 0x33, // 被新配置覆盖
            ["desktop4"] = -1,   // 非法值忽略
            ["prev"] = 0,        // 非法值忽略
        };

        var bindings = HotkeyMath.ResolveBindings(configured, legacy);

        Assert.Equal("Ctrl+Shift+F1", HotkeyMath.FormatBinding(bindings["desktop1"]));
        Assert.Equal("Ctrl+Alt+F1", HotkeyMath.FormatBinding(bindings["desktop2"]));
        Assert.Equal("Alt+W", HotkeyMath.FormatBinding(bindings["desktop3"]));
        Assert.Equal("Ctrl+Alt+4", HotkeyMath.FormatBinding(bindings["desktop4"]));
        Assert.Equal("Ctrl+Alt+Left", HotkeyMath.FormatBinding(bindings["prev"]));
        Assert.False(bindings.ContainsKey("unknown-action"));
    }

    [Fact]
    public void ResolveBindings_IsCaseInsensitiveRegardlessOfDictionaryComparer()
    {
        var configured = new Dictionary<string, HotkeyBinding>
        {
            ["Toggle"] = B(HotkeyMath.ModControl | HotkeyMath.ModShift, 0x50), // Ctrl+Shift+P
        };
        var legacy = new Dictionary<string, int> { ["Prev"] = 0x71 }; // Ctrl+Alt+F2

        var bindings = HotkeyMath.ResolveBindings(configured, legacy);

        Assert.Equal("Ctrl+Shift+P", HotkeyMath.FormatBinding(bindings["toggle"]));
        Assert.Equal("Ctrl+Alt+F2", HotkeyMath.FormatBinding(bindings["prev"]));
    }

    [Theory]
    [InlineData(HotkeyMath.ModControl | HotkeyMath.ModAlt, 0x31, true)]   // Ctrl+Alt+1
    [InlineData(HotkeyMath.ModShift, 0x41, false)]                        // 仅 Shift+A 抢占输入
    [InlineData(0, 0x41, false)]                                          // 无修饰键普通键
    [InlineData(0, 0x74, true)]                                           // 无修饰键 F5
    [InlineData(HotkeyMath.ModShift, 0x74, true)]                         // Shift+F5
    [InlineData(HotkeyMath.ModWin, 0x41, true)]                           // Win+A
    [InlineData(HotkeyMath.ModControl, 0x01, false)]                      // 鼠标键不支持
    [InlineData(HotkeyMath.ModControl, 0x11, false)]                      // 修饰键本身不能作主键
    public void IsAcceptableGlobalBinding_EnforcesModifierPolicy(int modifiers, int vk, bool expected)
    {
        Assert.Equal(expected, HotkeyMath.IsAcceptableGlobalBinding(B(modifiers, vk)));
    }

    [Theory]
    [InlineData(HotkeyMath.ModControl | HotkeyMath.ModShift, 0x70, "Ctrl+Shift+F1")]
    [InlineData(HotkeyMath.ModWin | HotkeyMath.ModAlt, 0x25, "Alt+Win+Left")]
    [InlineData(HotkeyMath.ModControl, 0xBD, "Ctrl+-")]
    [InlineData(HotkeyMath.ModControl | HotkeyMath.ModAlt, 0x65, "Ctrl+Alt+Num5")]
    [InlineData(HotkeyMath.ModControl, 0x7B, "Ctrl+F12")]
    [InlineData(HotkeyMath.ModControl, 0xE2, "Ctrl+OEM_102")]
    [InlineData(HotkeyMath.ModAlt, 0xFF, "Alt+VK(0xFF)")]
    public void FormatBinding_UsesReadableNames(int modifiers, int vk, string expected)
    {
        Assert.Equal(expected, HotkeyMath.FormatBinding(B(modifiers, vk)));
    }

    [Fact]
    public void FindConflict_DetectsDuplicateIgnoringActionAndCase()
    {
        var bindings = HotkeyMath.ResolveBindings(new Dictionary<string, HotkeyBinding>
        {
            ["toggle"] = B(HotkeyMath.ModControl | HotkeyMath.ModShift, 0x70),
        });

        Assert.Equal("toggle", HotkeyMath.FindConflict(bindings, "desktop1", B(HotkeyMath.ModShift | HotkeyMath.ModControl, 0x70)));
        Assert.Null(HotkeyMath.FindConflict(bindings, "toggle", B(HotkeyMath.ModControl | HotkeyMath.ModShift, 0x70)));
        Assert.Null(HotkeyMath.FindConflict(bindings, "desktop1", B(HotkeyMath.ModControl | HotkeyMath.ModShift, 0x71)));
    }

    [Fact]
    public void FormatDesktopSwitchSummary_CompressesConsecutiveDigitsOrFallsBack()
    {
        var defaults = HotkeyMath.ResolveBindings(null);
        Assert.Equal("Ctrl+Alt+1~4", HotkeyMath.FormatDesktopSwitchSummary(defaults, "自定义"));

        var uniform = HotkeyMath.ResolveBindings(new Dictionary<string, HotkeyBinding>
        {
            ["desktop1"] = B(HotkeyMath.ModAlt | HotkeyMath.ModShift, 0x31),
            ["desktop2"] = B(HotkeyMath.ModAlt | HotkeyMath.ModShift, 0x32),
            ["desktop3"] = B(HotkeyMath.ModAlt | HotkeyMath.ModShift, 0x33),
            ["desktop4"] = B(HotkeyMath.ModAlt | HotkeyMath.ModShift, 0x34),
        });
        Assert.Equal("Alt+Shift+1~4", HotkeyMath.FormatDesktopSwitchSummary(uniform, "自定义"));

        var mixed = HotkeyMath.ResolveBindings(new Dictionary<string, HotkeyBinding>
        {
            ["desktop2"] = B(HotkeyMath.ModControl | HotkeyMath.ModShift, 0x32),
        });
        Assert.Equal("自定义", HotkeyMath.FormatDesktopSwitchSummary(mixed, "自定义"));

        var nonConsecutive = HotkeyMath.ResolveBindings(new Dictionary<string, HotkeyBinding>
        {
            ["desktop4"] = B(HotkeyMath.ModControl | HotkeyMath.ModAlt, 0x39),
        });
        Assert.Equal("自定义", HotkeyMath.FormatDesktopSwitchSummary(nonConsecutive, "自定义"));
    }

    [Fact]
    public void BuildHotkeyDisplayItems_UsesNewBindingsAndMarksCustomized()
    {
        var configured = new Dictionary<string, HotkeyBinding>
        {
            ["desktop1"] = B(HotkeyMath.ModControl | HotkeyMath.ModShift, 0x70),
            ["toggle"] = B(HotkeyMath.ModControl | HotkeyMath.ModAlt, 0x53), // 与默认相同
        };
        var failed = new[] { "Ctrl+Shift+F1" };

        var items = UiStateMath.BuildHotkeyDisplayItems(configured, failed);

        Assert.Equal(7, items.Count);
        var d1 = Assert.Single(items, i => i.ActionKey == "desktop1");
        Assert.Equal("Ctrl+Shift+F1", d1.ShortcutLabel);
        Assert.True(d1.IsConflicted);
        Assert.True(d1.IsCustomized);

        var toggle = Assert.Single(items, i => i.ActionKey == "toggle");
        Assert.Equal("Ctrl+Alt+S", toggle.ShortcutLabel);
        Assert.False(toggle.IsConflicted);
        Assert.False(toggle.IsCustomized);
    }

    [Fact]
    public void AppConfig_NormalizeDictionaries_SanitizesHotkeyBindings()
    {
        const string json = """
        {
          "HotkeyBindings": {
            "Toggle": { "Modifiers": 6, "VirtualKey": 83 },
            "prev": null
          }
        }
        """;
        var config = JsonSerializer.Deserialize<AppConfig>(json)!;
        config.NormalizeDictionaries();

        Assert.True(config.HotkeyBindings.ContainsKey("toggle"));
        Assert.Equal(6, config.HotkeyBindings["toggle"].Modifiers);
        Assert.Equal(83, config.HotkeyBindings["toggle"].VirtualKey);
        Assert.False(config.HotkeyBindings.ContainsKey("prev"));
    }
}
