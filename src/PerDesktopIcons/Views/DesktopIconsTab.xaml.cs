using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PerDesktopIcons.Models;
using PerDesktopIcons.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace PerDesktopIcons.Views;

/// <summary>桌面管理页签：负责当前桌面图标列表、搜索过滤、排序、批量删除/撤销、跨桌面移动与基础开关。</summary>
public sealed partial class DesktopIconsTab : UserControl
{
    private readonly AppHost _host = App.Host;
    private readonly ObservableCollection<ManagedIconInfo> _icons = new();
    private readonly ObservableCollection<ManagedIconInfo> _iconsView = new();
    private List<Guid> _desktopIds = new();
    private bool _loading = true;

    public event Action? StateRefreshRequested;
    public event Action<string>? StatusMessage;
    public event Action? UndoRequested;

    public DesktopIconsTab()
    {
        InitializeComponent();
        IconsList.ItemsSource = _iconsView;
    }

    public void RefreshState(IReadOnlyList<Guid> desktopIds, IReadOnlyList<string> desktopLabels, string currentKey)
    {
        _loading = true;
        _desktopIds = desktopIds.ToList();

        var currentInfos = _host.Icons?.GetCurrentIconInfos() ?? Array.Empty<ManagedIconInfo>();
        _icons.Clear();
        foreach (var info in currentInfos)
        {
            _icons.Add(info);
        }
        ApplyIconFilter();
        _ = IconPreviewLoader.LoadIconsAsync(_icons.ToList());

        DesktopList.ItemsSource = desktopLabels;
        MoveTargetCombo.ItemsSource = desktopLabels;
        if (MoveTargetCombo.SelectedIndex < 0)
        {
            var firstOther = _desktopIds.FindIndex(id => id.ToString("N") != currentKey);
            if (firstOther >= 0)
            {
                MoveTargetCombo.SelectedIndex = firstOther;
            }
        }

        OverlayToggle.IsOn = _host.Icons?.IsVisible ?? true;
        AutoStartToggle.IsOn = AutostartService.IsEnabled();
        LogToggle.IsOn = _host.Config.Current.EnableLog;
        UndoButton.IsEnabled = _host.Icons?.CanUndo ?? false;

        _loading = false;
    }

    public void UpdateUndoEnabled(bool canUndo) => UndoButton.IsEnabled = canUndo;

    private void IconSearchBox_TextChanged(object sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (!_loading)
        {
            ApplyIconFilter();
        }
    }

    private void ApplyIconFilter()
    {
        var query = IconSearchBox.Text?.Trim() ?? string.Empty;
        _iconsView.Clear();
        foreach (var info in _icons)
        {
            if (MatchesSearch(info, query))
            {
                _iconsView.Add(info);
            }
        }
        IconsEmptyText.Text = string.IsNullOrWhiteSpace(query)
            ? "当前桌面还没有图标，点【添加图标…】开始"
            : "没有匹配的图标，试试其它关键词";
        IconsEmptyText.Visibility = _iconsView.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool MatchesSearch(ManagedIconInfo info, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }
        return info.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || info.FileName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || info.OriginLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
            || info.DesktopsLabel.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void IconsList_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "加入当前桌面";
        e.DragUIOverride.IsCaptionVisible = true;
    }

    private async void IconsList_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var count = 0;
            foreach (var item in items.OfType<StorageFile>())
            {
                await _host.AddIconAsyncFromFile(item.Path);
                count++;
            }
            StateRefreshRequested?.Invoke();
            if (count > 0)
            {
                StatusMessage?.Invoke($"已添加 {count} 个图标到当前桌面");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"拖入当前桌面失败：{ex.Message}");
        }
    }

    private async void AddButton_Click(object sender, RoutedEventArgs e)
    {
        await _host.AddIconAsync();
        StateRefreshRequested?.Invoke();
        StatusMessage?.Invoke("已添加图标到当前桌面");
    }

    private void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = IconsList.SelectedItems.OfType<ManagedIconInfo>().ToList();
        if (selected.Count > 0)
        {
            _host.Icons?.RemoveIcons(selected.Select(i => i.Name));
            StateRefreshRequested?.Invoke();
            StatusMessage?.Invoke($"已删除 {selected.Count} 个图标（Ctrl+Z 可撤销）");
        }
    }

    private void UndoButton_Click(object sender, RoutedEventArgs e) => UndoRequested?.Invoke();

    private void MoveSelected(int delta)
    {
        if (IconsList.SelectedItem is not ManagedIconInfo selected)
        {
            return;
        }
        var index = _icons.IndexOf(selected);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= _icons.Count)
        {
            return;
        }
        _host.Icons?.MoveIcon(index, target);
        StateRefreshRequested?.Invoke();
        IconsList.SelectedItem = _iconsView.FirstOrDefault(i => ReferenceEquals(i, selected));
    }

    private void UpButton_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);

    private void DownButton_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void MoveToDesktopButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = IconsList.SelectedItems.OfType<ManagedIconInfo>().ToList();
        var targetIndex = MoveTargetCombo.SelectedIndex;
        if (selected.Count == 0 || targetIndex < 0 || targetIndex >= _desktopIds.Count || _host.Icons is null)
        {
            return;
        }
        var targetKey = _desktopIds[targetIndex].ToString("N");
        var moved = 0;
        foreach (var info in selected)
        {
            if (string.IsNullOrWhiteSpace(info.FileName))
            {
                AppLogger.Info($"移动到桌面失败：图标缺少文件名（{info.Name}）");
                continue;
            }
            if (_host.Icons.MoveIconToDesktop(info.FileName, info.IsPublic, targetKey))
            {
                moved++;
            }
        }
        if (moved > 0)
        {
            AppLogger.Info($"批量移动 {moved} 个图标到桌面 {targetIndex + 1}");
            StateRefreshRequested?.Invoke();
            StatusMessage?.Invoke($"已移动 {moved} 个图标到桌面 {targetIndex + 1}");
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => StateRefreshRequested?.Invoke();

    private async void DesktopList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        var index = DesktopList.SelectedIndex;
        if (index >= 0 && index < _desktopIds.Count)
        {
            _host.Desktops.SwitchTo(index);
            await Task.Delay(900);
            StateRefreshRequested?.Invoke();
            await Task.Delay(4000);
            StateRefreshRequested?.Invoke();
        }
    }

    private void OverlayToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _host.Icons?.SetVisible(OverlayToggle.IsOn);
    }

    private void AutoStartToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var ok = AutostartService.SetEnabled(AutoStartToggle.IsOn);
        if (!ok)
        {
            _loading = true;
            AutoStartToggle.IsOn = !AutoStartToggle.IsOn;
            _loading = false;
        }
    }

    private void LogToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _host.Config.Current.EnableLog = LogToggle.IsOn;
        _host.Config.Save();
        AppLogger.SetEnabled(LogToggle.IsOn);
    }
}
