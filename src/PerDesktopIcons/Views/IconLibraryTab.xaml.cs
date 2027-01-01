using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PerDesktopIcons.Models;
using PerDesktopIcons.Services;

namespace PerDesktopIcons.Views;

/// <summary>图标库页：按物理文件汇总所有桌面的图标，支持增量同步、来源筛选、列表/网格双视图、单键加入与批量整理。</summary>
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
    private bool _applying;
    private bool _isSyncing;
    private string _currentKey = string.Empty;
    private int _loadVersion;

    internal event Action<IconDesktopRequest>? DesktopActionRequested;

    public IconLibraryTab()
    {
        InitializeComponent();
        LibraryList.ItemsSource = _libraryView;
        LibraryGrid.ItemsSource = _libraryView;
        LocalizationService.LanguageChanged += OnLanguageChanged;
        ApplyLocalization();
    }

    public void OnHostClosed()
    {
        _closed = true;
        LocalizationService.LanguageChanged -= OnLanguageChanged;
        Interlocked.Increment(ref _loadVersion);
    }

    private void OnLanguageChanged()
    {
        if (_closed) return;
        ApplyLocalization();
        foreach (var icon in _library)
        {
            icon.NotifyLocalizationChanged();
        }
        ApplyLibraryFilter();
    }

    public void ApplyLocalization()
    {
        LibraryPageTitle.Text = LocalizationService.T("Library.Title");
        LibrarySearchBox.PlaceholderText = LocalizationService.T("Library.SearchPlaceholder");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LibrarySearchBox, LocalizationService.T("Library.SearchPlaceholder"));
        var clearSearchLabel = LocalizationService.T("Desktop.ClearSearch");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LibrarySearchClearButton, clearSearchLabel);
        ToolTipService.SetToolTip(LibrarySearchClearButton, clearSearchLabel);
        FilterAllChip.Content = LocalizationService.T("Library.FilterAll");
        FilterUserChip.Content = LocalizationService.T("Library.FilterUser");
        FilterPublicChip.Content = LocalizationService.T("Library.FilterPublic");

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LibraryListModeButton, LocalizationService.T("Desktop.ViewList"));
        ToolTipService.SetToolTip(LibraryListModeButton, LocalizationService.T("Desktop.ViewList"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LibraryGridModeButton, LocalizationService.T("Desktop.ViewGrid"));
        ToolTipService.SetToolTip(LibraryGridModeButton, LocalizationService.T("Desktop.ViewGrid"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LibraryMultiSelectButton, LocalizationService.T("Desktop.MultiSelectName"));
        ToolTipService.SetToolTip(LibraryMultiSelectButton, LocalizationService.T("Library.MultiSelectTooltip"));

        LibraryMoveTargetCombo.PlaceholderText = LocalizationService.T("Library.ChooseDesktopPlaceholder");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LibraryMoveTargetCombo, LocalizationService.T("Desktop.TargetDesktopPlaceholder"));
        AddFromLibraryButton.Content = LocalizationService.T("Desktop.AddToDesktop");
        ToolTipService.SetToolTip(AddFromLibraryButton, LocalizationService.T("Library.AddFromLibraryTooltip"));
        LibraryMoveToDesktopButton.Content = LocalizationService.T("Desktop.KeepOnlyHere");
        ToolTipService.SetToolTip(LibraryMoveToDesktopButton, LocalizationService.T("Desktop.KeepOnlyHereTooltip"));

        LibraryColNameText.Text = LocalizationService.T("Library.ColName");
        LibraryColDesktopsText.Text = LocalizationService.T("Library.ColDesktops");
        LibraryColOriginText.Text = LocalizationService.T("Library.ColOrigin");
        LibraryColCurrentText.Text = LocalizationService.T("Library.ColCurrentDesktop");
        ClearLibrarySearchButton.Content = LocalizationService.T("Library.ClearFilters");
    }

    private ListViewBase ActiveSelector => _isGridMode ? LibraryGrid : LibraryList;

    public void RefreshState(IReadOnlyList<DesktopSummaryItem> desktops, string currentKey)
    {
        _loading = true;
        _desktops = desktops.ToList();

        var previousTarget = LibraryMoveTargetCombo.SelectedItem as DesktopSummaryItem;
        var sameDesktop = string.Equals(_currentKey, currentKey, StringComparison.OrdinalIgnoreCase);
        _currentKey = currentKey;
        LibraryMoveTargetCombo.ItemsSource = _desktops;
        LibraryMoveTargetCombo.SelectedItem = (sameDesktop
            ? _desktops.FirstOrDefault(d => string.Equals(d.Key, previousTarget?.Key, StringComparison.OrdinalIgnoreCase))
            : null) ?? _desktops.FirstOrDefault(d => d.IsCurrent);

        _ = LoadLibraryAsync();
        UpdateSelectionControls();
        _loading = false;
    }

    private static bool AreSameLibraryItem(ManagedIconInfo a, ManagedIconInfo b) =>
        a.IsPublic == b.IsPublic &&
        string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

    private async Task LoadLibraryAsync()
    {
        try
        {
            await LoadLibraryCoreAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"加载图标库失败：{ex.Message}");
        }
    }

    private async Task LoadLibraryCoreAsync()
    {
        var version = Interlocked.Increment(ref _loadVersion);
        var desktopsSnapshot = _desktops;
        // GetManagedIcons 需要扫描桌面与全部分组目录，放到后台线程避免打开图标库时 UI 线程被 IO 卡住。
        var snapshot = await Task.Run(() =>
        {
            IReadOnlyList<ManagedIconInfo> infos = _host.Icons?.GetManagedIcons(desktopsSnapshot)
                                                   ?? Array.Empty<ManagedIconInfo>();
            return infos.ToList();
        });
        if (_closed || version != _loadVersion) return;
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
                var icon = await FileIconService.GetIconAsync(item.SourcePath, 64);
                if (_closed || version != _loadVersion)
                {
                    return;
                }
                item.Icon = icon;
                item.IconStamp = FileIconService.GetFileStamp(item.SourcePath);
            }
            catch (Exception ex)
            {
                AppLogger.Info($"加载图标预览失败 {item.Name}：{ex.Message}");
            }
        }
    }

    private void LibrarySearchBox_TextChanged(object sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        UpdateSearchChrome();
        if (!_loading)
        {
            ApplyLibraryFilter();
        }
    }

    /// <summary>有搜索词时在输入框右端显示一键清除按钮，并收起放大镜图标避免重叠。</summary>
    private void UpdateSearchChrome()
    {
        var hasText = !string.IsNullOrEmpty(LibrarySearchBox.Text);
        LibrarySearchClearButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        if (hasText)
        {
            if (LibrarySearchBox.QueryIcon is not null)
            {
                LibrarySearchBox.QueryIcon = null;
            }
        }
        else if (LibrarySearchBox.QueryIcon is null)
        {
            LibrarySearchBox.QueryIcon = new SymbolIcon(Symbol.Find);
        }
    }

    /// <summary>把键盘焦点移到搜索框（供 Ctrl+F 快捷键调用）；页签隐藏时返回 false。</summary>
    public bool FocusSearch()
    {
        if (_closed || Visibility != Visibility.Visible) return false;
        try
        {
            return LibrarySearchBox.Focus(FocusState.Programmatic);
        }
        catch
        {
            return false;
        }
    }

    private void LibrarySearchClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(LibrarySearchBox.Text)) return;
        LibrarySearchBox.Text = string.Empty;
        try { LibrarySearchBox.Focus(FocusState.Programmatic); } catch { }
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

        var previousSelector = ActiveSelector;
        var selectedSnapshot = previousSelector.SelectedItems.OfType<ManagedIconInfo>().ToList();
        _isGridMode = targetGrid;

        LibraryColumnHeader.Visibility = _isGridMode ? Visibility.Collapsed : Visibility.Visible;
        LibraryList.Visibility = _isGridMode ? Visibility.Collapsed : Visibility.Visible;
        LibraryGrid.Visibility = _isGridMode ? Visibility.Visible : Visibility.Collapsed;

        _syncingSelection = true;
        // 切到新模式后 ActiveSelector 已是新列表，必须清空切换前的旧列表选择，避免隐藏列表残留选中项
        previousSelector.SelectedItems.Clear();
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
        // WinUI 多选框占用列表左侧 28 DIP，表头须和行内容同时缩进。
        LibraryColumnHeader.Padding = new Thickness(mode == ListViewSelectionMode.Multiple ? 48 : 20, 10, 20, 9);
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
            LibraryEmptyTitle.Text = LocalizationService.T(hasFilter ? "Desktop.NoMatchTitle" : "Library.EmptyTitle");
            LibraryEmptySubtitle.Text = LocalizationService.T(hasFilter ? "Library.NoMatchSubtitle" : "Library.EmptySubtitle");
            ClearLibrarySearchButton.Visibility = hasFilter ? Visibility.Visible : Visibility.Collapsed;
        }

        UpdateSelectionControls();
    }

    public void SetBusy(bool syncing, bool applying)
    {
        _isSyncing = syncing;
        _applying = applying;
        LibraryList.IsEnabled = LibraryGrid.IsEnabled = !syncing && !applying;
        UpdateSelectionControls();
    }

    private void UpdateSelectionControls()
    {
        var selected = ActiveSelector.SelectedItems.OfType<ManagedIconInfo>().ToArray();
        var target = LibraryMoveTargetCombo.SelectedItem as DesktopSummaryItem;
        var count = selected.Length;
        var existing = target is null ? 0 : selected.Count(i => i.IsOnDesktop(target.Key));
        var enabled = !_applying && !_isSyncing;
        var canAct = enabled && count > 0 && target is not null;
        AddFromLibraryButton.IsEnabled = canAct && existing < count;
        LibraryMoveToDesktopButton.IsEnabled = canAct &&
            (existing < count || selected.Any(i => i.DesktopKeys.Count > 1));
        LibraryMoveTargetCombo.IsEnabled = enabled && _desktops.Count > 0;
        SelectAllLibraryButton.IsEnabled = enabled && _libraryView.Count > 0;
        SelectAllLibraryButton.Content = LocalizationService.T(
            count == _libraryView.Count && count > 0 ? "Common.DeselectAll" : "Common.SelectAll");
        LibraryCountText.Text = _libraryView.Count == _library.Count
            ? LocalizationService.Format("Library.CountTotal", _library.Count)
            : LocalizationService.Format("Library.CountFiltered", _libraryView.Count, _library.Count);
        LibrarySelectionText.Text = _isSyncing ? LocalizationService.T("Library.SelectionSyncing")
            : _applying ? LocalizationService.T("Desktop.Organizing")
            : count == 0 ? LocalizationService.T("Library.SelectionHint")
            : existing > 0
                ? LocalizationService.Format("Library.SelectionWithExisting", count, existing)
                : LocalizationService.Format("Desktop.SelectedCount", count);
        ToolTipService.SetToolTip(LibrarySelectionText, LibrarySelectionText.Text);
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

    private void RowQuickAddButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ManagedIconInfo info } && info.CanQuickAdd)
        {
            RequestAction(new[] { info }, _desktops.FirstOrDefault(d => d.IsCurrent), keepOnly: false);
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

    private void AddFromLibraryButton_Click(object sender, RoutedEventArgs e) => RequestSelection(false);

    private void LibraryMoveToDesktopButton_Click(object sender, RoutedEventArgs e) => RequestSelection(true);

    private void RequestSelection(bool keepOnly) =>
        RequestAction(ActiveSelector.SelectedItems.OfType<ManagedIconInfo>().ToList(),
            LibraryMoveTargetCombo.SelectedItem as DesktopSummaryItem, keepOnly);

    private void RequestAction(IReadOnlyList<ManagedIconInfo> selected, DesktopSummaryItem? target, bool keepOnly)
    {
        if (_applying || _isSyncing || _closed || target is null || selected.Count == 0) return;
        DesktopActionRequested?.Invoke(new(selected, target, _currentKey, keepOnly));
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
