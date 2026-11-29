using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Media;

namespace PerDesktopIcons.Models;

/// <summary>系统壁纸项：文件路径 + 异步加载的缩略图预览。</summary>
public sealed class WallpaperItem : INotifyPropertyChanged
{
    private ImageSource? _preview;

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

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
