using PerDesktopIcons.Services;

namespace PerDesktopIcons.Models;

/// <summary>全局快捷键动作定义：动作键、说明文案键与默认组合。</summary>
public sealed record HotkeyActionDefinition(
    string ActionKey,
    string DescriptionKey,
    int DefaultModifiers,
    int DefaultVirtualKey);

/// <summary>
/// 全局快捷键纯逻辑（无 WinUI 依赖，便于单元测试）：
/// 动作与默认值、绑定校验与归一化、旧版 Hotkeys（仅虚拟键码 + 固定 Ctrl+Alt）兼容解析、
/// 快捷键文本格式化与冲突检测。
/// </summary>
public static class HotkeyMath
{
    public const int ModAlt = 0x0001;
    public const int ModControl = 0x0002;
    public const int ModShift = 0x0004;
    public const int ModWin = 0x0008;
    public const int AllowedModifiers = ModAlt | ModControl | ModShift | ModWin;

    public static IReadOnlyList<HotkeyActionDefinition> Actions { get; } = new[]
    {
        new HotkeyActionDefinition("desktop1", "Settings.Hotkey.Desktop1", ModControl | ModAlt, 0x31),
        new HotkeyActionDefinition("desktop2", "Settings.Hotkey.Desktop2", ModControl | ModAlt, 0x32),
        new HotkeyActionDefinition("desktop3", "Settings.Hotkey.Desktop3", ModControl | ModAlt, 0x33),
        new HotkeyActionDefinition("desktop4", "Settings.Hotkey.Desktop4", ModControl | ModAlt, 0x34),
        new HotkeyActionDefinition("prev", "Settings.Hotkey.Prev", ModControl | ModAlt, 0x25),
        new HotkeyActionDefinition("next", "Settings.Hotkey.Next", ModControl | ModAlt, 0x27),
        new HotkeyActionDefinition("toggle", "Settings.Hotkey.Toggle", ModControl | ModAlt, 0x53),
    };

