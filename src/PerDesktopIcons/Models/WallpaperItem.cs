using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Media;
using PerDesktopIcons.Services;

namespace PerDesktopIcons.Models;

/// <summary>系统壁纸项：文件路径 + 异步加载的缩略图预览 + 当前桌面生效标记。</summary>
public sealed class WallpaperItem : INotifyPropertyChanged
{
    private ImageSource? _preview;
    private bool _isApplied;

    public string Path { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;

    /// <summary>预览图文件路径（WE 壁纸用 preview.gif/jpg）；为空则直接用 Path 生成缩略图。</summary>
    public string PreviewPath { get; set; } = string.Empty;

    public ImageSource? Preview
    {
        get => _preview;
        set
        {
            if (!ReferenceEquals(_preview, value))
            {
                _preview = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>壁纸卡片“当前生效”角标的本地化提示文本。</summary>
    public string ActiveTooltip => LocalizationService.T("Wallpaper.ActiveTileTooltip");

    /// <summary>自定义壁纸卡片删除按钮的本地化提示文本。</summary>
    public string DeleteTooltip => LocalizationService.T("Wallpaper.CustomDeleteTooltip");

    /// <summary>语言切换后刷新依赖 LocalizationService 计算的提示文本。</summary>
    public void NotifyLocalizationChanged()
    {
        OnPropertyChanged(nameof(ActiveTooltip));
        OnPropertyChanged(nameof(DeleteTooltip));
    }

    /// <summary>该壁纸是否为当前桌面正在生效的壁纸（用于在壁纸墙上显示已生效角标）。</summary>
    public bool IsApplied
    {
        get => _isApplied;
        set
        {
            if (_isApplied != value)
            {
                _isApplied = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
