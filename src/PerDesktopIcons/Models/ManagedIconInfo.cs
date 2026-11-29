using Microsoft.UI.Xaml.Media.Imaging;

namespace PerDesktopIcons.Models;

/// <summary>
/// 图标库中的一项：一个已被纳入管理的桌面图标文件。
/// SourcePath 始终指向磁盘上真实存在的文件（真实桌面或分组文件夹），供拖放使用。
/// Icon 是异步加载好的真实文件图标预览，避免拖动时再做异步操作。
/// </summary>
public sealed class ManagedIconInfo
{
    public string Name { get; set; } = string.Empty;

    /// <summary>可用于拖放的真实文件路径。</summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>来源：用户桌面 / 公共桌面。</summary>
    public string OriginLabel { get; set; } = string.Empty;

    /// <summary>出现在哪些虚拟桌面（如“桌面 1、桌面 2”）。</summary>
    public string DesktopsLabel { get; set; } = string.Empty;

    /// <summary>文件的真实图标预览（异步预加载）。</summary>
    public BitmapImage? Icon { get; set; }
}
