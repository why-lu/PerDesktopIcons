using PerDesktopIcons.Models;
using PerDesktopIcons.Services;

namespace PerDesktopIcons.Views;

/// <summary>图标列表共享的异步预览加载器，避免桌面管理页与图标库页重复实现。</summary>
internal static class IconPreviewLoader
{
    public static async Task LoadIconsAsync(IReadOnlyList<ManagedIconInfo> items)
    {
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.SourcePath) ||
                !File.Exists(item.SourcePath))
            {
                continue;
            }
            try
            {
                item.Icon = await FileIconService.GetIconAsync(item.SourcePath, 64);
                item.IconStamp = FileIconService.GetFileStamp(item.SourcePath);
            }
            catch (Exception ex)
            {
                AppLogger.Info($"加载图标预览失败 {item.Name}：{ex.Message}");
            }
        }
    }
}
