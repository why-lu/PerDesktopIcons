using System.Collections.ObjectModel;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PerDesktopIcons.Services;
using WinRT.Interop;

namespace PerDesktopIcons;

/// <summary>
/// 设置窗口：A2 原生桌面图标模式下，管理当前桌面的图标文件和顺序。
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly AppHost _host = App.Host;
    private readonly ObservableCollection<string> _icons = new();
    private readonly List<Guid> _desktopIds = new();
    private bool _loading = true;

    public MainWindow()
    {
        InitializeComponent();

        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);
        appWindow.Resize(new Windows.Graphics.SizeInt32(860, 620));

        IconsList.ItemsSource = _icons;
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

        _desktopIds.Clear();
        _desktopIds.AddRange(_host.Desktops.GetDesktopIds());
        DesktopList.ItemsSource = _desktopIds
            .Select((id, i) => $"桌面 {i + 1}{(id.ToString("N") == _host.Desktops.CurrentKey ? "（当前）" : string.Empty)}")
            .ToList();

        OverlayToggle.IsOn = _host.Icons?.IsVisible ?? true;
        _loading = false;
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
