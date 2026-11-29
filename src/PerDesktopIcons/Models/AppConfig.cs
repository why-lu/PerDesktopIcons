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

    /// <summary>拖动结束时是否对齐到网格。</summary>
    public bool SnapToGrid { get; set; }

    /// <summary>图标边长（DIP），默认与原生桌面大图标接近。</summary>
    public int IconSize { get; set; } = 48;

    /// <summary>动作 -&gt; 虚拟键码（RegisterHotKey 使用）。</summary>
    public Dictionary<string, int> Hotkeys { get; set; } = new();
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
