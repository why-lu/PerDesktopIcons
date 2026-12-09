using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PerDesktopIcons.Models;
using PerDesktopIcons.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace PerDesktopIcons.Views;

/// <summary>桌面管理页：负责当前桌面图标列表/网格双视图、增量无闪烁同步、搜索过滤、悬停快捷删除与上下文批量操作。</summary>
public sealed partial class DesktopIconsTab : UserControl
{
    private readonly AppHost _host = App.Host;
    private readonly ObservableCollection<ManagedIconInfo> _icons = new();
    private readonly ObservableCollection<ManagedIconInfo> _iconsView = new();
    private List<DesktopSummaryItem> _desktops = new();
    private int _previewVersion;
    private bool _loading = true;
    private bool _isGridMode;
    private bool _isSyncing;
    private string _syncMessage = string.Empty;
    private bool _syncingSelection;
    private bool _closed;

    public event Action? StateRefreshRequested;
    public event Action<string>? StatusMessage;
    public event Action? UndoRequested;
    public event Action<int>? DesktopSwitchRequested;

    public DesktopIconsTab()
    {
        InitializeComponent();
        IconsList.ItemsSource = _iconsView;
        IconsGrid.ItemsSource = _iconsView;
    }

    public void OnHostClosed()
    {
        _closed = true;
        Interlocked.Increment(ref _previewVersion);
    }

    /// <summary>在虚拟桌面切换等待搬移期间显示顶部流光进度条与同步提示。</summary>
    public void SetSyncing(bool syncing, string? message = null)
    {
        _isSyncing = syncing;
        _syncMessage = syncing ? (message ?? "正在同步当前桌面图标…") : string.Empty;
        SyncProgressBar.Visibility = syncing ? Visibility.Visible : Visibility.Collapsed;
        UpdateIdleHintText();
    }

    /// <summary>同步标题栏快切弹层修改后的“显示当前桌面图标”开关状态。</summary>
    public void SyncOverlayToggleFromShell(bool isVisible)
    {
        _loading = true;
        OverlayToggle.IsOn = isVisible;
        _loading = false;
    }

    public void RefreshState(IReadOnlyList<DesktopSummaryItem> desktops, string currentKey)
    {
        _loading = true;
        _desktops = desktops.ToList();

        var currentInfos = _host.Icons?.GetCurrentIconInfos() ?? Array.Empty<ManagedIconInfo>();
        UiStateMath.SyncCollection(
            _icons,
            currentInfos,
            AreSameIcon,
            (existing, incoming) => existing.UpdateMetadataFrom(incoming));

        ApplyIconFilter();
        _ = LoadPreviewsAsync(_icons.ToList());

        DesktopList.ItemsSource = _desktops;
        DesktopCountBadge.Text = $"{_desktops.Count} 个";
        var currentItem = _desktops.FirstOrDefault(d => d.IsCurrent);
        CurrentDesktopTitleText.Text = currentItem?.Name ?? "虚拟桌面";
        DesktopList.SelectedItem = currentItem;

        var previousTargetKey = (MoveTargetCombo.SelectedItem as DesktopSummaryItem)?.Key;
        MoveTargetCombo.ItemsSource = _desktops;
        var restoredTarget = !string.IsNullOrEmpty(previousTargetKey)
            ? _desktops.FirstOrDefault(d => string.Equals(d.Key, previousTargetKey, StringComparison.OrdinalIgnoreCase))
            : null;
        MoveTargetCombo.SelectedItem = restoredTarget
            ?? _desktops.FirstOrDefault(d => !string.Equals(d.Key, currentKey, StringComparison.OrdinalIgnoreCase))
            ?? _desktops.FirstOrDefault();

        OverlayToggle.IsOn = _host.Icons?.IsVisible ?? true;
        UndoButton.IsEnabled = _host.Icons?.CanUndo ?? false;
        UpdateSelectionBar();

        _loading = false;
    }

    private static bool AreSameIcon(ManagedIconInfo a, ManagedIconInfo b) =>
        a.IsPublic == b.IsPublic &&
        string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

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
        var filtered = _icons
            .Where(info => UiStateMath.MatchesIconFilter(
                info.Name, info.FileName, info.OriginLabel, info.DesktopsLabel, info.IsPublic, query))
            .ToList();

        UiStateMath.SyncCollection(_iconsView, filtered, AreSameIcon);

