using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PerDesktopIcons.Models;
using PerDesktopIcons.Native;
using PerDesktopIcons.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using WinRT.Interop;

namespace PerDesktopIcons;

/// <summary>
/// 设置窗口：管理当前桌面的图标文件与顺序，并提供图标库供拖出到真实桌面。
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly AppHost _host = App.Host;
    private readonly ObservableCollection<ManagedIconInfo> _icons = new();
    private readonly ObservableCollection<ManagedIconInfo> _library = new();
    // 搜索框过滤后的显示集合：ListView 绑定它们，原始数据 _icons/_library 始终保留全量。
    // 这样删除/移动等操作仍基于全量数据，不会被搜索条件截断。
    private readonly ObservableCollection<ManagedIconInfo> _iconsView = new();
    private readonly ObservableCollection<ManagedIconInfo> _libraryView = new();
    private readonly List<Guid> _desktopIds = new();
    private readonly IntPtr _hwnd;
    private bool _loading = true;
    private int _libraryLoading; // 防重入：避免并发加载写乱 _library
    private (bool Available, int Count, string Error)? _supportProbe; // 虚拟桌面支持探测结果（缓存）
    private UpdateInfo? _availableUpdate;   // 检查到的新版本（null 表示当前已是最新/未知）
    private readonly DispatcherQueueTimer _statusTimer; // 底部状态条：几秒后自动清空反馈
    private readonly DynamicIslandService _island = new(); // 灵动岛集成（默认关闭，只推送显示）

    public MainWindow()
    {
        InitializeComponent();

        var hwnd = WindowNative.GetWindowHandle(this);
        _hwnd = hwnd;
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);
        appWindow.Resize(new Windows.Graphics.SizeInt32(960, 680));

        // 状态条定时器：复用同一个 Timer，每次反馈重新计时，避免多次反馈互相打断。
        _statusTimer = DispatcherQueue.CreateTimer();
        _statusTimer.Interval = TimeSpan.FromSeconds(3);
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            ActionStatusText.Text = string.Empty;
        };

        IconsList.ItemsSource = _iconsView;
        LibraryList.ItemsSource = _libraryView;
        LoadState();

        // 文件被拖进回收站、新图标纳入或切换桌面后，后台会更新清单。
        // 订阅变更后自动刷新“桌面管理”列表，避免残留已删除的幽灵图标。
        if (_host.Icons is not null)
        {
            _host.Icons.IconsChanged += OnIconsChanged;
            _host.Icons.DesktopSwitched += OnDesktopSwitched; // 切桌面时推送到灵动岛
        }
        Closed += OnWindowClosed;

        // 灵动岛集成配置（默认关闭）
        LoadIslandSettings();

        // 顶部显示当前版本；启动时后台静默检查一次更新（失败静默，不影响主程序）
        VersionText.Text = $"版本 v{UpdateService.CurrentVersion}";
        // Bing 缓存路径跟随程序所在盘，动态显示实际位置（避免写死 D 盘误导用户）
        BingCacheHintText.Text = $"点列表项设为当前桌面壁纸（图片存到 {AppPaths.BingWallpapers}）";
        _ = CheckUpdateAsync(silent: true);
    }

    private void OnWindowClosed(object sender, WindowEventArgs e)
    {
        if (_host.Icons is not null)
        {
            _host.Icons.IconsChanged -= OnIconsChanged;
            _host.Icons.DesktopSwitched -= OnDesktopSwitched;
        }
        _island.Dispose();
    }

    private void OnIconsChanged()
    {
        // IconsChanged 来自文件系统监听/定时器的后台线程，必须先切回 UI 线程再改集合。
        DispatcherQueue.TryEnqueue(LoadState);
    }

    /// <summary>供 AppHost 在重新打开设置窗口时强制刷新状态。</summary>
    public void RefreshFromHost() => LoadState();

    private void LoadState()
    {
        _loading = true;

        // 系统支持状态：Win11 全版本探测（Slions 用未公开 COM，某些 build 可能失败）
        var build = DesktopService.OSBuild;
        var versionLabel = DesktopService.GetVersionLabel(build);
        if (_supportProbe is null)
        {
            _supportProbe = _host.Desktops.ProbeSupport();
        }
        var probe = _supportProbe.Value;

        // 顶部显示可读的"桌面 N"，与右侧列表标记一致（GUID 只留短前缀供区分）。
        var currentKey = _host.Desktops.CurrentKey;
        _desktopIds.Clear();
        _desktopIds.AddRange(_host.Desktops.GetDesktopIds());

        // 桌面数量必须用每次实时枚举的结果，不能用探测时缓存的 probe.Count：
        // 用户可能在程序运行中新建/关闭桌面，缓存值会与左侧列表不一致（例如顶部写 3、左侧列 5）。
        // probe 只用于判断"是否支持/错误信息"，这些在本次运行期间不会变。
        var currentIndex = _desktopIds.FindIndex(id => id.ToString("N") == currentKey);
        var desktopLabel = currentIndex >= 0
            ? $"桌面 {currentIndex + 1}"
            : "未知桌面";
        var shortKey = string.IsNullOrEmpty(currentKey) ? "-" : currentKey[..Math.Min(8, currentKey.Length)];
        // 信息层级：正常时把支持状态合并进"当前桌面"一行，错误才单独显示红色行。
        CurrentDesktopText.Text = probe.Available
            ? $"当前桌面：{desktopLabel}（{shortKey}）· 虚拟桌面支持正常（{_desktopIds.Count} 个桌面）"
            : $"当前桌面：{desktopLabel}（{shortKey}）· 虚拟桌面不可用";
        if (probe.Available)
        {
            SupportStatusText.Visibility = Visibility.Collapsed;
        }
        else
        {
            SupportStatusText.Visibility = Visibility.Visible;
            SupportStatusText.Text = $"系统：{versionLabel}（build {build}）· 虚拟桌面不可用：{probe.Error}。本程序依赖虚拟桌面接口，当前系统版本下功能受限。";
            SupportStatusText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 163, 45, 45));
        }

        // 当前桌面图标：先填文字，再异步补图标（与图标库共用加载逻辑）
        var currentInfos = _host.Icons?.GetCurrentIconInfos() ?? Array.Empty<ManagedIconInfo>();
        _icons.Clear();
        foreach (var info in currentInfos)
        {
            _icons.Add(info);
        }
        ApplyIconFilter();
        _ = LoadIconsAsync(_icons.ToList());

        _ = LoadLibraryAsync();

        var desktopLabels = _desktopIds
            .Select((id, i) => $"桌面 {i + 1}{(id.ToString("N") == currentKey ? "（当前）" : string.Empty)}")
            .ToList();
        DesktopList.ItemsSource = desktopLabels;
        // 两个“移到该桌面”下拉共用同一份标签；默认选第一个非当前桌面，避免误移到原地。
        MoveTargetCombo.ItemsSource = desktopLabels;
        LibraryMoveTargetCombo.ItemsSource = desktopLabels;
        if (MoveTargetCombo.SelectedIndex < 0 && LibraryMoveTargetCombo.SelectedIndex < 0)
        {
            var firstOther = _desktopIds.FindIndex(id => id.ToString("N") != currentKey);
            if (firstOther >= 0)
            {
                MoveTargetCombo.SelectedIndex = firstOther;
                LibraryMoveTargetCombo.SelectedIndex = firstOther;
            }
        }

        OverlayToggle.IsOn = _host.Icons?.IsVisible ?? true;
        AutoStartToggle.IsOn = AutostartService.IsEnabled();
        LogToggle.IsOn = _host.Config?.Current.EnableLog ?? true;
        UndoButton.IsEnabled = _host.Icons?.CanUndo ?? false;
        UpdateLibraryCountText();

        // 壁纸状态
        WallpaperToggle.IsOn = _host.Config?.Current.EnableDesktopWallpaper ?? false;
        var wp = _host.Icons?.GetWallpaper(currentKey);
        WallpaperPathText.Text = string.IsNullOrEmpty(wp) ? "未设置" : wp;
        LoadSystemWallpapers();
        LoadWeStatus(currentKey);
        LoadLivelyStatus(currentKey);

        _loading = false;
    }

    /// <summary>
    /// 异步预加载图标库：取每个文件的 StorageFile 和真实图标缩略图。
    /// 预先缓存后，拖动事件里就不需要任何 await，避免 UI 线程同步等待 WinRT 异步导致拖放被取消。
    /// </summary>
    private async Task LoadLibraryAsync()
    {
        // 防重入：并发加载会同时写 _library 集合导致混乱和重复日志。
        if (System.Threading.Interlocked.Exchange(ref _libraryLoading, 1) != 0)
        {
            return;
        }
        try
        {
            await LoadLibraryCoreAsync();
        }
        finally
        {
            System.Threading.Interlocked.Exchange(ref _libraryLoading, 0);
        }
    }

    private async Task LoadLibraryCoreAsync()
    {
        var infos = _host.Icons?.GetManagedIcons() ?? Array.Empty<ManagedIconInfo>();
        var snapshot = infos.ToList();
        AppLogger.Info($"图标库加载：共 {snapshot.Count} 项");

        _library.Clear();

        // 先把所有项加入列表（文字立即可见），再异步补图标。
        // 关键：不要调用 StorageFile.GetFileFromPathAsync——它在管理员进程里对 .lnk/.url
        // 会挂起，导致后面的图标永远加载不到（实测日志只有前 9 个文档类文件）。
        // 直接复用服务返回的对象（每次都是新实例）：此前这里手工重建时漏拷 FileName/IsPublic，
        // 导致“移到该桌面”拿到空文件名而静默失败。复用可避免今后新增字段再次遗漏。
        foreach (var info in snapshot)
        {
            _library.Add(info);
        }
        ApplyLibraryFilter();

        await LoadIconsAsync(_library.ToList());
    }

    /// <summary>在底部状态条显示一次操作反馈，3 秒后自动清空（不弹窗、不遮挡内容）。</summary>
    private void ShowStatus(string message)
    {
        ActionStatusText.Text = message;
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    // ---------------------------------------------------------------- 搜索过滤

    /// <summary>
    /// 搜索框只按名称/文件名/来源做即时过滤，不改原始全量数据。
    /// WinUI 官方范例中 AutoSuggestBox.TextChanged 每次文本变化都会触发，
    /// 这里直接重建显示集合即可（数据量是桌面图标数量，很小）。
    /// </summary>
    private void IconSearchBox_TextChanged(object sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (!_loading)
        {
            ApplyIconFilter();
        }
    }

    private void LibrarySearchBox_TextChanged(object sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (!_loading)
        {
            ApplyLibraryFilter();
        }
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

    private void ApplyLibraryFilter()
    {
        var query = LibrarySearchBox.Text?.Trim() ?? string.Empty;
        _libraryView.Clear();
        foreach (var info in _library)
        {
            if (MatchesSearch(info, query))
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

    /// <summary>搜索时同时显示"找到 N / 共 M 项"，让用户知道是否被过滤。</summary>
    private void UpdateLibraryCountText()
    {
        var filtered = _libraryView.Count;
        var total = _library.Count;
        LibraryCountText.Text = filtered == total
            ? $"共 {total} 项"
            : $"找到 {filtered} / 共 {total} 项";
    }

    /// <summary>
    /// 给一组 ManagedIconInfo 异步补真实图标（互不阻塞：单项失败不影响后续项）。
    /// 不要调用 StorageFile.GetFileFromPathAsync——它在管理员进程里对 .lnk/.url 会挂起。
    /// </summary>
    private async Task LoadIconsAsync(IReadOnlyList<ManagedIconInfo> items)
    {
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.SourcePath) ||
                !System.IO.File.Exists(item.SourcePath))
            {
                continue;
            }
            try
            {
                item.Icon = await FileIconService.GetIconAsync(item.SourcePath, 32);
            }
            catch (Exception ex)
            {
                AppLogger.Info($"加载图标预览失败 {item.Name}：{ex.Message}");
            }
        }
    }

    /// <summary>
    /// 鼠标在图标库项上按下时，用 Win32 原生 SHDoDragDrop 把文件以 CF_HDROP 拖出到 Explorer 桌面。
    /// 这是 Explorer 原生支持的格式，绕过 WinUI DataPackage 跨进程拖放不可靠的问题。
    /// 调用会阻塞到用户放开鼠标；放到桌面后由实时监听纳入当前桌面。
    /// </summary>
    /// <summary>
    /// 也支持把图标库项目拖进左侧“当前桌面图标”列表：直接调用服务加入当前桌面。
    /// </summary>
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
            LoadState();
            if (count > 0)
            {
                ShowStatus($"已添加 {count} 个图标到当前桌面");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"拖入当前桌面失败：{ex.Message}");
        }
    }

    /// <summary>把图标库中选中的多个文件批量复制到当前桌面。</summary>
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
        LoadState();
        ShowStatus($"已添加 {selected.Count} 个图标到当前桌面");
    }

    private void SelectAllLibraryButton_Click(object sender, RoutedEventArgs e)
    {
        // 按当前显示集合判断是否全选：搜索状态下只全选过滤出来的项。
        if (LibraryList.SelectedItems.Count >= _libraryView.Count && _libraryView.Count > 0)
        {
            LibraryList.SelectedItems.Clear();
        }
        else
        {
            LibraryList.SelectAll();
        }
    }

    private async void AddButton_Click(object sender, RoutedEventArgs e)
    {
        await _host.AddIconAsync();
        LoadState();
        ShowStatus("已添加图标到当前桌面");
    }

    private void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        // 支持多选：一次删除作为同一个撤销单元，Ctrl+Z 整批还原
        var selected = IconsList.SelectedItems.OfType<ManagedIconInfo>().ToList();
        if (selected.Count > 0)
        {
            _host.Icons?.RemoveIcons(selected.Select(i => i.Name));
            LoadState();
            ShowStatus($"已删除 {selected.Count} 个图标（Ctrl+Z 可撤销）");
        }
    }

    private async void UndoButton_Click(object sender, RoutedEventArgs e) => await UndoRemove();

    private async void UndoAccelerator_Invoked(
        Microsoft.UI.Xaml.Input.KeyboardAccelerator sender,
        Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await UndoRemove();
    }

    private async Task UndoRemove()
    {
        var ok = await _host.UndoRemoveAsync();
        UndoButton.IsEnabled = _host.Icons?.CanUndo ?? false;
        LoadState();
        if (ok)
        {
            ShowStatus("已撤销上一次删除");
        }
        else
        {
            // 没有可撤销的操作时静默忽略，与常见 Ctrl+Z 行为一致
            AppLogger.Info("无操作可撤销");
        }
    }

    private void MoveSelected(int delta)
    {
        // 搜索过滤后 ListView 的索引是"视图索引"，与全量 _icons 不一致。
        // 这里用选中对象的引用在全量列表里定位，保证排版移动作用在正确的图标上。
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
        LoadState();
        IconsList.SelectedItem = _iconsView.FirstOrDefault(i => ReferenceEquals(i, selected));
    }

    private void UpButton_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);

    private void DownButton_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    /// <summary>把“当前桌面图标”列表里选中的图标移动到下拉框指定的桌面。</summary>
    private void MoveToDesktopButton_Click(object sender, RoutedEventArgs e) =>
        MoveSelectedToDesktop(IconsList.SelectedItems.OfType<ManagedIconInfo>().ToList(),
            MoveTargetCombo.SelectedIndex);

    /// <summary>把“图标库”里选中的图标移动到下拉框指定的桌面（从其它所有桌面移除）。</summary>
    private void LibraryMoveToDesktopButton_Click(object sender, RoutedEventArgs e) =>
        MoveSelectedToDesktop(LibraryList.SelectedItems.OfType<ManagedIconInfo>().ToList(),
            LibraryMoveTargetCombo.SelectedIndex);

    private void MoveSelectedToDesktop(IReadOnlyList<ManagedIconInfo> selected, int targetIndex)
    {
        if (selected.Count == 0 || targetIndex < 0 || targetIndex >= _desktopIds.Count ||
            _host.Icons is null)
        {
            return;
        }
        var targetKey = _desktopIds[targetIndex].ToString("N");
        var moved = 0;
        foreach (var info in selected)
        {
            // 防御：文件名缺失时写日志，避免再次出现“点了没反应却查不到原因”。
            if (string.IsNullOrWhiteSpace(info.FileName))
            {
                AppLogger.Info($"移动到桌面失败：图标缺少文件名（{info.Name}）");
                continue;
            }
            if (_host.Icons.MoveIconToDesktop(info.FileName, info.IsPublic, targetKey))
            {
                moved++;
            }
            else
            {
                AppLogger.Info($"移动到桌面失败：{info.FileName} -> {_desktopIds[targetIndex]}");
            }
        }
        if (moved > 0)
        {
            AppLogger.Info($"批量移动 {moved} 个图标到桌面 {targetIndex + 1}");
            LoadState();
            ShowStatus($"已移动 {moved} 个图标到桌面 {targetIndex + 1}");
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => LoadState();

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
            // 虚拟桌面切换是 COM 异步操作，立刻读 CurrentKey 会拿到切换前的桌面，
            // 导致顶部文本与列表“（当前）”标记不一致。等系统真正切过去再刷新。
            await Task.Delay(900);
            LoadState();
            await Task.Delay(4000);
            // 图标同步服务可能还要几秒搬移文件，再刷新一次确保列表与真实桌面一致。
            LoadState();
        }
    }

    private void OverlayToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        _host.Icons?.SetVisible(OverlayToggle.IsOn);
    }

    private void AutoStartToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        var ok = AutostartService.SetEnabled(AutoStartToggle.IsOn);
        if (!ok)
        {
            // 设置失败则恢复开关显示，避免误导用户
            _loading = true;
            AutoStartToggle.IsOn = !AutoStartToggle.IsOn;
            _loading = false;
        }
    }

    private void LogToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        if (_host.Config is not null)
        {
            _host.Config.Current.EnableLog = LogToggle.IsOn;
            _host.Config.Save();
            AppLogger.SetEnabled(LogToggle.IsOn);
        }
    }

    // ---------------------------------------------------------------- 每桌面壁纸

    private void WallpaperToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading || _host.Config is null)
        {
            return;
        }
        _host.Config.Current.EnableDesktopWallpaper = WallpaperToggle.IsOn;
        _host.Config.Save();
        // 开启时立即应用当前桌面的壁纸；关闭时恢复原壁纸
        var key = _host.Desktops.CurrentKey;
        if (WallpaperToggle.IsOn)
        {
            var wp = _host.Icons?.GetWallpaper(key);
            if (!string.IsNullOrEmpty(wp))
            {
                WallpaperService.Set(wp);
            }
        }
        else
        {
            var original = _host.Config.Current.OriginalWallpaper;
            if (!string.IsNullOrEmpty(original))
            {
                WallpaperService.Set(original);
            }
        }
    }

    private void PickWallpaperButton_Click(object sender, RoutedEventArgs e)
    {
        const string filter = "图片文件\0*.jpg;*.jpeg;*.png;*.bmp;*.webp\0所有文件\0*.*\0\0";
        var path = NativeMethods.ShowOpenFileDialog(_hwnd, "选择桌面壁纸", filter);
        if (string.IsNullOrWhiteSpace(path) || !WallpaperService.IsValidImage(path))
        {
            return;
        }
        ApplyWallpaperSelection(path);
    }

    private void ClearWallpaperButton_Click(object sender, RoutedEventArgs e)
    {
        var key = _host.Desktops.CurrentKey;
        _host.Icons?.SetWallpaper(key, null);
        WallpaperPathText.Text = "未设置";
        // 清除后立即恢复原壁纸
        var original = _host.Config?.Current.OriginalWallpaper;
        if (!string.IsNullOrEmpty(original))
        {
            WallpaperService.Set(original);
        }
        SystemWallpaperList.SelectedItem = null;
        ShowStatus("已清除当前桌面壁纸");
    }

    private void SystemWallpaperList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SystemWallpaperList.SelectedItem is not WallpaperItem item)
        {
            return;
        }
        ApplyWallpaperSelection(item.Path);
    }

    private void ApplyWallpaperSelection(string path)
    {
        var key = _host.Desktops.CurrentKey;
        if (_host.Icons?.SetWallpaper(key, path) == true)
        {
            WallpaperPathText.Text = path;
            // 未开启功能时，选了壁纸也自动开启
            if (_host.Config is not null && !_host.Config.Current.EnableDesktopWallpaper)
            {
                _host.Config.Current.EnableDesktopWallpaper = true;
                _host.Config.Save();
                WallpaperToggle.IsOn = true;
            }
            ShowStatus($"已将壁纸设到当前桌面：{Path.GetFileName(path)}");
        }
    }

    private async void LoadSystemWallpapers()
    {
        var paths = WallpaperService.GetSystemWallpapers();
        var items = paths.Select(p => new WallpaperItem
        {
            Path = p,
            FileName = Path.GetFileName(p),
        }).ToList();
        SystemWallpaperList.ItemsSource = items;

        var current = _host.Icons?.GetWallpaper(_host.Desktops.CurrentKey);
        if (!string.IsNullOrEmpty(current))
        {
            SystemWallpaperList.SelectedItem = items.FirstOrDefault(
                w => string.Equals(w.Path, current, StringComparison.OrdinalIgnoreCase));
        }

        // 异步加载缩略图：先显示列表（文字），再逐项补图片
        foreach (var item in items)
        {
            item.Preview = await WallpaperService.GetThumbnailAsync(item.Path);
        }
    }

    // ---------------------------------------------------------------- Wallpaper Engine

    private async void LoadWeStatus(string currentKey)
    {
        var installed = WallpaperEngineService.FindInstallDir();
        if (installed is null)
        {
            WeStatusText.Text = "未检测到 Wallpaper Engine（Steam 应用 431960）";
            WeSyncToggle.IsEnabled = false;
            WeWallpaperList.IsEnabled = false;
            WeClearButton.IsEnabled = false;
            WeCurrentText.Text = "WE 当前壁纸：-";
            return;
        }

        WeStatusText.Text = $"已安装：{installed}";
        WeSyncToggle.IsEnabled = true;
        WeWallpaperList.IsEnabled = true;
        WeClearButton.IsEnabled = true;
        WeSyncToggle.IsOn = _host.Config?.Current.EnableWallpaperEngineSync ?? false;

        // 当前 WE 壁纸（从 config.json 读取，避免启动 WE 进程）
        var weCurrent = WallpaperEngineService.GetCurrentWallpaper();
        WeCurrentText.Text = string.IsNullOrEmpty(weCurrent)
            ? "WE 当前壁纸：-"
            : $"WE 当前壁纸：{Path.GetFileName(weCurrent)}";

        // WE 壁纸库（带预览），先填列表再异步补缩略图
        var items = WallpaperEngineService.ListWallpaperItems().ToList();
        WeWallpaperList.ItemsSource = items;

        var selected = _host.Icons?.GetWeWallpaper(currentKey);
        if (!string.IsNullOrEmpty(selected))
        {
            WeWallpaperList.SelectedItem = items.FirstOrDefault(d =>
                string.Equals(d.Path, selected, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var item in items)
        {
            var previewFile = string.IsNullOrEmpty(item.PreviewPath) ? item.Path : item.PreviewPath;
            item.Preview = await WallpaperService.GetThumbnailAsync(previewFile, 160, 90);
        }
    }

    private void WeSyncToggle_Toggled(object sender, RoutedEventArgs e)
    {
        // 折叠/展开不受 _loading 限制，保证加载配置时也同步显示状态
        WeDetails.Visibility = WeSyncToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        if (_loading || _host.Config is null)
        {
            return;
        }
        _host.Config.Current.EnableWallpaperEngineSync = WeSyncToggle.IsOn;
        _host.Config.Save();
    }

    private void WeWallpaperList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || WeWallpaperList.SelectedItem is not WallpaperItem item)
        {
            return;
        }
        var key = _host.Desktops.CurrentKey;
        if (_host.Icons?.SetWeWallpaper(key, item.Path) == true)
        {
            // 未开启同步时自动开启
            if (_host.Config is not null && !_host.Config.Current.EnableWallpaperEngineSync)
            {
                _host.Config.Current.EnableWallpaperEngineSync = true;
                _host.Config.Save();
                WeSyncToggle.IsOn = true;
            }
            WeCurrentText.Text = $"当前桌面已设：{item.FileName}";
            ShowStatus($"WE 壁纸已设到当前桌面：{item.FileName}");
        }
    }

    private void WeClearButton_Click(object sender, RoutedEventArgs e)
    {
        var key = _host.Desktops.CurrentKey;
        _host.Icons?.SetWeWallpaper(key, null);
        WeWallpaperList.SelectedItem = null;
        WeCurrentText.Text = "当前桌面未设置 WE 壁纸";
    }

    // ---------------------------------------------------------------- Lively Wallpaper

    private async void LoadLivelyStatus(string currentKey)
    {
        var installed = LivelyWallpaperService.FindInstallDir();
        if (installed is null)
        {
            LivelyStatusText.Text = "未检测到 Lively Wallpaper（免费开源，官网 rocksdanister.com/lively）";
            LivelySyncToggle.IsEnabled = false;
            LivelyWallpaperList.IsEnabled = false;
            LivelyClearButton.IsEnabled = false;
            LivelyCurrentText.Text = "Lively 当前壁纸：-";
            return;
        }

        LivelyStatusText.Text = $"已安装：{installed}";
        LivelySyncToggle.IsEnabled = true;
        LivelyWallpaperList.IsEnabled = true;
        LivelyClearButton.IsEnabled = true;
        LivelySyncToggle.IsOn = _host.Config?.Current.EnableLivelySync ?? false;

        var items = LivelyWallpaperService.ListWallpaperItems().ToList();
        LivelyWallpaperList.ItemsSource = items;

        var selected = _host.Icons?.GetLivelyWallpaper(currentKey);
        if (!string.IsNullOrEmpty(selected))
        {
            LivelyWallpaperList.SelectedItem = items.FirstOrDefault(d =>
                string.Equals(d.Path, selected, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var item in items)
        {
            var previewFile = string.IsNullOrEmpty(item.PreviewPath) ? item.Path : item.PreviewPath;
            item.Preview = await WallpaperService.GetThumbnailAsync(previewFile, 160, 90);
        }
    }

    private void LivelySyncToggle_Toggled(object sender, RoutedEventArgs e)
    {
        LivelyDetails.Visibility = LivelySyncToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        if (_loading || _host.Config is null) return;
        _host.Config.Current.EnableLivelySync = LivelySyncToggle.IsOn;
        _host.Config.Save();
    }

    private void LivelyWallpaperList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LivelyWallpaperList.SelectedItem is not WallpaperItem item) return;
        var key = _host.Desktops.CurrentKey;
        if (_host.Icons?.SetLivelyWallpaper(key, item.Path) == true)
        {
            if (_host.Config is not null && !_host.Config.Current.EnableLivelySync)
            {
                _host.Config.Current.EnableLivelySync = true;
                _host.Config.Save();
                LivelySyncToggle.IsOn = true;
            }
            LivelyCurrentText.Text = $"当前桌面已设：{item.FileName}";
            ShowStatus($"Lively 壁纸已设到当前桌面：{item.FileName}");
        }
    }

    private void LivelyClearButton_Click(object sender, RoutedEventArgs e)
    {
        var key = _host.Desktops.CurrentKey;
        _host.Icons?.SetLivelyWallpaper(key, null);
        LivelyWallpaperList.SelectedItem = null;
        LivelyCurrentText.Text = "Lively 当前：-";
    }

    // ---------------------------------------------------------------- Bing 每日壁纸

    private async void BingRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        BingRefreshButton.IsEnabled = false;
        BingStatusText.Text = "正在拉取…";
        try
        {
            var fresh = await BingWallpaperService.FetchAsync(8);
            await LoadBingCachedAsync(fresh: fresh);
            ShowStatus($"已拉取 {fresh.Count} 张 Bing 壁纸");
        }
        catch (Exception ex)
        {
            BingStatusText.Text = $"失败：{ex.Message}";
            ShowStatus("拉取 Bing 壁纸失败，请检查网络");
        }
        finally
        {
            BingRefreshButton.IsEnabled = true;
        }
    }

    /// <summary>加载 Bing 缓存列表（fresh 为本次新拉取的项，优先显示）。</summary>
    private async Task LoadBingCachedAsync(IEnumerable<WallpaperItem>? fresh = null)
    {
        var cache = new List<WallpaperItem>();
        foreach (var f in Directory.GetFiles(BingWallpaperService.CacheDirectory, "bing_*.jpg"))
        {
            cache.Add(new WallpaperItem { Path = f, FileName = Path.GetFileNameWithoutExtension(f), PreviewPath = f });
        }
        var all = (fresh ?? Enumerable.Empty<WallpaperItem>())
            .Concat(cache)
            .GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        BingWallpaperList.ItemsSource = all;
        BingStatusText.Text = all.Count > 0 ? $"共 {all.Count} 张" : "拉取失败或网络不通";

        foreach (var item in all)
        {
            item.Preview = await WallpaperService.GetThumbnailAsync(item.PreviewPath, 160, 90);
        }
    }

    private void BingWallpaperList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || BingWallpaperList.SelectedItem is not WallpaperItem item) return;
        // Bing 壁纸是静态图片：走现有的“每桌面壁纸”流程
        if (_host.Icons?.SetWallpaper(_host.Desktops.CurrentKey, item.Path) == true)
        {
            if (_host.Config is not null && !_host.Config.Current.EnableDesktopWallpaper)
            {
                _host.Config.Current.EnableDesktopWallpaper = true;
                WallpaperToggle.IsOn = true;
            }
            WallpaperPathText.Text = item.Path;
            BingStatusText.Text = $"已设为当前桌面：{item.FileName}";
            ShowStatus($"Bing 壁纸已设到当前桌面：{item.FileName}");
        }
    }

    // ---------------------------------------------------------------- 灵动岛（WinIslands 集成）

    private void LoadIslandSettings()
    {
        var cfg = _host.Config.Current;
        DynamicIslandToggle.IsOn = cfg.EnableDynamicIsland;
        IslandPortBox.Text = cfg.DynamicIslandPort.ToString();
        _ = RefreshIslandStatusAsync();
    }

    private async Task RefreshIslandStatusAsync()
    {
        var port = ParseIslandPort();
        IslandStatusText.Text = "检测中…";
        var ok = await _island.IsAvailableAsync(port);
        IslandStatusText.Text = ok ? "● 已连接 WinIslands" : "○ 未检测到 WinIslands（需先安装并启用上岛 API）";
    }

    private static int ParseIslandPort(string? text = null)
    {
        return int.TryParse(text, out var p) && p is >= 1 and <= 65535 ? p : 9840;
    }

    private void DynamicIslandToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _host.Config.Current.EnableDynamicIsland = DynamicIslandToggle.IsOn;
        _host.Config.Save();
        ShowStatus(DynamicIslandToggle.IsOn ? "灵动岛集成已开启" : "灵动岛集成已关闭");
        if (DynamicIslandToggle.IsOn) _ = RefreshIslandStatusAsync();
    }

    private void IslandPortBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        var port = ParseIslandPort(IslandPortBox.Text);
        _host.Config.Current.DynamicIslandPort = port;
        _host.Config.Save();
    }

    /// <summary>桌面切换完成（所有路径汇聚点）：开启集成时推送桌面名+图标数到灵动岛。</summary>
    private void OnDesktopSwitched(string key)
    {
        if (!_host.Config.Current.EnableDynamicIsland) return;
        var index = _desktopIds.FindIndex(id => id.ToString("N") == key) + 1;
        if (index < 1) index = 1;
        var title = DynamicIslandMath.BuildTitle(index, _icons.Count);
        _ = _island.PushAsync(_host.Config.Current.DynamicIslandPort, title);
    }

    /// <summary>下载并安装 WinIslands（第三方开源软件，用户主动点击触发）。</summary>
    private async void InstallIslandButton_Click(object sender, RoutedEventArgs e)
    {
        InstallIslandButton.IsEnabled = false;
        try
        {
            var path = await _island.DownloadAndInstallAsync(msg => IslandInstallText.Text = msg);
            IslandInstallText.Text = $"安装已启动：{path}\n请在 WinIslands 设置 → 上岛 API 里勾选“启用上岛 API”，然后回到这里开启集成。";
            ShowStatus("灵动岛安装包已启动，请按提示完成安装");
            _ = RefreshIslandStatusAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"安装灵动岛失败：{ex.Message}");
            IslandInstallText.Text = $"安装失败：{ex.Message}\n可稍后重试，或手动从 GitHub 下载 WinIslands 安装。";
            ShowStatus($"安装失败：{ex.Message}");
        }
        finally
        {
            InstallIslandButton.IsEnabled = true;
        }
    }

    // ---------------------------------------------------------------- 更新

    private void CheckUpdateButton_Click(object sender, RoutedEventArgs e) => _ = CheckUpdateAsync(silent: false);

    /// <summary>检查更新；silent=true 时网络失败不显示提示（启动静默检查用）。</summary>
    private async Task CheckUpdateAsync(bool silent)
    {
        if (!silent)
        {
            UpdateStatusText.Text = "正在检查…";
            CheckUpdateButton.IsEnabled = false;
        }
        try
        {
            var info = await _host.Update.CheckAsync();
            if (info is null)
            {
                _availableUpdate = null;
                InstallUpdateButton.IsEnabled = false;
                UpdateStatusText.Text = silent ? string.Empty : "检查失败或已是最新，请稍后重试";
                return;
            }
            if (UpdateMath.IsNewer(info.Version, UpdateService.CurrentVersion))
            {
                _availableUpdate = info;
                InstallUpdateButton.IsEnabled = true;
                UpdateStatusText.Text = $"发现新版本 v{info.Version}";
            }
            else
            {
                _availableUpdate = null;
                InstallUpdateButton.IsEnabled = false;
                UpdateStatusText.Text = silent ? string.Empty : "已是最新版本";
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"检查更新异常：{ex.Message}");
            if (!silent)
            {
                UpdateStatusText.Text = "检查失败，请稍后重试";
            }
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    /// <summary>下载并准备更新，然后启动外部脚本替换文件并退出程序。</summary>
    private async void InstallUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null)
        {
            return;
        }
        CheckUpdateButton.IsEnabled = false;
        InstallUpdateButton.IsEnabled = false;
        UpdateProgressBar.Visibility = Visibility.Visible;
        UpdateProgressBar.Value = 0;
        var progress = new Progress<int>(p => UpdateProgressBar.Value = p);
        try
        {
            UpdateStatusText.Text = "正在下载更新…";
            if (!await _host.Update.PrepareAsync(_availableUpdate, progress))
            {
                UpdateStatusText.Text = "下载失败，请稍后重试";
                return;
            }
            UpdateStatusText.Text = "下载完成，正在安装并重启…";
            _host.Update.LaunchUpdater();
            _host.Exit();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"安装更新失败：{ex.Message}");
            UpdateStatusText.Text = "安装失败，请稍后重试";
        }
        finally
        {
            UpdateProgressBar.Visibility = Visibility.Collapsed;
            CheckUpdateButton.IsEnabled = true;
            InstallUpdateButton.IsEnabled = _availableUpdate is not null;
        }
    }
}
