using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PerDesktopIcons.Models;
using PerDesktopIcons.Services;

namespace PerDesktopIcons.Views;

internal sealed record IconDesktopRequest(IReadOnlyList<ManagedIconInfo> Selection, DesktopSummaryItem Target,
    string CurrentKey, bool KeepOnly);

/// <summary>两页共用同一套跨桌面操作。确认时固定目标和图标，执行前重新核对桌面。</summary>
internal static class IconDesktopActions
{
    public static async Task<string?> ApplyAsync(FrameworkElement owner, AppHost host,
        IconDesktopRequest request, Func<bool> isClosed)
    {
        var (selection, target, currentKey, keepOnly) = request;
        if (selection.Count == 0 || host.Icons is not { } icons || isClosed()) return null;

        var files = selection.Select(i => (i.FileName, i.IsPublic)).ToArray();
        if (keepOnly)
        {
            var subject = files.Length == 1 ? $"「{files[0].FileName}」" : $"这 {files.Length} 个图标";
            var dialog = new ContentDialog
            {
                XamlRoot = owner.XamlRoot,
                RequestedTheme = owner.ActualTheme,
                Title = $"仅保留在“{target.Name}”？",
                Content = $"{subject}将只保留在“{target.Name}”。其他桌面上对应的文件或快捷方式副本也会被移除，无法用 Ctrl+Z 撤销。\n\n想保留原来的副本，请取消后选择“添加到该桌面”。",
                PrimaryButtonText = "仅保留",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || isClosed()) return null;
        }

        var completed = 0;
        var present = 0;
        var conflicts = 0;
        var failed = 0;
        foreach (var (fileName, isPublic) in files)
        {
            if (isClosed()) return null;
            var result = await Task.Run(() =>
                icons.ApplyIconToDesktop(fileName, isPublic, currentKey, target, keepOnly));
            switch (result)
            {
                case IconDesktopResult.Completed:
                    completed++;
                    break;
                case IconDesktopResult.AlreadyPresent:
                    present++;
                    break;
                case IconDesktopResult.DesktopChanged:
                    return $"桌面已变化，已停止整理。已完成 {completed} 项，请重新选择桌面";
                case IconDesktopResult.Conflict:
                    conflicts++;
                    break;
                default:
                    failed++;
                    break;
            }
        }

        var summary = new List<string>();
        if (completed > 0)
        {
            summary.Add(keepOnly
                ? $"已将 {completed} 个图标仅保留在“{target.Name}”"
                : $"已添加 {completed} 个图标到“{target.Name}”");
        }
        if (present > 0) summary.Add($"目标已有 {present} 项，已跳过");
        if (conflicts > 0) summary.Add($"{conflicts} 项同名冲突、被占用或无法读取，已保留原文件");
        if (failed > 0) summary.Add($"{failed} 项未完成，请检查文件和权限");
        return string.Join("。", summary);
    }
}
