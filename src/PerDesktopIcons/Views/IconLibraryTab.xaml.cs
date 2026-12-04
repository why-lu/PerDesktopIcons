using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PerDesktopIcons.Models;
using PerDesktopIcons.Services;

namespace PerDesktopIcons.Views;

/// <summary>图标库页签：按物理文件汇总所有桌面的图标，支持搜索、全选、批量加入当前桌面与跨桌面移动。</summary>
public sealed partial class IconLibraryTab : UserControl
{
    private readonly AppHost _host = App.Host;
    private readonly ObservableCollection<ManagedIconInfo> _library = new();
    private readonly ObservableCollection<ManagedIconInfo> _libraryView = new();
    private List<Guid> _desktopIds = new();
    private bool _loading = true;
    private int _libraryLoading;

    public event Action? StateRefreshRequested;
    public event Action<string>? StatusMessage;

    public IconLibraryTab()
    {
        InitializeComponent();
        LibraryList.ItemsSource = _libraryView;
    }

    public void RefreshState(IReadOnlyList<Guid> desktopIds, IReadOnlyList<string> desktopLabels, string currentKey)
    {
        _loading = true;
        _desktopIds = desktopIds.ToList();

        LibraryMoveTargetCombo.ItemsSource = desktopLabels;
        if (LibraryMoveTargetCombo.SelectedIndex < 0)
        {
            var firstOther = _desktopIds.FindIndex(id => id.ToString("N") != currentKey);
            if (firstOther >= 0)
            {
                LibraryMoveTargetCombo.SelectedIndex = firstOther;
            }
        }

        _ = LoadLibraryAsync();
        UpdateLibraryCountText();
        _loading = false;
    }

    private async Task LoadLibraryAsync()
    {
        if (Interlocked.Exchange(ref _libraryLoading, 1) != 0)
        {
            return;
        }
        try
        {
            var infos = _host.Icons?.GetManagedIcons() ?? Array.Empty<ManagedIconInfo>();
            var snapshot = infos.ToList();
            AppLogger.Info($"图标库加载：共 {snapshot.Count} 项");

            _library.Clear();
            foreach (var info in snapshot)
            {
                _library.Add(info);
            }
            ApplyLibraryFilter();
            await IconPreviewLoader.LoadIconsAsync(_library.ToList());
        }
        finally
        {
            Interlocked.Exchange(ref _libraryLoading, 0);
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
        LibraryEmptyText.Text = string.IsNullOrWhiteSpace(query)
            ? "还没有可用图标，点上方添加或把图标从桌面拖进来"
            : "没有匹配的图标，试试其它关键词";
        LibraryEmptyText.Visibility = _libraryView.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateLibraryCountText();
    }

    private void UpdateLibraryCountText()
    {
        var filtered = _libraryView.Count;
        var total = _library.Count;
        LibraryCountText.Text = filtered == total
            ? $"共 {total} 项"
            : $"找到 {filtered} / 共 {total} 项";
    }

    private async void AddFromLibraryButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = LibraryList.SelectedItems
            .OfType<ManagedIconInfo>()
            .Where(i => !string.IsNullOrWhiteSpace(i.SourcePath))
            .ToList();
        if (selected.Count == 0)
        {
            return;
        }
        foreach (var info in selected)
        {
            await _host.AddIconAsyncFromFile(info.SourcePath);
        }
        StateRefreshRequested?.Invoke();
        StatusMessage?.Invoke($"已添加 {selected.Count} 个图标到当前桌面");
    }

    private void LibraryMoveToDesktopButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = LibraryList.SelectedItems.OfType<ManagedIconInfo>().ToList();
        var targetIndex = LibraryMoveTargetCombo.SelectedIndex;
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
    }
}
