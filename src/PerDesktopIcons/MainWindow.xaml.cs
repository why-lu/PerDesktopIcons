using System.Collections.ObjectModel;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PerDesktopIcons.Models;
using PerDesktopIcons.Services;
using WinRT.Interop;

namespace PerDesktopIcons;

/// <summary>
/// 设置窗口：管理当前桌面的图标、桌面切换和常用开关。
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly AppHost _host = App.Host;
    private readonly ObservableCollection<DesktopIcon> _icons = new();
    private readonly List<Guid> _desktopIds = new();
    private bool _loading = true;

    public MainWindow()
    {
        InitializeComponent();

        // WinUI 3 的 Window 没有 XAML Width/Height 属性，需用 AppWindow 设置尺寸。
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
        foreach (var icon in _host.Config.GetIcons(_host.Desktops.CurrentKey))
        {
            _icons.Add(icon);
        }

        _desktopIds.Clear();
        _desktopIds.AddRange(_host.Desktops.GetDesktopIds());
        DesktopList.ItemsSource = _desktopIds
            .Select((id, i) => $"桌面 {i + 1}{(id.ToString("N") == _host.Desktops.CurrentKey ? "（当前）" : string.Empty)}")
            .ToList();

        OverlayToggle.IsOn = _host.Overlay?.IsVisible ?? true;
        SnapToggle.IsOn = _host.Config.Current.SnapToGrid;
        IconSizeSlider.Value = _host.Config.Current.IconSize;

        _loading = false;
    }

    private void RefreshIcons()
    {
        _icons.Clear();
        foreach (var icon in _host.Config.GetIcons(_host.Desktops.CurrentKey))
        {
            _icons.Add(icon);
        }
    }

    private async void AddButton_Click(object sender, RoutedEventArgs e)
    {
        await _host.AddIconAsync();
        RefreshIcons();
    }

    private void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        var index = IconsList.SelectedIndex;
        if (index < 0)
        {
            return;
        }
        var configList = _host.Config.GetIcons(_host.Desktops.CurrentKey);
        if (index < configList.Count)
        {
            configList.RemoveAt(index);
            _host.Config.Save();
            _host.Overlay?.Refresh();
            RefreshIcons();
        }
    }

    private void MoveSelected(int delta)
    {
        var index = IconsList.SelectedIndex;
        var list = _host.Config.GetIcons(_host.Desktops.CurrentKey);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= list.Count)
        {
            return;
        }
        (list[index], list[target]) = (list[target], list[index]);
        _host.Config.Save();
        _host.Overlay?.Refresh();
        RefreshIcons();
        IconsList.SelectedIndex = target;
    }

    private void UpButton_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);

    private void DownButton_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        _host.Overlay?.ApplyCurrentDesktop();
        LoadState();
    }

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
        if (_loading || _host.Overlay is null)
        {
            return;
        }
        _host.Overlay.SetVisible(OverlayToggle.IsOn);
    }

    private void SnapToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        _host.Config.Current.SnapToGrid = SnapToggle.IsOn;
        _host.Config.Save();
    }

    private void IconSizeSlider_ValueChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        _host.Config.Current.IconSize = (int)IconSizeSlider.Value;
        _host.Config.Save();
        _host.Overlay?.Refresh();
    }
}
