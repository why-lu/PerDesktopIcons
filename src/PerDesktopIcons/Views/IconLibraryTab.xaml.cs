using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PerDesktopIcons.Models;
using PerDesktopIcons.Services;

namespace PerDesktopIcons.Views;

/// <summary>图标库页：按物理文件汇总所有桌面的图标，支持增量同步、来源筛选、列表/网格双视图、悬停单键加入与批量移动。</summary>
public sealed partial class IconLibraryTab : UserControl
{
    private readonly AppHost _host = App.Host;
    private readonly ObservableCollection<ManagedIconInfo> _library = new();
    private readonly ObservableCollection<ManagedIconInfo> _libraryView = new();
    private List<DesktopSummaryItem> _desktops = new();
    private UiStateMath.IconOriginFilter _originFilter = UiStateMath.IconOriginFilter.All;
    private bool _isGridMode;
    private bool _syncingSelection;
    private bool _loading = true;
    private bool _closed;
    private bool _addingFromLibrary;
    private int _loadVersion;

    public event Action? StateRefreshRequested;
    public event Action<string>? StatusMessage;

    public IconLibraryTab()
    {
        InitializeComponent();
        LibraryList.ItemsSource = _libraryView;
        LibraryGrid.ItemsSource = _libraryView;
    }

    public void OnHostClosed()
    {
        _closed = true;
        Interlocked.Increment(ref _loadVersion);
    }

    private ListViewBase ActiveSelector => _isGridMode ? LibraryGrid : LibraryList;

    public void RefreshState(IReadOnlyList<DesktopSummaryItem> desktops, string currentKey)
    {
        _loading = true;
        _desktops = desktops.ToList();

        var previousTargetKey = (LibraryMoveTargetCombo.SelectedItem as DesktopSummaryItem)?.Key;
        LibraryMoveTargetCombo.ItemsSource = _desktops;
        var restoredTarget = !string.IsNullOrEmpty(previousTargetKey)
            ? _desktops.FirstOrDefault(d => string.Equals(d.Key, previousTargetKey, StringComparison.OrdinalIgnoreCase))
            : null;
        LibraryMoveTargetCombo.SelectedItem = restoredTarget
            ?? _desktops.FirstOrDefault(d => !string.Equals(d.Key, currentKey, StringComparison.OrdinalIgnoreCase))
            ?? _desktops.FirstOrDefault();

        _ = LoadLibraryAsync();
        UpdateLibraryCountText();
        UpdateSelectionControls();
        _loading = false;
    }

    private static bool AreSameLibraryItem(ManagedIconInfo a, ManagedIconInfo b) =>
        a.IsPublic == b.IsPublic &&
        string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

    private async Task LoadLibraryAsync()
    {
        var version = Interlocked.Increment(ref _loadVersion);
        var infos = _host.Icons?.GetManagedIcons() ?? Array.Empty<ManagedIconInfo>();
        var snapshot = infos.ToList();
        AppLogger.Info($"图标库加载：共 {snapshot.Count} 项");

        UiStateMath.SyncCollection(
            _library,
            snapshot,
            AreSameLibraryItem,
            (existing, incoming) => existing.UpdateMetadataFrom(incoming));

        ApplyLibraryFilter();

        foreach (var item in _library.ToList())
        {
            if (_closed || version != _loadVersion)
            {
                return;
            }
            if (item.Icon is not null)
            {
                continue;
            }
            if (string.IsNullOrWhiteSpace(item.SourcePath) || !File.Exists(item.SourcePath))
            {
                continue;
            }
            try
            {
                var icon = await FileIconService.GetIconAsync(item.SourcePath, 32);
                if (_closed || version != _loadVersion)
                {
                    return;
                }
                item.Icon = icon;
            }
            catch (Exception ex)
            {
                AppLogger.Info($"加载图标预览失败 {item.Name}：{ex.Message}");
            }
        }
    }

    private void LibrarySearchBox_TextChanged(object sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (!_loading)
        {
            ApplyLibraryFilter();
        }
    }

