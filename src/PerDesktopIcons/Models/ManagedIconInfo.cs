using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Media;

namespace PerDesktopIcons.Models;

/// <summary>
/// 图标库中的一项：一个已被纳入管理的桌面图标文件。
/// Icon 是异步加载的真实图标预览；实现 INotifyPropertyChanged 以便加载完后 UI 自动刷新。
/// </summary>
public sealed class ManagedIconInfo : INotifyPropertyChanged
{
    private ImageSource? _icon;

    public string Name { get; set; } = string.Empty;

    /// <summary>不含“（公共）”后缀的真实文件名，供移动等操作使用。</summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>图标来源：true 为公共桌面，false 为用户桌面。</summary>
    public bool IsPublic { get; set; }

    /// <summary>可用于拖放的真实文件路径。</summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>来源：用户桌面 / 公共桌面。</summary>
    public string OriginLabel { get; set; } = string.Empty;

    /// <summary>出现在哪些虚拟桌面（如“桌面 1、桌面 2”）。</summary>
    public string DesktopsLabel { get; set; } = string.Empty;

    /// <summary>文件的真实图标预览（异步预加载，加载完通知 UI 刷新）。</summary>
    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            if (!ReferenceEquals(_icon, value))
            {
                _icon = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
