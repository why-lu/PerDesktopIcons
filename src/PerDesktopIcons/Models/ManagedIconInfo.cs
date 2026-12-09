using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Media;

namespace PerDesktopIcons.Models;

/// <summary>
/// 图标库中的一项：一个已被纳入管理的桌面图标文件。
/// 支持属性变更通知与原地元数据同步，以便增量 Diff 刷新时保留已有图标位图不闪烁。
/// </summary>
public sealed class ManagedIconInfo : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _fileName = string.Empty;
    private bool _isPublic;
    private string _sourcePath = string.Empty;
    private string _originLabel = string.Empty;
    private string _desktopsLabel = string.Empty;
    private ImageSource? _icon;

    public string Name
    {
        get => _name;
        set => SetField(ref _name, value);
    }

    /// <summary>不含“（公共）”后缀的真实文件名，供移动等操作使用。</summary>
    public string FileName
    {
        get => _fileName;
        set => SetField(ref _fileName, value);
    }

    /// <summary>图标来源：true 为公共桌面，false 为用户桌面。</summary>
    public bool IsPublic
    {
        get => _isPublic;
        set => SetField(ref _isPublic, value);
    }

    /// <summary>可用于拖放的真实文件路径。</summary>
    public string SourcePath
    {
        get => _sourcePath;
        set => SetField(ref _sourcePath, value);
    }

    /// <summary>来源：用户桌面 / 公共桌面。</summary>
    public string OriginLabel
    {
        get => _originLabel;
        set => SetField(ref _originLabel, value);
    }

    /// <summary>出现在哪些虚拟桌面（如“桌面 1、桌面 2”）。</summary>
    public string DesktopsLabel
    {
        get => _desktopsLabel;
        set => SetField(ref _desktopsLabel, value);
    }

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

    /// <summary>原地刷新元数据；若源路径变更则清掉旧位图以便重采。</summary>
    public void UpdateMetadataFrom(ManagedIconInfo source)
    {
        var pathChanged = !string.Equals(_sourcePath, source.SourcePath, StringComparison.OrdinalIgnoreCase);
        Name = source.Name;
        FileName = source.FileName;
        IsPublic = source.IsPublic;
        SourcePath = source.SourcePath;
        OriginLabel = source.OriginLabel;
        DesktopsLabel = source.DesktopsLabel;
        if (pathChanged)
        {
            Icon = source.Icon;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            OnPropertyChanged(name);
        }
    }
}