    public static HotkeyActionDefinition? FindAction(string? actionKey)
    {
        if (string.IsNullOrWhiteSpace(actionKey))
        {
            return null;
        }
        var trimmed = actionKey.Trim();
        foreach (var action in Actions)
        {
            if (string.Equals(action.ActionKey, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return action;
            }
        }
        return null;
    }

    public static HotkeyBinding CreateDefault(string actionKey)
    {
        var action = FindAction(actionKey)
                     ?? throw new ArgumentException("未知的快捷键动作。", nameof(actionKey));
        return new HotkeyBinding { Modifiers = action.DefaultModifiers, VirtualKey = action.DefaultVirtualKey };
    }

    public static bool IsModifierKey(int virtualKey)
    {
        if (virtualKey is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C)
        {
            return true;
        }
        return virtualKey is >= 0xA0 and <= 0xA5;
    }

    public static bool IsFunctionKey(int virtualKey) => virtualKey is >= 0x70 and <= 0x87;

    /// <summary>是否是受支持的按键（字母、数字、F1–F24、方向键、小键盘、OEM 标点与常见编辑键）。</summary>
    public static bool IsSupportedVirtualKey(int virtualKey)
    {
        if (IsModifierKey(virtualKey))
        {
            return false;
        }
        if (virtualKey is >= 0x30 and <= 0x39) return true; // 0-9
        if (virtualKey is >= 0x41 and <= 0x5A) return true; // A-Z
        if (virtualKey is >= 0x60 and <= 0x6F) return true; // 小键盘
        if (virtualKey is >= 0x70 and <= 0x87) return true; // F1-F24
        if (virtualKey is >= 0xBA and <= 0xC0) return true; // OEM 标点
        if (virtualKey is >= 0xDB and <= 0xDE) return true; // OEM 括号/引号等
        if (virtualKey is >= 0x21 and <= 0x28) return true; // PageUp/PageDown/End/Home/方向键
        return virtualKey is 0x08 or 0x09 or 0x0D or 0x13 or 0x14 or 0x1B or 0x20
            or 0x2C or 0x2D or 0x2E or 0x90 or 0x91 or 0xE2;
    }

    /// <summary>归一化绑定；含非法修饰位或不受支持的按键时返回 null。</summary>
    public static HotkeyBinding? Normalize(HotkeyBinding? binding)
    {
        if (binding is null)
        {
            return null;
        }
        if ((binding.Modifiers & ~AllowedModifiers) != 0)
        {
            return null;
        }
        if (!IsSupportedVirtualKey(binding.VirtualKey))
        {
            return null;
        }
        return new HotkeyBinding { Modifiers = binding.Modifiers, VirtualKey = binding.VirtualKey };
    }

    /// <summary>
    /// 是否适合注册为全局快捷键：必须包含 Ctrl、Alt 或 Win 之一，或使用 F1–F24。
    /// 避免不带修饰键的普通按键或仅 Shift 的组合在全局抢占日常输入（如打字大小写）。
    /// </summary>
    public static bool IsAcceptableGlobalBinding(HotkeyBinding? binding)
    {
        var normalized = Normalize(binding);
        if (normalized is null)
        {
            return false;
        }
        if ((normalized.Modifiers & (ModControl | ModAlt | ModWin)) != 0)
        {
            return true;
        }
        return IsFunctionKey(normalized.VirtualKey);
    }

    public static bool AreEqual(HotkeyBinding? a, HotkeyBinding? b) =>
        a is not null && b is not null &&
        a.Modifiers == b.Modifiers && a.VirtualKey == b.VirtualKey;

    /// <summary>
    /// 解析每个动作的生效绑定：优先 HotkeyBindings 中有效的新绑定，其次兼容旧版 Hotkeys
    /// （仅虚拟键码，固定 Ctrl+Alt），最后回退默认值。
    /// </summary>
    public static Dictionary<string, HotkeyBinding> ResolveBindings(
        IReadOnlyDictionary<string, HotkeyBinding>? configured,
        IReadOnlyDictionary<string, int>? legacyHotkeys = null)
    {
        // 不假设调用方传入的字典忽略大小写：统一复制为 OrdinalIgnoreCase 再查询
        var configuredLookup = configured is { Count: > 0 }
            ? new Dictionary<string, HotkeyBinding>(StringComparer.OrdinalIgnoreCase)
            : null;
        if (configuredLookup is not null)
        {
            foreach (var (key, value) in configured!)
            {
                if (!string.IsNullOrWhiteSpace(key) && value is not null)
                {
                    configuredLookup[key.Trim()] = value;
                }
            }
        }
        var legacyLookup = legacyHotkeys is { Count: > 0 }
            ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            : null;
        if (legacyLookup is not null)
        {
            foreach (var (key, value) in legacyHotkeys!)
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    legacyLookup[key.Trim()] = value;
                }
            }
        }

