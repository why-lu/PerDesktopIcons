using System.Collections.ObjectModel;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PerDesktopIcons.Models;
using PerDesktopIcons.Services;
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
    private readonly List<Guid> _desktopIds = new();
    private bool _loading = true;

    public MainWindow()
    {
        InitializeComponent();

        var hwnd = WindowNative.GetWindowHandle(this);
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

        _library.Clear();
        foreach (var info in _host.Icons?.GetManagedIcons() ?? Array.Empty<ManagedIconInfo>())
        {
            _library.Add(info);
        }

        _desktopIds.Clear();
        _desktopIds.AddRange(_host.Desktops.GetDesktopIds());
        DesktopList.ItemsSource = _desktopIds
            .Select((id, i) => $"桌面 {i + 1}{(id.ToString("N") == _host.Desktops.CurrentKey ? "（当前）" : string.Empty)}")
            .ToList();

        OverlayToggle.IsOn = _host.Icons?.IsVisible ?? true;
        _loading = false;
    }

    /// <summary>
    /// 从图标库拖出：把该项对应的真实文件作为 StorageItem 放入 DataPackage，
    /// 用户拖到真实桌面后由 Explorer 复制/创建，随后被实时监听纳入当前桌面。
    /// </summary>
    private void LibraryList_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.FirstOrDefault() is not ManagedIconInfo info)
        {
            e.Cancel = true;
            return;
        }
        if (string.IsNullOrEmpty(info.SourcePath) || !System.IO.File.Exists(info.SourcePath))
        {
            e.Cancel = true;
            return;
        }
        try
        {
            // GetFileFromPathAsync 是本地文件查询，同步等待避免引入异步 deferral 复杂度。
            var storageFile = Windows.Storage.StorageFile.GetFileFromPathAsync(info.SourcePath)
                .GetAwaiter().GetResult();
            e.Data.SetStorageItems(new[] { storageFile });
            e.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"准备拖放图标失败：{ex.Message}");
            e.Cancel = true;
        }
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
