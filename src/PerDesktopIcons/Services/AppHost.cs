using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace PerDesktopIcons.Services;

/// <summary>
/// A2 模式总装配：用原生桌面图标（按虚拟桌面分组），不再使用自绘覆盖层。
/// </summary>
public sealed class AppHost
{
    public ConfigService Config { get; } = new();
    public DesktopService Desktops { get; } = new();
    public DesktopIconSyncService? Icons { get; private set; }
    public TrayHost? Tray { get; private set; }

    private Window? _settingsWindow;

    public void Start()
    {
        Config.Load();
        Config.Current.NativeIconMode = true;
        Config.Save();

        Icons = new DesktopIconSyncService(Config, Desktops);

        Tray = new TrayHost(Desktops);
        Tray.RequestSettings += OpenSettings;
        Tray.RequestToggleOverlay += () => Icons?.SetVisible(!(Icons?.IsVisible ?? true));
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

    /// <summary>把指定文件作为图标加入当前桌面（供拖放调用）。</summary>
    public async Task AddIconAsyncFromFile(string path)
    {
        if (Icons is not null && !string.IsNullOrWhiteSpace(path))
        {
            await Icons.AddIconAsync(path);
        }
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
        if (file is not null && Icons is not null)
        {
            await Icons.AddIconAsync(file.Path);
        }
    }

    public void Exit()
    {
        Icons?.Dispose();
        Tray?.Dispose();
        Desktops.Dispose();
        Application.Current.Exit();
    }
}