    private void OriginFilterChip_Click(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, FilterUserChip))
        {
            _originFilter = UiStateMath.IconOriginFilter.User;
        }
        else if (ReferenceEquals(sender, FilterPublicChip))
        {
            _originFilter = UiStateMath.IconOriginFilter.Public;
        }
        else
        {
            _originFilter = UiStateMath.IconOriginFilter.All;
        }

        FilterAllChip.IsChecked = _originFilter == UiStateMath.IconOriginFilter.All;
        FilterUserChip.IsChecked = _originFilter == UiStateMath.IconOriginFilter.User;
        FilterPublicChip.IsChecked = _originFilter == UiStateMath.IconOriginFilter.Public;

        ApplyLibraryFilter();
    }

    private void LibraryViewModeButton_Click(object sender, RoutedEventArgs e)
    {
        var targetGrid = ReferenceEquals(sender, LibraryGridModeButton);
        LibraryListModeButton.IsChecked = !targetGrid;
        LibraryGridModeButton.IsChecked = targetGrid;
        if (_isGridMode == targetGrid)
        {
            return;
        }

        var selectedSnapshot = ActiveSelector.SelectedItems.OfType<ManagedIconInfo>().ToList();
        _isGridMode = targetGrid;

        LibraryList.Visibility = _isGridMode ? Visibility.Collapsed : Visibility.Visible;
        LibraryGrid.Visibility = _isGridMode ? Visibility.Visible : Visibility.Collapsed;

        _syncingSelection = true;
        ActiveSelector.SelectedItems.Clear();
        foreach (var item in selectedSnapshot)
        {
            if (_libraryView.Contains(item))
            {
                ActiveSelector.SelectedItems.Add(item);
            }
        }
        _syncingSelection = false;

        MotionHelper.AnimateFadeIn(ActiveSelector, MotionHelper.MicroMs);
        UpdateSelectionControls();
    }

    private void LibraryMultiSelectButton_Click(object sender, RoutedEventArgs e)
    {
        var selectedSnapshot = ActiveSelector.SelectedItems.OfType<ManagedIconInfo>().ToList();
        var mode = LibraryMultiSelectButton.IsChecked == true
            ? ListViewSelectionMode.Multiple
            : ListViewSelectionMode.Extended;

        _syncingSelection = true;
        LibraryList.SelectionMode = mode;
        LibraryGrid.SelectionMode = mode;
        foreach (var item in selectedSnapshot)
        {
            if (_libraryView.Contains(item) && !ActiveSelector.SelectedItems.Contains(item))
            {
                ActiveSelector.SelectedItems.Add(item);
            }
        }
        _syncingSelection = false;
        UpdateSelectionControls();
    }

    private void ApplyLibraryFilter()
    {
        var query = LibrarySearchBox.Text?.Trim() ?? string.Empty;
        var filtered = _library
            .Where(info => UiStateMath.MatchesIconFilter(
                info.Name,
                info.FileName,
                info.OriginLabel,
                info.DesktopsLabel,
                info.IsPublic,
                query,
                _originFilter,
                matchDesktopsLabel: true))
            .ToList();

        UiStateMath.SyncCollection(_libraryView, filtered, AreSameLibraryItem);

        var isEmpty = _libraryView.Count == 0;
        LibraryEmptyPanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (isEmpty)
        {
            var hasFilter = !string.IsNullOrWhiteSpace(query) || _originFilter != UiStateMath.IconOriginFilter.All;
            LibraryEmptyIcon.Glyph = hasFilter ? "\uE721" : "\uE8F1";
            LibraryEmptyTitle.Text = hasFilter ? "没有匹配的图标" : "还没有可用图标";
            LibraryEmptySubtitle.Text = hasFilter
                ? "尝试更换关键词或切换回“全部”来源筛选"
                : "在“桌面管理”添加图标或直接拖入文件后会在此汇总";
            ClearLibrarySearchButton.Visibility = hasFilter ? Visibility.Visible : Visibility.Collapsed;
        }

        UpdateLibraryCountText();
        UpdateSelectionControls();
    }

    private void UpdateLibraryCountText()
    {
        var filtered = _libraryView.Count;
        var total = _library.Count;
        var selected = ActiveSelector.SelectedItems.Count;
        var baseText = filtered == total
            ? $"共 {total} 项"
            : $"找到 {filtered} / 共 {total} 项";
        LibraryCountText.Text = selected > 0 ? $"{baseText}（已选 {selected} 项）" : baseText;
    }

    private void UpdateSelectionControls()
    {
        var selectedCount = ActiveSelector.SelectedItems.Count;
        var hasSelection = selectedCount > 0;
        AddFromLibraryButton.IsEnabled = hasSelection && !_addingFromLibrary;
        LibraryMoveToDesktopButton.IsEnabled = hasSelection && LibraryMoveTargetCombo.SelectedItem is DesktopSummaryItem;
        SelectAllLibraryButton.IsEnabled = _libraryView.Count > 0;
        SelectAllLibraryButton.Content = selectedCount >= _libraryView.Count && _libraryView.Count > 0
            ? "取消全选"
            : "全选";
        UpdateLibraryCountText();
    }

    private void LibraryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && !_syncingSelection && !_isGridMode)
        {
            UpdateSelectionControls();
        }
    }

    private void LibraryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && !_syncingSelection && _isGridMode)
        {
            UpdateSelectionControls();
        }
    }

    private void LibraryMoveTargetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading)
        {
            UpdateSelectionControls();
        }
    }

    private void LibraryItem_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject root && FindHoverButton(root, "RowQuickAddButton") is Button btn)
        {
            btn.IsHitTestVisible = true;
            MotionHelper.AnimateOpacity(btn, 1f, MotionHelper.MicroMs);
        }
    }

    private void LibraryItem_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is DependencyObject root && FindHoverButton(root, "RowQuickAddButton") is Button btn)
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

    private async void RowQuickAddButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn)
        {
            btn.IsHitTestVisible = false;
            MotionHelper.AnimateOpacity(btn, 0f, 0);
        }
        if (_addingFromLibrary || (sender as FrameworkElement)?.DataContext is not ManagedIconInfo info)
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(info.SourcePath))
        {
            return;
        }
        _addingFromLibrary = true;
        try
        {
            if (await _host.AddIconAsyncFromFile(info.SourcePath) && !_closed)
            {
                StateRefreshRequested?.Invoke();
                StatusMessage?.Invoke($"已添加「{info.DisplayName}」到当前桌面");
            }
            else if (!_closed)
            {
                StatusMessage?.Invoke("图标源文件已不存在或添加失败");
            }
        }
        finally
        {
            _addingFromLibrary = false;
            if (!_closed)
            {
                UpdateSelectionControls();
            }
        }
    }

    private void ClearLibrarySearchButton_Click(object sender, RoutedEventArgs e)
    {
        LibrarySearchBox.Text = string.Empty;
        _originFilter = UiStateMath.IconOriginFilter.All;
        FilterAllChip.IsChecked = true;
        FilterUserChip.IsChecked = false;
        FilterPublicChip.IsChecked = false;
        ApplyLibraryFilter();
    }

    private async void AddFromLibraryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_addingFromLibrary)
        {
            return;
        }
        var selected = ActiveSelector.SelectedItems
            .OfType<ManagedIconInfo>()
            .Where(i => !string.IsNullOrWhiteSpace(i.SourcePath))
            .ToList();
        if (selected.Count == 0)
        {
            return;
        }
        _addingFromLibrary = true;
        AddFromLibraryButton.IsEnabled = false;
        try
        {
            var added = 0;
            foreach (var info in selected)
            {
                if (_closed) return;
                if (await _host.AddIconAsyncFromFile(info.SourcePath))
                {
                    added++;
                }
            }
            if (_closed) return;
            if (added > 0)
            {
                StateRefreshRequested?.Invoke();
                StatusMessage?.Invoke($"已添加 {added} 个图标到当前桌面");
            }
            else
            {
                StatusMessage?.Invoke("所选图标源文件已不存在或添加失败");
            }
        }
        finally
        {
            _addingFromLibrary = false;
            if (!_closed)
            {
                UpdateSelectionControls();
            }
        }
    }

    private void LibraryMoveToDesktopButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = ActiveSelector.SelectedItems.OfType<ManagedIconInfo>().ToList();
        if (selected.Count == 0 || LibraryMoveTargetCombo.SelectedItem is not DesktopSummaryItem target || _host.Icons is null)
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

    private void SelectAllLibraryButton_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveSelector.SelectedItems.Count >= _libraryView.Count && _libraryView.Count > 0)
        {
            ActiveSelector.SelectedItems.Clear();
        }
        else
        {
            ActiveSelector.SelectAll();
        }
        UpdateSelectionControls();
    }
}
