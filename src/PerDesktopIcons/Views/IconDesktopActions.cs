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
            var subject = files.Length == 1
                ? LocalizationService.Format("Actions.SubjectSingle", files[0].FileName)
                : LocalizationService.Format("Actions.SubjectMultiple", files.Length);
            var dialog = new ContentDialog
            {
                XamlRoot = owner.XamlRoot,
                RequestedTheme = owner.ActualTheme,
                FlowDirection = LocalizationService.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                Title = LocalizationService.Format("Actions.KeepOnlyTitle", target.Name),
                Content = LocalizationService.Format("Actions.KeepOnlyContent", subject, target.Name),
                PrimaryButtonText = LocalizationService.T("Actions.KeepOnlyConfirm"),
                CloseButtonText = LocalizationService.T("Common.Cancel"),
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
                    return LocalizationService.Format("Actions.DesktopChanged", completed);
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
                ? LocalizationService.Format("Actions.KeptOnlyResult", completed, target.Name)
                : LocalizationService.Format("Actions.AddedResult", completed, target.Name));
        }
        if (present > 0) summary.Add(LocalizationService.Format("Actions.SkippedExisting", present));
        if (conflicts > 0) summary.Add(LocalizationService.Format("Actions.ConflictsSkipped", conflicts));
        if (failed > 0) summary.Add(LocalizationService.Format("Actions.FailedItems", failed));
        return string.Join(LocalizationService.SentenceSeparator, summary);
    }
}