        var isEmpty = _iconsView.Count == 0;
        EmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (isEmpty)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                EmptyStateIcon.Glyph = "\uE8A9";
                EmptyStateTitle.Text = "当前桌面还没有图标";
                EmptyStateSubtitle.Text = "点击上方“添加图标”或直接把文件拖到这里";
                EmptyActionButton.Content = "添加图标";
            }
            else
            {
                EmptyStateIcon.Glyph = "\uE721";
                EmptyStateTitle.Text = "没有匹配的图标";
                EmptyStateSubtitle.Text = $"未找到包含“{query}”的图标";
                EmptyActionButton.Content = "清除搜索";
            }
        }

        UpdateIdleHintText();
        UpdateSelectionBar();
    }

    private void UpdateIdleHintText()
    {
        var query = IconSearchBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(query))
        {
            CurrentDesktopCountNumber.Text = _icons.Count.ToString();
            CurrentDesktopCountUnit.Text = "个图标";
        }
        else
        {
            CurrentDesktopCountNumber.Text = _iconsView.Count.ToString();
            CurrentDesktopCountUnit.Text = $"/ {_icons.Count} 个图标";
        }

        if (_isSyncing && !string.IsNullOrEmpty(_syncMessage))
        {
            SyncStatusText.Text = _syncMessage;
            SyncStatusText.Visibility = Visibility.Visible;
        }
        else
        {
            SyncStatusText.Visibility = Visibility.Collapsed;
        }
    }

    private void MultiSelectModeButton_Click(object sender, RoutedEventArgs e)
    {
        var selectedSnapshot = ActiveSelector.SelectedItems.OfType<ManagedIconInfo>().ToList();
        var mode = MultiSelectModeButton.IsChecked == true
            ? ListViewSelectionMode.Multiple
            : ListViewSelectionMode.Extended;

        _syncingSelection = true;
        IconsList.SelectionMode = mode;
        IconsGrid.SelectionMode = mode;
        foreach (var item in selectedSnapshot)
        {
            if (_iconsView.Contains(item) && !ActiveSelector.SelectedItems.Contains(item))
            {
                ActiveSelector.SelectedItems.Add(item);
            }
        }
        _syncingSelection = false;
        UpdateSelectionBar();
    }

    private ListViewBase ActiveSelector => _isGridMode ? IconsGrid : IconsList;

    private void ViewModeButton_Click(object sender, RoutedEventArgs e)
    {
        var targetGrid = ReferenceEquals(sender, GridModeButton);
        ListModeButton.IsChecked = !targetGrid;
        GridModeButton.IsChecked = targetGrid;
        if (_isGridMode == targetGrid)
        {
            return;
        }

        var selectedSnapshot = ActiveSelector.SelectedItems.OfType<ManagedIconInfo>().ToList();
        _isGridMode = targetGrid;

        IconsList.Visibility = _isGridMode ? Visibility.Collapsed : Visibility.Visible;
        IconsGrid.Visibility = _isGridMode ? Visibility.Visible : Visibility.Collapsed;

        _syncingSelection = true;
        ActiveSelector.SelectedItems.Clear();
        foreach (var item in selectedSnapshot)
        {
            if (_iconsView.Contains(item))
            {
                ActiveSelector.SelectedItems.Add(item);
            }
        }
        _syncingSelection = false;

        MotionHelper.AnimateFadeIn(ActiveSelector, MotionHelper.MicroMs);
        UpdateSelectionBar();
    }

    private void IconsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && !_syncingSelection && !_isGridMode)
        {
            UpdateSelectionBar();
        }
    }

    private void IconsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && !_syncingSelection && _isGridMode)
        {
            UpdateSelectionBar();
        }
    }

    private void MoveTargetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading)
        {
            UpdateSelectionBar();
        }
    }

    private async Task LoadPreviewsAsync(IReadOnlyList<ManagedIconInfo> items)
    {
        var version = Interlocked.Increment(ref _previewVersion);
        foreach (var item in items)
        {
            if (_closed || version != _previewVersion) return;
            if (item.Icon is not null) continue;
            if (string.IsNullOrWhiteSpace(item.SourcePath) || !File.Exists(item.SourcePath)) continue;
            try
            {
                var icon = await FileIconService.GetIconAsync(item.SourcePath, 32);
                if (_closed || version != _previewVersion) return;
                item.Icon = icon;
            }
            catch (Exception ex)
            {
                AppLogger.Info($"加载图标预览失败 {item.Name}：{ex.Message}");
            }
        }
    }

    private void UpdateSelectionBar()
    {
        var count = ActiveSelector.SelectedItems.Count;
        var hasSelection = count > 0;
        var wasSelectionVisible = SelectionActionBarCard.Visibility == Visibility.Visible;

        SelectionActionBarCard.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;

        if (hasSelection && !wasSelectionVisible && !_loading)
        {
            MotionHelper.AnimateFadeIn(SelectionActionBarCard, MotionHelper.MicroMs);
        }

        if (hasSelection)
        {
            SelectedCountText.Text = $"已选 {count} 项";
            UpButton.IsEnabled = count == 1;
            DownButton.IsEnabled = count == 1;
            MoveToDesktopButton.IsEnabled = MoveTargetCombo.SelectedItem is DesktopSummaryItem;
        }
    }

    private void IconItem_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject root && FindHoverButton(root, "RowDeleteButton") is Button btn)
        {
            btn.IsHitTestVisible = true;
            MotionHelper.AnimateOpacity(btn, 1f, MotionHelper.MicroMs);
        }
    }

    private void IconItem_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject root && FindHoverButton(root, "RowDeleteButton") is Button btn)
        {
            btn.IsHitTestVisible = false;
            MotionHelper.AnimateOpacity(btn, 0f, MotionHelper.MicroMs);
        }
    }

    private static DependencyObject? FindHoverButton(DependencyObject root, string targetName)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && fe.Name == targetName)
            {
                return fe;
            }
            var nested = FindHoverButton(child, targetName);
            if (nested is not null)
            {
                return nested;
            }
        }
        return null;
    }

    private void RowDeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn)
        {
            btn.IsHitTestVisible = false;
            MotionHelper.AnimateOpacity(btn, 0f, 0);
        }
        if ((sender as FrameworkElement)?.DataContext is not ManagedIconInfo info)
        {
            return;
        }
        _host.Icons?.RemoveIcons(new[] { info.Name });
        StateRefreshRequested?.Invoke();
        StatusMessage?.Invoke($"已删除「{info.DisplayName}」（Ctrl+Z 可撤销）");
    }

    private void ClearSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        ActiveSelector.SelectedItems.Clear();
    }

    private void EmptyActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(IconSearchBox.Text))
        {
            IconSearchBox.Text = string.Empty;
        }
        else
        {
            AddButton_Click(sender, e);
        }
    }

    private void IconsSurface_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            DropOverlay.Visibility = Visibility.Collapsed;
            return;
        }
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "加入当前桌面";
        e.DragUIOverride.IsCaptionVisible = true;
        if (DropOverlay.Visibility != Visibility.Visible)
        {
            DropOverlay.Visibility = Visibility.Visible;
            MotionHelper.AnimateFadeIn(DropOverlay, MotionHelper.MicroMs);
        }
    }

    private void IconsSurface_DragLeave(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
    }

    private async void IconsSurface_Drop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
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
                if (await _host.AddIconAsyncFromFile(item.Path))
                {
                    count++;
                }
            }
            if (!_closed && count > 0)
            {
                StateRefreshRequested?.Invoke();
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
        if (!AddButton.IsEnabled) return;
        AddButton.IsEnabled = false;
        try
        {
            if (await _host.AddIconAsync() && !_closed)
            {
                StateRefreshRequested?.Invoke();
                StatusMessage?.Invoke("已添加图标到当前桌面");
            }
        }
        finally
        {
            if (!_closed)
            {
                AddButton.IsEnabled = true;
            }
        }
    }

    private void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = ActiveSelector.SelectedItems.OfType<ManagedIconInfo>().ToList();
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
        if (ActiveSelector.SelectedItems.Count != 1 || ActiveSelector.SelectedItem is not ManagedIconInfo selected)
        {
            return;
        }
        var selectedName = selected.Name;
        var index = _icons.IndexOf(selected);
        var target = UiStateMath.ComputeFilteredMoveTargetIndex(_icons, _iconsView, selected, delta);
        if (index < 0 || target < 0 || target >= _icons.Count || index == target)
        {
            return;
        }
        _host.Icons?.MoveIcon(index, target);
        StateRefreshRequested?.Invoke();
        var reselected = _iconsView.FirstOrDefault(i =>
            string.Equals(i.Name, selectedName, StringComparison.OrdinalIgnoreCase));
        if (reselected is not null)
        {
            ActiveSelector.SelectedItem = reselected;
        }
    }

    private void UpButton_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);

    private void DownButton_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void MoveToDesktopButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = ActiveSelector.SelectedItems.OfType<ManagedIconInfo>().ToList();
        if (selected.Count == 0 || MoveTargetCombo.SelectedItem is not DesktopSummaryItem target || _host.Icons is null)
        {
            return;
        }
        var moved = 0;
        foreach (var info in selected)
        {
            if (string.IsNullOrWhiteSpace(info.FileName))
            {
                AppLogger.Info($"移动到桌面失败：图标缺少文件名（{info.Name}）");
                continue;
            }
            if (_host.Icons.MoveIconToDesktop(info.FileName, info.IsPublic, target.Key))
            {
                moved++;
            }
        }
        if (moved > 0)
        {
            AppLogger.Info($"批量移动 {moved} 个图标到 {target.Name}");
            StateRefreshRequested?.Invoke();
            StatusMessage?.Invoke($"已移动 {moved} 个图标到 {target.Name}");
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => StateRefreshRequested?.Invoke();

    private void DesktopList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        if (DesktopList.SelectedItem is not DesktopSummaryItem item || item.IsCurrent)
        {
            return;
        }
        var index = item.Index - 1;
        if (index >= 0 && index < _desktops.Count)
        {
            DesktopSwitchRequested?.Invoke(index);
        }
    }

    private void OverlayToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _host.Icons?.SetVisible(OverlayToggle.IsOn);
    }
}
