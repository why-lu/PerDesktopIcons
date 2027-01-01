using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using PerDesktopIcons.Services;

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
    private string _unknownDesktopDetails = string.Empty;
    private bool _isOnCurrentDesktop;
    private ImageSource? _icon;

    /// <summary>当前 Icon 对应的源文件修改时间戳（用于源文件变化后重新提取真实图标）。</summary>
    public string IconStamp { get; set; } = string.Empty;

    public string Name
    {
        get => _name;
        set
        {
            if (SetField(ref _name, value))
            {
                OnPropertyChanged(nameof(DisplayName));
                OnPropertyChanged(nameof(TooltipText));
            }
        }
    }

    /// <summary>不含“（公共）”后缀的真实文件名，供移动等操作使用。</summary>
    public string FileName
    {
        get => _fileName;
        set
        {
            if (SetField(ref _fileName, value))
            {
                OnPropertyChanged(nameof(DisplayName));
                OnPropertyChanged(nameof(TooltipText));
            }
        }
    }

    /// <summary>图标来源：true 为公共桌面，false 为用户桌面。</summary>
    public bool IsPublic
    {
        get => _isPublic;
        set
        {
            if (SetField(ref _isPublic, value))
            {
                OnPropertyChanged(nameof(IsUser));
                OnPropertyChanged(nameof(ShortOriginLabel));
            }
        }
    }

    public bool IsUser => !_isPublic;

    /// <summary>清爽显示名（隐藏 .lnk/.url 及重复的“（公共）”后缀）。</summary>
    public string DisplayName => UiStateMath.FormatCleanIconDisplayName(_name, _fileName);

    /// <summary>精简来源词（公共 / 用户），降低满屏胶囊视觉噪音。</summary>
    public string ShortOriginLabel => LocalizationService.T(_isPublic ? "Common.Public" : "Common.User");

    public string PublicBadgeLabel => LocalizationService.T("Common.Public");
    public string DeleteFromDesktopTooltip => LocalizationService.T("Desktop.DeleteName");
    public string AlreadyAddedLabel => LocalizationService.T("Library.AlreadyAdded");
    public string QuickAddLabel => LocalizationService.T("Library.Add");
    public string QuickAddName => LocalizationService.T("Library.QuickAddName");
    public string QuickAddTooltip => LocalizationService.T("Library.QuickAddTooltip");
    public string AlreadyOnCurrentTooltip => LocalizationService.T("Library.AlreadyOnCurrentTooltip");

    /// <summary>完整文件名与路径提示，供 Tooltip 查看原始信息。</summary>
    public string TooltipText
    {
        get
        {
            var name = string.IsNullOrWhiteSpace(_fileName) ? _name : _fileName;
            var details = string.IsNullOrEmpty(_unknownDesktopDetails)
                ? ""
                : LocalizationService.Format("Library.TooltipOtherDesktopIds", _unknownDesktopDetails);
            return LocalizationService.Format("Library.TooltipDetails", name, _originLabel, _desktopsLabel, details, _sourcePath).TrimEnd();
        }
    }

    /// <summary>可用于拖放的真实文件路径。</summary>
    public string SourcePath
    {
        get => _sourcePath;
        set
        {
            if (SetField(ref _sourcePath, value))
            {
                OnPropertyChanged(nameof(TooltipText));
            }
        }
    }

    /// <summary>来源：用户桌面 / 公共桌面。</summary>
    public string OriginLabel
    {
        get => _originLabel;
        set
        {
            if (SetField(ref _originLabel, value))
            {
                OnPropertyChanged(nameof(TooltipText));
            }
        }
    }

    /// <summary>出现在哪些虚拟桌面（如“桌面 1、桌面 2”）。</summary>
    public string DesktopsLabel
    {
        get => _desktopsLabel;
        set
        {
            if (SetField(ref _desktopsLabel, value)) OnPropertyChanged(nameof(TooltipText));
        }
    }

    public IReadOnlyList<string> DesktopKeys { get; set; } = Array.Empty<string>();
    public bool IsOnDesktop(string key) => DesktopKeys.Contains(key, StringComparer.OrdinalIgnoreCase);

    public string UnknownDesktopDetails
    {
        get => _unknownDesktopDetails;
        set
        {
            if (SetField(ref _unknownDesktopDetails, value)) OnPropertyChanged(nameof(TooltipText));
        }
    }

    public bool IsOnCurrentDesktop
    {
        get => _isOnCurrentDesktop;
        set
        {
            if (SetField(ref _isOnCurrentDesktop, value)) OnPropertyChanged(nameof(CanQuickAdd));
        }
    }

    public bool CanQuickAdd => !_isOnCurrentDesktop;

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
                OnPropertyChanged(nameof(IconPlaceholderVisibility));
            }
        }
    }

    /// <summary>图标尚未加载（或加载失败）时显示通用文件占位符，避免列表出现空白格子。</summary>
    public Visibility IconPlaceholderVisibility => _icon is null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>原地刷新元数据；若源路径或源文件修改时间变化则清掉旧位图以便重采真实图标。</summary>
    public void UpdateMetadataFrom(ManagedIconInfo source)
    {
        var pathChanged = !string.Equals(_sourcePath, source.SourcePath, StringComparison.OrdinalIgnoreCase);
        Name = source.Name;
        FileName = source.FileName;
        IsPublic = source.IsPublic;
        SourcePath = source.SourcePath;
        OriginLabel = source.OriginLabel;
        DesktopsLabel = source.DesktopsLabel;
        DesktopKeys = source.DesktopKeys;
        UnknownDesktopDetails = source.UnknownDesktopDetails;
        IsOnCurrentDesktop = source.IsOnCurrentDesktop;
        if (pathChanged)
        {
            Icon = source.Icon;
            IconStamp = source.IconStamp;
        }
        else
        {
            var currentStamp = FileIconService.GetFileStamp(_sourcePath);
            if (!string.Equals(IconStamp, currentStamp, StringComparison.Ordinal))
            {
                // 图标文件被重新创建/修改（例如更换快捷方式图标）：清掉旧位图，交由预览加载按新时间戳重新提取
                IconStamp = currentStamp;
                Icon = null;
            }
        }
        NotifyLocalizationChanged();
    }

    /// <summary>
    /// 语言切换后刷新所有依赖 LocalizationService 计算属性的绑定值。
    /// 这些属性本身不带存储字段，切换语言时字段未变不会自动触发 PropertyChanged。
    /// </summary>
    public void NotifyLocalizationChanged()
    {
        OnPropertyChanged(nameof(ShortOriginLabel));
        OnPropertyChanged(nameof(PublicBadgeLabel));
        OnPropertyChanged(nameof(DeleteFromDesktopTooltip));
        OnPropertyChanged(nameof(AlreadyAddedLabel));
        OnPropertyChanged(nameof(QuickAddLabel));
        OnPropertyChanged(nameof(QuickAddName));
        OnPropertyChanged(nameof(QuickAddTooltip));
        OnPropertyChanged(nameof(AlreadyOnCurrentTooltip));
        OnPropertyChanged(nameof(TooltipText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            OnPropertyChanged(name);
            return true;
        }
        return false;
    }
}
