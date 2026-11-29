using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PerDesktopIcons.Models;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace PerDesktopIcons.Services;

/// <summary>
/// 把配置、虚拟桌面、覆盖层、托盘和 WinUI 设置窗口串起来。
/// </summary>
public sealed class AppHost
{
    public ConfigService Config { get; } = new();
    public DesktopService Desktops { get; } = new();
    public DesktopOverlay? Overlay { get; private set; }
    public TrayHost? Tray { get; private set; }

    private Window? _settingsWindow;

    public void Start()
    {
        Config.Load();
        Overlay = new DesktopOverlay(Config, Desktops);
        Overlay.RequestAddIcon += () => _ = AddIconAsync();
        Overlay.RequestSettings += OpenSettings;

        Tray = new TrayHost(Desktops);
        Tray.RequestSettings += OpenSettings;
        Tray.RequestToggleOverlay += () =>
        {
            if (Overlay is not null)
            {
                Overlay.SetVisible(!Overlay.IsVisible);
            }
        };
        Tray.RequestExit += Exit;
    }

    public void OpenSettings()
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new MainWindow();
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }
        _settingsWindow.Activate();
    }

    /// <summary>用 WinUI 文件选择器添加图标到当前桌面。</summary>
    public async Task AddIconAsync()
    {
        var window = _settingsWindow ?? new MainWindow();
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.Desktop,
            ViewMode = PickerViewMode.List,
        };
        picker.FileTypeFilter.Add(".lnk");
        picker.FileTypeFilter.Add(".exe");

        var hwnd = WindowNative.GetWindowHandle(window);
        InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        var icons = Config.GetIcons(Desktops.CurrentKey);
        icons.Add(new DesktopIcon
        {
            Path = file.Path,
            DisplayName = Path.GetFileNameWithoutExtension(file.Path),
            X = 120 + (icons.Count % 6) * 96,
            Y = 40 + (icons.Count / 6) * 112,
            MonitorIndex = 0,
        });
        Config.Save();
        Overlay?.Refresh();
    }

    public void Exit()
    {
        Tray?.Dispose();
        Overlay?.Dispose();
        Desktops.Dispose();
        Application.Current.Exit();
    }
}
