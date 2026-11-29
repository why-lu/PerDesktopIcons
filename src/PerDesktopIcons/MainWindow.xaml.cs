using System.Collections.ObjectModel;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PerDesktopIcons.Models;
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
    private readonly ObservableCollection<string> _icons = new();
    private readonly ObservableCollection<ManagedIconInfo> _library = new();
    private readonly Dictionary<string, StorageFile> _fileCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Guid> _desktopIds = new();
    private readonly IntPtr _hwnd;
    private bool _loading = true;

    public MainWindow()
    {
        InitializeComponent();

        var hwnd = WindowNative.GetWindowHandle(this);
        _hwnd = hwnd;
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);
        appWindow.Resize(new Windows.Graphics.SizeInt32(960, 680));

        IconsList.ItemsSource = _icons;
        LibraryList.ItemsSource = _library;
        LoadState();
    }

    private void LoadState()
    {
        _loading = true;
        CurrentDesktopText.Text = $"当前桌面：{_host.Desktops.CurrentKey}";

        _icons.Clear();
        foreach (var name in _host.Icons?.GetCurrentFiles() ?? Array.Empty<string>())
        {
            _icons.Add(name);
        }

        _ = LoadLibraryAsync();

        _desktopIds.Clear();
        _desktopIds.AddRange(_host.Desktops.GetDesktopIds());
        DesktopList.ItemsSource = _desktopIds
            .Select((id, i) => $"桌面 {i + 1}{(id.ToString("N") == _host.Desktops.CurrentKey ? "（当前）" : string.Empty)}")
            .ToList();

        OverlayToggle.IsOn = _host.Icons?.IsVisible ?? true;
        _loading = false;
    }

    /// <summary>
    /// 异步预加载图标库：取每个文件的 StorageFile 和真实图标缩略图。
    /// 预先缓存后，拖动事件里就不需要任何 await，避免 UI 线程同步等待 WinRT 异步导致拖放被取消。
    /// </summary>
    private async Task LoadLibraryAsync()
    {
        var infos = _host.Icons?.GetManagedIcons() ?? Array.Empty<ManagedIconInfo>();
        var snapshot = infos.ToList();

        _library.Clear();
        _fileCache.Clear();

        foreach (var info in snapshot)
        {
            var item = new ManagedIconInfo
            {
                Name = info.Name,
                SourcePath = info.SourcePath,
                OriginLabel = info.OriginLabel,
                DesktopsLabel = info.DesktopsLabel,
            };

            if (!string.IsNullOrWhiteSpace(info.SourcePath) &&
                System.IO.File.Exists(info.SourcePath))
            {
                try
                {
                    var file = await StorageFile.GetFileFromPathAsync(info.SourcePath);
                    _fileCache[item.Name] = file;

                    // 用 SHGetFileInfo 取真实图标：.lnk/.url/.exe 都能正确显示，
                    // 比 GetThumbnailAsync 可靠（后者对快捷方式经常返回空白）。
                    item.Icon = await FileIconService.GetIconAsync(info.SourcePath, 32);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"加载图标预览失败 {info.Name}：{ex.Message}");
                }
            }

            _library.Add(item);
        }
    }

    /// <summary>
    /// 鼠标在图标库项上按下时，用 Win32 原生 SHDoDragDrop 把文件以 CF_HDROP 拖出到 Explorer 桌面。
    /// 这是 Explorer 原生支持的格式，绕过 WinUI DataPackage 跨进程拖放不可靠的问题。
    /// 调用会阻塞到用户放开鼠标；放到桌面后由实时监听纳入当前桌面。
    /// </summary>
    private void LibraryList_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse)
        {
            return;
        }
        var point = e.GetCurrentPoint(LibraryList);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }
        // 找到鼠标下的图标库项
        var element = e.OriginalSource as Microsoft.UI.Xaml.DependencyObject;
        ManagedIconInfo? info = null;
        while (element is not null)
        {
            if (element is Microsoft.UI.Xaml.FrameworkElement fe && fe.DataContext is ManagedIconInfo mi)
            {
                info = mi;
                break;
            }
            element = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element);
        }
        if (info is null || string.IsNullOrWhiteSpace(info.SourcePath) ||
            !System.IO.File.Exists(info.SourcePath))
        {
            return;
        }
        ShellDragDrop.DragFiles(_hwnd, new[] { info.SourcePath });
    }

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
            foreach (var item in items.OfType<StorageFile>())
            {
                await _host.AddIconAsyncFromFile(item.Path);
            }
            LoadState();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"拖入当前桌面失败：{ex.Message}");
        }
    }

    /// <summary>把图标库选中的文件复制到当前桌面（不依赖跨进程拖放，100% 可靠）。</summary>
    private async void AddFromLibraryButton_Click(object sender, RoutedEventArgs e)
    {
        if (LibraryList.SelectedItem is not ManagedIconInfo info)
        {
            return;
        }
        await _host.AddIconAsyncFromFile(info.SourcePath);
        LoadState();
    }

    private async void AddButton_Click(object sender, RoutedEventArgs e)
    {
        await _host.AddIconAsync();
        LoadState();
    }

    private void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        var name = IconsList.SelectedItem as string;
        if (!string.IsNullOrEmpty(name))
        {
            _host.Icons?.RemoveIcon(name);
            LoadState();
        }
    }

    private void MoveSelected(int delta)
    {
        var index = IconsList.SelectedIndex;
        var target = index + delta;
        if (index < 0 || target < 0 || target >= _icons.Count)
        {
            return;
        }
        _host.Icons?.MoveIcon(index, target);
        LoadState();
        IconsList.SelectedIndex = target;
    }

    private void UpButton_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);

    private void DownButton_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => LoadState();

    private void DesktopList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        var index = DesktopList.SelectedIndex;
        if (index >= 0 && index < _desktopIds.Count)
        {
            _host.Desktops.SwitchTo(index);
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
}