        var result = new Dictionary<string, HotkeyBinding>(StringComparer.OrdinalIgnoreCase);
        foreach (var action in Actions)
        {
            HotkeyBinding? chosen = null;
            if (configuredLookup is not null &&
                configuredLookup.TryGetValue(action.ActionKey, out var configuredBinding) &&
                IsAcceptableGlobalBinding(configuredBinding))
            {
                chosen = Normalize(configuredBinding);
            }
            if (chosen is null &&
                legacyLookup is not null &&
                legacyLookup.TryGetValue(action.ActionKey, out var legacyVk) &&
                legacyVk > 0)
            {
                var legacyBinding = new HotkeyBinding { Modifiers = ModControl | ModAlt, VirtualKey = legacyVk };
                if (IsAcceptableGlobalBinding(legacyBinding))
                {
                    chosen = legacyBinding;
                }
            }
            result[action.ActionKey] = chosen ?? new HotkeyBinding
            {
                Modifiers = action.DefaultModifiers,
                VirtualKey = action.DefaultVirtualKey,
            };
        }
        return result;
    }

    /// <summary>查找与候选绑定冲突的其他动作（忽略大小写与非法项）；无冲突返回 null。</summary>
    public static string? FindConflict(
        IReadOnlyDictionary<string, HotkeyBinding> bindings,
        string actionKey,
        HotkeyBinding candidate)
    {
        var normalized = Normalize(candidate);
        if (normalized is null)
        {
            return null;
        }
        foreach (var (key, binding) in bindings)
        {
            if (string.Equals(key, actionKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var other = Normalize(binding);
            if (other is not null && AreEqual(other, normalized))
            {
                return key;
            }
        }
        return null;
    }

    public static string FormatModifiers(int modifiers)
    {
        var parts = new List<string>(4);
        if ((modifiers & ModControl) != 0) parts.Add("Ctrl");
        if ((modifiers & ModAlt) != 0) parts.Add("Alt");
        if ((modifiers & ModShift) != 0) parts.Add("Shift");
        if ((modifiers & ModWin) != 0) parts.Add("Win");
        return string.Join("+", parts);
    }

    public static string FormatVirtualKey(int virtualKey)
    {
        if (virtualKey is >= 0x30 and <= 0x39) return ((char)virtualKey).ToString();
        if (virtualKey is >= 0x41 and <= 0x5A) return ((char)virtualKey).ToString();
        if (virtualKey is >= 0x70 and <= 0x87) return "F" + (virtualKey - 0x6F);
        if (virtualKey is >= 0x60 and <= 0x69) return "Num" + (virtualKey - 0x60);
        return virtualKey switch
        {
            0x6A => "NumMultiply",
            0x6B => "NumAdd",
            0x6C => "NumSeparator",
            0x6D => "NumSubtract",
            0x6E => "NumDecimal",
            0x6F => "NumDivide",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x24 => "Home",
            0x23 => "End",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x1B => "Esc",
            0x20 => "Space",
            0x2D => "Insert",
            0x2E => "Delete",
            0x2C => "PrintScreen",
            0x13 => "Pause",
            0x14 => "CapsLock",
            0x90 => "NumLock",
            0x91 => "ScrollLock",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            0xE2 => "OEM_102",
            _ => $"VK(0x{virtualKey:X2})",
        };
    }

    public static string FormatBinding(HotkeyBinding binding)
    {
        var modifiers = FormatModifiers(binding.Modifiers);
        var key = FormatVirtualKey(binding.VirtualKey);
        return string.IsNullOrEmpty(modifiers) ? key : modifiers + "+" + key;
    }

    /// <summary>
    /// 把桌面 1–4 的切换快捷键压缩为“Ctrl+Alt+1~4”形式；若修饰键不同或按键不是连续 1–4，
    /// 返回 fallback（界面通常显示“自定义”，完整组合放到提示中）。
    /// </summary>
    public static string FormatDesktopSwitchSummary(
        IReadOnlyDictionary<string, HotkeyBinding> bindings,
        string fallback)
    {
        var keys = new[] { "desktop1", "desktop2", "desktop3", "desktop4" };
        HotkeyBinding? first = null;
        for (var i = 0; i < keys.Length; i++)
        {
            if (!bindings.TryGetValue(keys[i], out var binding))
            {
                return fallback;
            }
            var normalized = Normalize(binding);
            if (normalized is null || normalized.VirtualKey != 0x31 + i)
            {
                return fallback;
            }
            if (first is null)
            {
                first = normalized;
            }
            else if (first.Modifiers != normalized.Modifiers)
            {
                return fallback;
            }
        }
        if (first is null)
        {
            return fallback;
        }
        var modifiers = FormatModifiers(first.Modifiers);
        return string.IsNullOrEmpty(modifiers) ? "1~4" : $"{modifiers}+1~4";
    }
}
