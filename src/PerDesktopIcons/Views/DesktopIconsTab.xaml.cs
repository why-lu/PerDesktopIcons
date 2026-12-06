using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PerDesktopIcons.Models;
using PerDesktopIcons.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace PerDesktopIcons.Views;

/// <summary>桌面管理页：负责当前桌面图标列表、搜索过滤、上下文批量操作、拖入添加与虚拟桌面快切。</summary>
public sealed partial class DesktopIconsTab : UserControl
{
    private readonly AppHost _host = App.Host;
    private readonly ObservableCollection<ManagedIconInfo> _icons = new();
    private readonly ObservableCollection<ManagedIconInfo> _iconsView = new();
    private List<DesktopSummaryItem> _desktops = new();
    private CancellationTokenSource? _switchRefreshCts;
    private int _previewVersion;
    private bool _loading = true;
    private bool _closed;

    public event Action? StateRefreshRequested;
    public event Action<string>? StatusMessage;
    public event Action? UndoRequested;

    public DesktopIconsTab()
    {
        InitializeComponent();
        IconsList.ItemsSource = _iconsView;
        Unloaded += OnUnloaded;
    }

    public void OnHostClosed()
    {
        _closed = true;
        Interlocked.Increment(ref _previewVersion);
        CancelPendingSwitchRefresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CancelPendingSwitchRefresh();
    }

    private void CancelPendingSwitchRefresh()
    {
        if (_switchRefreshCts is not null)
        {
            _switchRefreshCts.Cancel();
            _switchRefreshCts.Dispose();
            _switchRefreshCts = null;
        }
    }

    public void RefreshState(IReadOnlyList<DesktopSummaryItem> desktops, string currentKey)
    {
        _loading = true;
        _desktops = desktops.ToList();

        var currentInfos = _host.Icons?.GetCurrentIconInfos() ?? Array.Empty<ManagedIconInfo>();
        _icons.Clear();
        foreach (var info in currentInfos)
        {
            _icons.Add(info);
        }
        ApplyIconFilter();
        _ = LoadPreviewsAsync(_icons.ToList());

        DesktopList.ItemsSource = _desktops;
        DesktopCountBadge.Text = $"{_desktops.Count} 个";
        var currentItem = _desktops.FirstOrDefault(d => d.IsCurrent);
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

        IdleHintText.Text = string.IsNullOrWhiteSpace(query)
            ? $"当前桌面共 {_icons.Count} 个图标 · 支持拖入文件添加 · 按住 Ctrl/Shift 可多选批量操作"
            : $"搜索命中 {_iconsView.Count} / 共 {_icons.Count} 个图标 · 按住 Ctrl/Shift 可多选";
        UpdateSelectionBar();
    }

    private static bool MatchesSearch(ManagedIconInfo info, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }
        return info.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || info.FileName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || info.OriginLabel.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void IconsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading)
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
        var count = IconsList.SelectedItems.Count;
        var hasSelection = count > 0;
        IdleHintBar.Visibility = hasSelection ? Visibility.Collapsed : Visibility.Visible;
        SelectionActionBar.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
        if (hasSelection)
        {
            SelectedCountText.Text = $"已选 {count} 项";
            UpButton.IsEnabled = count == 1;
            DownButton.IsEnabled = count == 1;
            MoveToDesktopButton.IsEnabled = MoveTargetCombo.SelectedItem is DesktopSummaryItem;
        }
    }

    private void ClearSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        IconsList.SelectedItems.Clear();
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

    private void IconsList_DragOver(object sender, DragEventArgs e)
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
        DropOverlay.Visibility = Visibility.Visible;
    }

    private void IconsList_DragLeave(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
    }

    private async void IconsList_Drop(object sender, DragEventArgs e)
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
        if (IconsList.SelectedItems.Count != 1 || IconsList.SelectedItem is not ManagedIconInfo selected)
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
            IconsList.SelectedItem = reselected;
        }
    }

    private void UpButton_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);

    private void DownButton_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void MoveToDesktopButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = IconsList.SelectedItems.OfType<ManagedIconInfo>().ToList();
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

    private async void DesktopList_SelectionChanged(object sender, SelectionChangedEventArgs e)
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
            CancelPendingSwitchRefresh();
            var cts = new CancellationTokenSource();
            _switchRefreshCts = cts;
            _host.Desktops.SwitchTo(index);
            try
            {
                await Task.Delay(900, cts.Token);
                if (!_closed) StateRefreshRequested?.Invoke();
                await Task.Delay(4000, cts.Token);
                if (!_closed) StateRefreshRequested?.Invoke();
            }
            catch (TaskCanceledException)
            {
                // 窗口关闭或用户发起下一次切桌面时安全取消延迟刷新
            }
            finally
            {
                if (ReferenceEquals(_switchRefreshCts, cts))
                {
                    _switchRefreshCts = null;
                }
                cts.Dispose();
            }
        }
    }

    private void OverlayToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _host.Icons?.SetVisible(OverlayToggle.IsOn);
    }
}
