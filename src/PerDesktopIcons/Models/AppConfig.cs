namespace PerDesktopIcons.Models;

/// <summary>
/// 全局配置。Desktops 的 key 是 Windows 虚拟桌面 GUID 的字符串形式。
/// </summary>
public sealed class AppConfig
{
    public int Version { get; set; } = 1;

    /// <summary>每个桌面各自的图标及其虚拟屏幕坐标。</summary>
    public Dictionary<string, List<DesktopIcon>> Desktops { get; set; } = new();

    /// <summary>是否显示桌面图标覆盖层。</summary>
    public bool ShowOverlay { get; set; } = true;

    /// <summary>是否随 Windows 启动。</summary>
    public bool AutoStart { get; set; }

    /// <summary>应用外观主题："System"（跟随系统） / "Light" / "Dark"。</summary>
    public string AppTheme { get; set; } = "System";

    /// <summary>界面语言："" / "System"（跟随系统或安装默认） / "zh-CN" / "en-US"。</summary>
    public string AppLanguage { get; set; } = string.Empty;

    /// <summary>拖动结束时是否对齐到网格。</summary>
    public bool SnapToGrid { get; set; }

    /// <summary>图标边长（DIP），默认与原生桌面大图标接近。</summary>
    public int IconSize { get; set; } = 48;

    /// <summary>动作 -&gt; 虚拟键码（旧版配置，固定使用 Ctrl+Alt；保留读取兼容，新版本写入 HotkeyBindings）。</summary>
    public Dictionary<string, int> Hotkeys { get; set; } = new();

    /// <summary>动作 -&gt; 自定义快捷键（修饰键 + 虚拟键码）；未配置或无效时回退旧版 Hotkeys 或默认值。</summary>
    public Dictionary<string, HotkeyBinding> HotkeyBindings { get; set; } = new();

    /// <summary>A2 模式：每个桌面管理的用户桌面图标文件名。</summary>
    public Dictionary<string, List<string>> DesktopIconSets { get; set; } = new();

    /// <summary>A2 模式：每个桌面管理的公共桌面图标文件名。</summary>
    public Dictionary<string, List<string>> PublicDesktopIconSets { get; set; } = new();

    /// <summary>A2 模式：每个桌面、每个图标的保存位置（虚拟屏幕像素，单档兼容回退）。</summary>
    public Dictionary<string, Dictionary<string, IconPosition>> IconPositions { get; set; } = new();

    /// <summary>
    /// 多显示器 / 分辨率分档位置：displaySignature (如 "1920x1080@1") -> desktopKey -> fileName -> IconPosition。
    /// 笔记本插拔外接显示器时按不同分辨率独立保存与还原，互不覆盖。
    /// </summary>
    public Dictionary<string, Dictionary<string, Dictionary<string, IconPosition>>> IconPositionsByDisplay { get; set; } = new();

    /// <summary>
    /// A2 模式：每个图标的稳定槽位（0 起）。新图标追加到末尾，不重排已有图标。
    /// </summary>
    public Dictionary<string, Dictionary<string, int>> IconSlots { get; set; } = new();

    /// <summary>
    /// 桌面虚拟项（回收站、此电脑等）的固定坐标。虚拟项不属于任何虚拟桌面，
    /// 全部共用一份；切换时把它们还原到记录位置，避免被 Explorer 重排后顶掉图标。
    /// </summary>
    public Dictionary<string, IconPosition> VirtualItemPositions { get; set; } = new();

    /// <summary>A2 模式：首次启用时的桌面，退出时恢复它，避免留下改动。</summary>
    public string BaselineDesktopKey { get; set; } = string.Empty;

    /// <summary>是否使用 A2（原生桌面图标）模式。</summary>
    public bool NativeIconMode { get; set; } = true;

    /// <summary>是否写运行日志（app.log），默认开启，排障用。</summary>
    public bool EnableLog { get; set; } = true;

    /// <summary>每个虚拟桌面的壁纸路径（桌面GUID -> 图片文件）。</summary>
    public Dictionary<string, string> DesktopWallpapers { get; set; } = new();

    /// <summary>程序启动前用户的原壁纸，退出时恢复。</summary>
    public string OriginalWallpaper { get; set; } = string.Empty;

    /// <summary>是否启用每桌面壁纸功能。</summary>
    public bool EnableDesktopWallpaper { get; set; }

    /// <summary>是否启用 Wallpaper Engine 壁纸同步（切换桌面时同步切 WE 壁纸）。</summary>
    public bool EnableWallpaperEngineSync { get; set; }

    /// <summary>每个虚拟桌面对应的 Wallpaper Engine 壁纸路径。</summary>
    public Dictionary<string, string> DesktopWeWallpapers { get; set; } = new();

    /// <summary>是否启用 Lively Wallpaper 壁纸同步（切换桌面时同步切 Lively 壁纸）。</summary>
    public bool EnableLivelySync { get; set; }

    /// <summary>每个虚拟桌面对应的 Lively 壁纸路径。</summary>
    public Dictionary<string, string> DesktopLivelyWallpapers { get; set; } = new();

    /// <summary>是否启用 frame-rust 壁纸同步（切换桌面时同步切 frame-rust 壁纸）。</summary>
    public bool EnableFrameRustSync { get; set; }

    /// <summary>每个虚拟桌面对应的 frame-rust 壁纸路径（目录或文件）。</summary>
    public Dictionary<string, string> DesktopFrameRustWallpapers { get; set; } = new();

