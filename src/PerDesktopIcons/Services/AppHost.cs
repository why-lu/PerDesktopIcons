using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;
using PerDesktopIcons;
using PerDesktopIcons.Native;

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

    private MainWindow? _settingsWindow;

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
        else
        {
            // 窗口此前创建时可能在别的虚拟桌面；管理员进程窗口不会自动跟随系统切换，
            // 每次打开都强制移到当前桌面并刷新状态，避免“在桌面二打开却显示桌面一”。
            try
            {
                var hwnd = WindowNative.GetWindowHandle(_settingsWindow);
                Desktops.MoveWindowToCurrentDesktop(hwnd);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"设置窗口移到当前桌面失败：{ex.Message}");
            }
            _settingsWindow.RefreshFromHost();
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

    /// <summary>撤销上一次误删的图标。</summary>
    public async Task<bool> UndoRemoveAsync()
    {
        return Icons is not null && await Icons.UndoLastRemoveAsync();
    }

    /// <summary>
    /// 添加图标到当前桌面。用 Win32 原生文件对话框（管理员权限下 FileOpenPicker 不可用）。
    /// </summary>
    public async Task AddIconAsync()
    {
        var hwnd = _settingsWindow is not null
            ? WindowNative.GetWindowHandle(_settingsWindow)
            : IntPtr.Zero;
        const string filter = "快捷方式和程序\0*.lnk;*.exe;*.url\0所有文件\0*.*\0\0";
        var path = NativeMethods.ShowOpenFileDialog(hwnd, "选择要添加的图标", filter);
        if (!string.IsNullOrWhiteSpace(path) && Icons is not null)
        {
            await Icons.AddIconAsync(path);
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
