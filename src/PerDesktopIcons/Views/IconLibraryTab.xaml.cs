using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PerDesktopIcons.Models;
using PerDesktopIcons.Services;

namespace PerDesktopIcons.Views;

/// <summary>图标库页：按物理文件汇总所有桌面的图标，支持搜索、全选、批量加入当前桌面与跨桌面移动。</summary>
public sealed partial class IconLibraryTab : UserControl
{
    private readonly AppHost _host = App.Host;
    private readonly ObservableCollection<ManagedIconInfo> _library = new();
    private readonly ObservableCollection<ManagedIconInfo> _libraryView = new();
    private List<DesktopSummaryItem> _desktops = new();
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
    }

    public void OnHostClosed()
    {
        _closed = true;
        Interlocked.Increment(ref _loadVersion);
    }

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

    private async Task LoadLibraryAsync()
    {
        var version = Interlocked.Increment(ref _loadVersion);
        var infos = _host.Icons?.GetManagedIcons() ?? Array.Empty<ManagedIconInfo>();
        var snapshot = infos.ToList();
        AppLogger.Info($"图标库加载：共 {snapshot.Count} 项");

        _library.Clear();
        foreach (var info in snapshot)
        {
            _library.Add(info);
        }
        ApplyLibraryFilter();

        foreach (var item in snapshot)
        {
            if (_closed || version != _loadVersion)
            {
                return;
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

    private void ApplyLibraryFilter()
    {
        var query = LibrarySearchBox.Text?.Trim() ?? string.Empty;
        _libraryView.Clear();
        foreach (var info in _library)
        {
            if (string.IsNullOrWhiteSpace(query)
                || info.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || info.FileName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || info.OriginLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
                || info.DesktopsLabel.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                _libraryView.Add(info);
            }
        }

        var isEmpty = _libraryView.Count == 0;
        LibraryEmptyPanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (isEmpty)
        {
            var hasQuery = !string.IsNullOrWhiteSpace(query);
            LibraryEmptyIcon.Glyph = hasQuery ? "\uE721" : "\uE8F1";
            LibraryEmptyTitle.Text = hasQuery ? "没有匹配的图标" : "还没有可用图标";
            LibraryEmptySubtitle.Text = hasQuery
                ? $"未找到包含“{query}”的图标"
                : "在“桌面管理”添加图标或直接拖入文件后会在此汇总";
            ClearLibrarySearchButton.Visibility = hasQuery ? Visibility.Visible : Visibility.Collapsed;
        }

        UpdateLibraryCountText();
        UpdateSelectionControls();
    }

    private void UpdateLibraryCountText()
    {
        var filtered = _libraryView.Count;
        var total = _library.Count;
        var selected = LibraryList.SelectedItems.Count;
        var baseText = filtered == total
            ? $"共 {total} 项"
            : $"找到 {filtered} / 共 {total} 项";
        LibraryCountText.Text = selected > 0 ? $"{baseText}（已选 {selected} 项）" : baseText;
    }

    private void UpdateSelectionControls()
    {
        var selectedCount = LibraryList.SelectedItems.Count;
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
        if (!_loading)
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

    private void ClearLibrarySearchButton_Click(object sender, RoutedEventArgs e)
    {
        LibrarySearchBox.Text = string.Empty;
    }

    private async void AddFromLibraryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_addingFromLibrary)
        {
            return;
        }
        var selected = LibraryList.SelectedItems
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
        var selected = LibraryList.SelectedItems.OfType<ManagedIconInfo>().ToList();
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
        if (LibraryList.SelectedItems.Count >= _libraryView.Count && _libraryView.Count > 0)
        {
            LibraryList.SelectedItems.Clear();
        }
        else
        {
            LibraryList.SelectAll();
        }
        UpdateSelectionControls();
    }
}