    /// <summary>
    /// 反序列化 JSON 后 System.Text.Json 默认使用区分大小写的 Dictionary，
    /// 统一归一化为 StringComparer.OrdinalIgnoreCase 以匹配 Windows 文件名和桌面 GUID 语义。
    /// </summary>
    public void NormalizeDictionaries()
    {
        AppTheme ??= "System";
        AppLanguage ??= string.Empty;
        BaselineDesktopKey ??= string.Empty;
        OriginalWallpaper ??= string.Empty;
        Desktops = ToIgnoreCase(Desktops);
        foreach (var key in Desktops.Keys.ToArray())
        {
            Desktops[key] = (Desktops[key] ?? new List<DesktopIcon>())
                .Where(icon => icon is not null)
                .ToList();
        }
        Hotkeys = ToIgnoreCase(Hotkeys);
        HotkeyBindings = ToValidHotkeyBindings(HotkeyBindings);
        DesktopIconSets = ToIgnoreCase(DesktopIconSets);
        PublicDesktopIconSets = ToIgnoreCase(PublicDesktopIconSets);
        foreach (var sets in new[] { DesktopIconSets, PublicDesktopIconSets })
        {
            foreach (var key in sets.Keys.ToArray())
            {
                sets[key] = sets[key]?.Where(IconSyncMath.IsSafeIconFileName).ToList() ?? new List<string>();
            }
        }
        VirtualItemPositions = ToValidPositions(VirtualItemPositions);
        // 手工编辑的 JSON 可能把壁纸路径写成 null 或空串，读取后统一丢弃，避免界面/退出恢复拿到 null 路径
        DesktopWallpapers = ToValidStringMap(DesktopWallpapers);
        DesktopWeWallpapers = ToValidStringMap(DesktopWeWallpapers);
        DesktopLivelyWallpapers = ToValidStringMap(DesktopLivelyWallpapers);
        DesktopFrameRustWallpapers = ToValidStringMap(DesktopFrameRustWallpapers);

        var normalizedSlots = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
        if (IconSlots is not null)
        {
            foreach (var (desktopKey, slots) in IconSlots)
            {
                normalizedSlots[desktopKey] = ToIgnoreCase(slots);
            }
        }
        IconSlots = normalizedSlots;

        var normalizedPositions = new Dictionary<string, Dictionary<string, IconPosition>>(StringComparer.OrdinalIgnoreCase);
        if (IconPositions is not null)
        {
            foreach (var (desktopKey, positions) in IconPositions)
            {
                normalizedPositions[desktopKey] = ToValidPositions(positions);
            }
        }
        IconPositions = normalizedPositions;

        var normalizedByDisplay = new Dictionary<string, Dictionary<string, Dictionary<string, IconPosition>>>(StringComparer.OrdinalIgnoreCase);
        if (IconPositionsByDisplay is not null)
        {
            foreach (var (displaySig, byDesktop) in IconPositionsByDisplay)
            {
                var desktopMap = new Dictionary<string, Dictionary<string, IconPosition>>(StringComparer.OrdinalIgnoreCase);
                if (byDesktop is not null)
                {
                    foreach (var (desktopKey, positions) in byDesktop)
                    {
                        desktopMap[desktopKey] = ToValidPositions(positions);
                    }
                }
                normalizedByDisplay[displaySig] = desktopMap;
            }
        }
        IconPositionsByDisplay = normalizedByDisplay;
    }

    private static Dictionary<string, string> ToValidStringMap(Dictionary<string, string>? source)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (source is not null)
        {
            foreach (var (key, value) in source)
            {
                if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
                {
                    result[key] = value;
                }
            }
        }
        return result;
    }

    private static Dictionary<string, T> ToIgnoreCase<T>(Dictionary<string, T>? source)
    {
        var result = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        if (source is not null)
        {
            foreach (var (key, value) in source)
            {
                result[key] = value;
            }
        }
        return result;
    }

    private static Dictionary<string, HotkeyBinding> ToValidHotkeyBindings(Dictionary<string, HotkeyBinding>? source)
    {
        var result = new Dictionary<string, HotkeyBinding>(StringComparer.OrdinalIgnoreCase);
        if (source is not null)
        {
            foreach (var (key, value) in source)
            {
                // 手工编辑的 JSON 可能把某个绑定写成 null，读取后使用会直接空引用崩溃
                if (!string.IsNullOrWhiteSpace(key) && value is not null)
                {
                    result[key.Trim()] = value;
                }
            }
        }
        return result;
    }

    private static Dictionary<string, IconPosition> ToValidPositions(Dictionary<string, IconPosition>? source)
    {
        var result = new Dictionary<string, IconPosition>(StringComparer.OrdinalIgnoreCase);
        if (source is not null)
        {
            foreach (var (key, value) in source)
            {
                // 手工编辑/损坏的 JSON 可能把某个坐标写成 null，后续读取 X/Y 会直接空引用崩溃
                if (value is not null)
                {
                    result[key] = value;
                }
            }
        }
        return result;
    }
}

/// <summary>单个桌面图标的位置。</summary>
public sealed class IconPosition
{
    public int X { get; set; }
    public int Y { get; set; }
}

/// <summary>
/// 一个桌面图标。X/Y 是虚拟屏幕坐标（多显示器下可为负值）。
/// </summary>
public sealed class DesktopIcon
{
    public string Path { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public double X { get; set; }
    public double Y { get; set; }
    public int MonitorIndex { get; set; }
}
