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
    private bool _applying;
    private bool _adding;
    private bool _removing;
    private string _currentKey = string.Empty;
    private string _syncMessage = string.Empty;
    private bool _syncingSelection;
    private bool _closed;

    internal event Action<IconDesktopRequest>? DesktopActionRequested;
    internal event Action? BrowseLibraryRequested;
    public event Action? StateRefreshRequested;
    public event Action<string>? StatusMessage;
    public event Action? UndoRequested;
    public event Action<int>? DesktopSwitchRequested;

    public DesktopIconsTab()
    {
        InitializeComponent();
        IconsList.ItemsSource = _iconsView;
        IconsGrid.ItemsSource = _iconsView;
        LocalizationService.LanguageChanged += OnLanguageChanged;
        ApplyLocalization();
    }

    public void OnHostClosed()
    {
        _closed = true;
        LocalizationService.LanguageChanged -= OnLanguageChanged;
        Interlocked.Increment(ref _previewVersion);
    }

    private void OnLanguageChanged()
    {
        if (_closed) return;
        ApplyLocalization();
        foreach (var icon in _icons)
        {
            icon.NotifyLocalizationChanged();
        }
        ApplyIconFilter();
        UpdateSelectionBar();
    }

    public void ApplyLocalization()
    {
        DesktopPageTitle.Text = LocalizationService.T("Desktop.Title");
        IconSearchBox.PlaceholderText = LocalizationService.T("Desktop.SearchPlaceholder");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ListModeButton, LocalizationService.T("Desktop.ViewList"));
        ToolTipService.SetToolTip(ListModeButton, LocalizationService.T("Desktop.ViewList"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(GridModeButton, LocalizationService.T("Desktop.ViewGrid"));
        ToolTipService.SetToolTip(GridModeButton, LocalizationService.T("Desktop.ViewGrid"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MultiSelectModeButton, LocalizationService.T("Desktop.MultiSelectName"));
        ToolTipService.SetToolTip(MultiSelectModeButton, LocalizationService.T("Desktop.MultiSelectTooltip"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(UndoButton, LocalizationService.T("Desktop.UndoName"));
        ToolTipService.SetToolTip(UndoButton, LocalizationService.T("Desktop.UndoTooltip"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RefreshButton, LocalizationService.T("Desktop.RefreshName"));
        ToolTipService.SetToolTip(RefreshButton, LocalizationService.T("Desktop.RefreshTooltip"));
        AddButtonText.Text = LocalizationService.T("Desktop.AddIcon");
        BrowseLibraryButtonText.Text = LocalizationService.T("Desktop.BrowseIconLibrary");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(BrowseLibraryButton, LocalizationService.T("Desktop.BrowseIconLibrary"));
        ToolTipService.SetToolTip(BrowseLibraryButton, LocalizationService.T("Desktop.BrowseIconLibraryTooltip"));

        DesktopIdleHint.Text = LocalizationService.T("Desktop.IdleHint");
        SelectAllDesktopButton.Content = LocalizationService.T("Common.SelectAll");
        MoveTargetCombo.PlaceholderText = LocalizationService.T("Desktop.TargetDesktopPlaceholder");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MoveTargetCombo, LocalizationService.T("Desktop.TargetDesktopPlaceholder"));
        AddToDesktopButton.Content = LocalizationService.T("Desktop.AddToDesktop");
        ToolTipService.SetToolTip(AddToDesktopButton, LocalizationService.T("Desktop.AddToDesktopTooltip"));
        MoveToDesktopButton.Content = LocalizationService.T("Desktop.KeepOnlyHere");
        ToolTipService.SetToolTip(MoveToDesktopButton, LocalizationService.T("Desktop.KeepOnlyHereTooltip"));

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(UpButton, LocalizationService.T("Desktop.MoveUpName"));
        ToolTipService.SetToolTip(UpButton, LocalizationService.T("Desktop.MoveUpTooltip"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(DownButton, LocalizationService.T("Desktop.MoveDownName"));
        ToolTipService.SetToolTip(DownButton, LocalizationService.T("Desktop.MoveDownTooltip"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RemoveButton, LocalizationService.T("Desktop.DeleteName"));
        ToolTipService.SetToolTip(RemoveButton, LocalizationService.T("Desktop.DeleteTooltip"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ClearSelectionButton, LocalizationService.T("Desktop.ClearSelectionTooltip"));
        ToolTipService.SetToolTip(ClearSelectionButton, LocalizationService.T("Desktop.ClearSelectionTooltip"));

        DropOverlayText.Text = LocalizationService.T("Desktop.DropOverlay");
        SwitchDesktopHeaderText.Text = LocalizationService.T("Desktop.SwitchDesktopTitle");
        ShowIconsTitleText.Text = LocalizationService.T("Desktop.ShowCurrentIcons");
        ShowIconsHintText.Text = LocalizationService.T("Desktop.ShowCurrentIconsHint");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(OverlayToggle, LocalizationService.T("Desktop.ShowCurrentIcons"));
        ShortcutSwitchLabel.Text = LocalizationService.T("Desktop.ShortcutSwitch");
        ShortcutToggleLabel.Text = LocalizationService.T("Desktop.ShortcutToggle");
    }

    /// <summary>在虚拟桌面切换等待搬移期间显示顶部流光进度条与同步提示。</summary>
    public void SetBusy(bool syncing, bool applying, string? message = null)
    {
        _isSyncing = syncing;
        _applying = applying;
        var enabled = !syncing && !applying && !_removing;
        IconsList.IsEnabled = IconsGrid.IsEnabled = OverlayToggle.IsEnabled = enabled;
        AddButton.IsEnabled = enabled && !_adding;
        BrowseLibraryButton.IsEnabled = enabled;
        DesktopList.IsEnabled = !applying && !_removing;
        UndoButton.IsEnabled = enabled && _host.Icons?.CanUndo == true;
        _syncMessage = syncing ? (message ?? LocalizationService.T("Desktop.SyncingDefault")) : string.Empty;
        SyncProgressBar.Visibility = syncing ? Visibility.Visible : Visibility.Collapsed;
        UpdateIdleHintText();
        UpdateSelectionBar();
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
        if (!string.Equals(_currentKey, currentKey, StringComparison.OrdinalIgnoreCase))
        {
            IconsList.SelectedItems.Clear();
            IconsGrid.SelectedItems.Clear();
            _currentKey = currentKey;
        }

        var currentInfos = _host.Icons?.GetCurrentIconInfos() ?? Array.Empty<ManagedIconInfo>();
        UiStateMath.SyncCollection(
            _icons,
            currentInfos,
            AreSameIcon,
            (existing, incoming) => existing.UpdateMetadataFrom(incoming));

        ApplyIconFilter();
        _ = LoadPreviewsAsync(_icons.ToList());

        DesktopList.ItemsSource = _desktops;
        DesktopCountBadge.Text = LocalizationService.Format("Desktop.DesktopCountBadge", _desktops.Count);
        var currentItem = _desktops.FirstOrDefault(d => d.IsCurrent);
        CurrentDesktopTitleText.Text = currentItem?.Name ?? LocalizationService.T("Desktop.VirtualDesktop");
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
        UpdateUndoEnabled(_host.Icons?.CanUndo ?? false);
        UpdateSelectionBar();

        _loading = false;
    }

    private static bool AreSameIcon(ManagedIconInfo a, ManagedIconInfo b) =>
        a.IsPublic == b.IsPublic &&
        string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

    public void UpdateUndoEnabled(bool canUndo) => UndoButton.IsEnabled = canUndo && !_applying && !_isSyncing && !_removing;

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
                EmptyStateTitle.Text = LocalizationService.T("Desktop.EmptyTitle");
                EmptyStateSubtitle.Text = LocalizationService.T("Desktop.EmptySubtitle");
                EmptyActionButton.Content = LocalizationService.T("Desktop.AddIcon");
            }
            else
            {
                EmptyStateIcon.Glyph = "\uE721";
                EmptyStateTitle.Text = LocalizationService.T("Desktop.NoMatchTitle");
                EmptyStateSubtitle.Text = LocalizationService.Format("Desktop.NoMatchSubtitle", query);
                EmptyActionButton.Content = LocalizationService.T("Desktop.ClearSearch");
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
            CurrentDesktopCountUnit.Text = LocalizationService.T("Desktop.CountUnit");
        }
        else
        {
            CurrentDesktopCountNumber.Text = _iconsView.Count.ToString();
            CurrentDesktopCountUnit.Text = LocalizationService.Format("Desktop.CountUnitFiltered", _icons.Count);
        }

        DesktopIdleHint.Visibility = _isSyncing ? Visibility.Collapsed : Visibility.Visible;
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
        var changed = hasSelection != (SelectionActionBar.Visibility == Visibility.Visible);
        DesktopIdleBar.Visibility = hasSelection ? Visibility.Collapsed : Visibility.Visible;
        SelectionActionBar.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
        SelectAllDesktopButton.IsEnabled = _iconsView.Count > 0 && !_isSyncing && !_applying;
        if (changed && !_loading)
        {
            MotionHelper.AnimateFadeIn(hasSelection ? SelectionActionBar : DesktopIdleBar, MotionHelper.MicroMs);
        }

        var enabled = !_isSyncing && !_applying && !_removing;
        SelectedCountText.Text = _applying || _removing
            ? LocalizationService.T("Desktop.Organizing")
            : LocalizationService.Format("Desktop.SelectedCount", count);
        var index = count == 1 && ActiveSelector.SelectedItem is ManagedIconInfo info
            ? _iconsView.IndexOf(info) : -1;
        UpButton.IsEnabled = enabled && index > 0;
        DownButton.IsEnabled = enabled && index >= 0 && index < _iconsView.Count - 1;
        MoveTargetCombo.IsEnabled = enabled;
        RemoveButton.IsEnabled = enabled;
        AddToDesktopButton.IsEnabled = enabled && MoveTargetCombo.SelectedItem is DesktopSummaryItem { IsCurrent: false };
        MoveToDesktopButton.IsEnabled = enabled && MoveTargetCombo.SelectedItem is DesktopSummaryItem;
    }

    private void SelectAllDesktopButton_Click(object sender, RoutedEventArgs e) => ActiveSelector.SelectAll();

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
        if (_closed || _applying || _isSyncing) return;
        if (sender is Button btn)
        {
            btn.IsHitTestVisible = false;
            MotionHelper.AnimateOpacity(btn, 0f, 0);
        }
        if ((sender as FrameworkElement)?.DataContext is not ManagedIconInfo info)
        {
            return;
        }
        _ = RemoveFromCurrentAsync(new[] { info });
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
        if (_closed || _isSyncing || _applying || !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            DropOverlay.Visibility = Visibility.Collapsed;
            return;
        }
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = LocalizationService.T("Desktop.DragCaption");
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
        if (_closed || _isSyncing || _applying || !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }
        try
        {
            var desktopKey = _currentKey;
            var items = await e.DataView.GetStorageItemsAsync();
            var count = 0;
            foreach (var item in items.OfType<StorageFile>())
            {
                if (_closed || _isSyncing || _applying || desktopKey != _currentKey) break;
                if (await _host.AddIconAsyncFromFile(item.Path))
                {
                    count++;
                }
            }
            if (!_closed && count > 0)
            {
                StateRefreshRequested?.Invoke();
                StatusMessage?.Invoke(LocalizationService.Format("Desktop.Status.AddedMultiple", count));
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
        _adding = true;
        AddButton.IsEnabled = false;
        try
        {
            if (await _host.AddIconAsync() && !_closed)
            {
                StateRefreshRequested?.Invoke();
                StatusMessage?.Invoke(LocalizationService.T("Desktop.Status.AddedSingle"));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"添加图标异常：{ex.Message}");
            if (!_closed)
            {
                StatusMessage?.Invoke(LocalizationService.T("Desktop.Status.AddFailed"));
            }
        }
        finally
        {
            if (!_closed)
            {
                _adding = false;
                AddButton.IsEnabled = !_isSyncing && !_applying;
                BrowseLibraryButton.IsEnabled = !_isSyncing && !_applying;
            }
        }
    }

    private void BrowseLibraryButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isSyncing && !_applying && !_closed)
        {
            BrowseLibraryRequested?.Invoke();
        }
    }

    private void RemoveButton_Click(object sender, RoutedEventArgs e) =>
        _ = RemoveFromCurrentAsync(ActiveSelector.SelectedItems.OfType<ManagedIconInfo>().ToList());

    private async Task RemoveFromCurrentAsync(IReadOnlyList<ManagedIconInfo> selected)
    {
        if (_closed || _applying || _isSyncing || _removing || selected.Count == 0) return;
        var key = _currentKey;
        var targets = selected.Select(i => (i.FileName, i.IsPublic)).ToList();
        _removing = true;
        UpdateSelectionBar();
        try
        {
            // 删除前要先把全部受管理文件写入恢复快照，放到后台线程避免删除图标时界面无响应。
            var removed = await Task.Run(() => _host.Icons?.RemoveIcons(targets, key) ?? 0);
            if (_closed) return;
            StateRefreshRequested?.Invoke();
            var detail = selected.Count == 1
                ? LocalizationService.Format("Actions.SubjectSingle", selected[0].DisplayName)
                : $"{removed} {LocalizationService.T("Desktop.CountUnit")}";
            StatusMessage?.Invoke(removed == selected.Count
                ? LocalizationService.Format("Desktop.Status.RemovedAll", detail)
                : LocalizationService.Format("Desktop.Status.RemovedPartial", removed, selected.Count - removed));
        }
        catch (Exception ex)
        {
            AppLogger.Info($"删除桌面图标异常：{ex.Message}");
            if (!_closed)
            {
                StatusMessage?.Invoke(LocalizationService.Format("Desktop.Status.RemovedPartial", 0, selected.Count));
            }
        }
        finally
        {
            _removing = false;
            if (!_closed) UpdateSelectionBar();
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
        _host.Icons?.MoveIcon(index, target, _currentKey);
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

    private void AddToDesktopButton_Click(object sender, RoutedEventArgs e) => RequestSelection(false);

    private void MoveToDesktopButton_Click(object sender, RoutedEventArgs e) => RequestSelection(true);

    private void RequestSelection(bool keepOnly)
    {
        if (_closed || _applying || _isSyncing || MoveTargetCombo.SelectedItem is not DesktopSummaryItem target)
        {
            return;
        }
        var selected = ActiveSelector.SelectedItems.OfType<ManagedIconInfo>().ToList();
        if (selected.Count > 0) DesktopActionRequested?.Invoke(new(selected, target, _currentKey, keepOnly));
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
