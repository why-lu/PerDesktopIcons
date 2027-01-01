using PerDesktopIcons.Services;

namespace PerDesktopIcons.Models;

/// <summary>全局快捷键动作定义：动作键、说明文案键与默认组合；DesktopIndex &gt; 0 表示“切换到第 N 个桌面”。</summary>
public sealed record HotkeyActionDefinition(
    string ActionKey,
    string DescriptionKey,
    int DefaultModifiers,
    int DefaultVirtualKey,
    int DesktopIndex = 0);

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

    /// <summary>检测不到虚拟桌面数量（或旧调用未传入）时回退的动作数量。</summary>
    public const int DefaultDesktopActionCount = 4;
    public const int MinDesktopActionCount = 1;
    public const int MaxDesktopActionCount = 32;

    private static readonly HotkeyActionDefinition[] FixedActions =
    {
        new("prev", "Settings.Hotkey.Prev", ModControl | ModAlt, 0x25),
        new("next", "Settings.Hotkey.Next", ModControl | ModAlt, 0x27),
        new("toggle", "Settings.Hotkey.Toggle", ModControl | ModAlt, 0x53),
    };

    /// <summary>兼容旧调用：按默认 4 个桌面返回动作列表（桌面数会由实际系统桌面数动态决定）。</summary>
    public static IReadOnlyList<HotkeyActionDefinition> Actions => GetActions(DefaultDesktopActionCount);

    /// <summary>把实际检测到的桌面数量归一化为可生成快捷键动作的数量；0/负数视为探测失败并回退默认值。</summary>
    public static int NormalizeDesktopActionCount(int detectedCount)
    {
        if (detectedCount <= 0)
        {
            return DefaultDesktopActionCount;
        }
        return Math.Clamp(detectedCount, MinDesktopActionCount, MaxDesktopActionCount);
    }

    /// <summary>按当前虚拟桌面数量生成“切换到桌面 1..N”动作，再追加固定动作（上一个/下一个/显隐图标）。</summary>
    public static IReadOnlyList<HotkeyActionDefinition> GetActions(int desktopCount)
    {
        var count = NormalizeDesktopActionCount(desktopCount);
        var result = new List<HotkeyActionDefinition>(count + FixedActions.Length);
        for (var i = 1; i <= count; i++)
        {
            result.Add(CreateDesktopAction(i));
        }
        result.AddRange(FixedActions);
        return result;
    }

    public static HotkeyActionDefinition CreateDesktopAction(int desktopIndex)
    {
        if (desktopIndex < MinDesktopActionCount || desktopIndex > MaxDesktopActionCount)
        {
            throw new ArgumentOutOfRangeException(nameof(desktopIndex));
        }
        // 1–9 默认 Ctrl+Alt+数字；10 个及以上改用 Ctrl+Alt+F1..F23，避免按键数字越界冲突
        var defaultKey = desktopIndex <= 9 ? 0x30 + desktopIndex : 0x70 + (desktopIndex - 10);
        return new HotkeyActionDefinition(
            $"desktop{desktopIndex}",
            "Settings.Hotkey.SwitchToDesktop",
            ModControl | ModAlt,
            defaultKey,
            desktopIndex);
    }

    /// <summary>按当前语言格式化动作说明（桌面切换动作动态带入序号）。</summary>
    public static string DescribeAction(HotkeyActionDefinition action) =>
        action.DesktopIndex > 0
            ? LocalizationService.Format("Settings.Hotkey.SwitchToDesktop", action.DesktopIndex)
            : LocalizationService.T(action.DescriptionKey);

    public static HotkeyActionDefinition? FindAction(string? actionKey)
    {
        if (string.IsNullOrWhiteSpace(actionKey))
        {
            return null;
        }
        var trimmed = actionKey.Trim();
        const string desktopPrefix = "desktop";
        if (trimmed.StartsWith(desktopPrefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(trimmed[desktopPrefix.Length..], out var index) &&
            index >= MinDesktopActionCount && index <= MaxDesktopActionCount &&
            string.Equals(trimmed, $"{desktopPrefix}{index}", StringComparison.OrdinalIgnoreCase))
        {
            return CreateDesktopAction(index);
        }
        foreach (var action in FixedActions)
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
        IReadOnlyDictionary<string, int>? legacyHotkeys = null,
        int desktopCount = DefaultDesktopActionCount)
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
        foreach (var action in GetActions(desktopCount))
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
    /// 把当前桌面数量下的切换快捷键压缩为“Ctrl+Alt+1~3”形式；只有一个桌面时显示单个组合，
    /// 若修饰键不同、按键非默认连续数字或桌面数超过 9，则返回 fallback（完整组合放到提示中）。
    /// </summary>
    public static string FormatDesktopSwitchSummary(
        IReadOnlyDictionary<string, HotkeyBinding> bindings,
        string fallback,
        int desktopCount = DefaultDesktopActionCount)
    {
        var count = NormalizeDesktopActionCount(desktopCount);
        if (count > 9)
        {
            return fallback;
        }
        HotkeyBinding? first = null;
        for (var i = 1; i <= count; i++)
        {
            if (!bindings.TryGetValue($"desktop{i}", out var binding))
            {
                return fallback;
            }
            var normalized = Normalize(binding);
            if (normalized is null || normalized.VirtualKey != 0x30 + i)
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
        var keys = count == 1 ? "1" : $"1~{count}";
        return string.IsNullOrEmpty(modifiers) ? keys : $"{modifiers}+{keys}";
    }
}
