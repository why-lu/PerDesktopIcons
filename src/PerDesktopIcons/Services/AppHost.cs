using Microsoft.UI.Xaml;
using WinRT.Interop;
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
    public UpdateService Update { get; } = new();

    private MainWindow? _settingsWindow;
    private Action? _onExited;
    private int _exiting;

    public void Start(Action? onExited = null)
    {
        _onExited = onExited;
        Config.Load();
        AppLogger.Initialize(Config.ConfigDirectory, Config.Current.EnableLog);
        if (!Config.Current.NativeIconMode)
        {
            Config.Current.NativeIconMode = true;
            Config.Save();
        }
        AppLogger.Info("程序启动");

        // 迁移旧版 Run 项自启到计划任务（避免开机被 UAC 拦截导致“开了却没自启”）
        AutostartService.MigrateLegacyRunEntry();

        Icons = new DesktopIconSyncService(Config, Desktops);

        Tray = new TrayHost(Desktops, Config.Current.Hotkeys);
        Tray.RequestSettings += OpenSettings;
        Tray.RequestToggleOverlay += () => _ = SetIconsVisibleSafeAsync(!(Icons?.IsVisible ?? true));
        Tray.RequestExit += Exit;
    }

    public void OpenSettings() => _ = OpenSettingsAsync();

    public async Task OpenSettingsAsync()
    {
        try
        {
            // 关键：先强制同步图标服务到系统当前桌面，再显示设置窗口。
            // 管理员进程常收不到虚拟桌面 COM 通知，5 秒轮询有延迟，
            // 不同步就打开会显示上一个桌面的图标，与真实桌面不一致。
            if (Icons is not null)
            {
                await Icons.EnsureSyncedAsync();
            }

            if (_settingsWindow is null)
            {
                _settingsWindow = new MainWindow();
                _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            }
            else
            {
                // 窗口此前创建时可能在别的虚拟桌面；管理员进程窗口不会自动跟随系统切换，
                // 每次打开都强制移到当前桌面。
                try
                {
                    var hwnd = WindowNative.GetWindowHandle(_settingsWindow);
                    Desktops.MoveWindowToCurrentDesktop(hwnd);
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"设置窗口移到当前桌面失败：{ex.Message}");
                }
                _settingsWindow.RefreshFromHost();
            }
            _settingsWindow.Activate();
        }
        catch (Exception ex)
        {
            AppLogger.Error($"打开设置窗口异常：{ex}");
        }
    }

    private async Task SetIconsVisibleSafeAsync(bool visible)
    {
        try
        {
            if (Icons is not null)
            {
                await Icons.SetVisibleAsync(visible);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"切换桌面图标显示状态异常：{ex}");
        }
    }

    /// <summary>把指定文件作为图标加入当前桌面（供拖放/图标库调用），实际添加返回 true。</summary>
    public async Task<bool> AddIconAsyncFromFile(string path)
    {
        if (Icons is null || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }
        await Icons.AddIconAsync(path);
        return true;
    }

    /// <summary>撤销上一次误删的图标。</summary>
    public async Task<bool> UndoRemoveAsync()
    {
        return Icons is not null && await Icons.UndoLastRemoveAsync();
    }

    /// <summary>
    /// 添加图标到当前桌面。用 Win32 原生文件对话框（管理员权限下 FileOpenPicker 不可用）。
    /// 用户取消选择或文件不存在时返回 false。
    /// </summary>
    public async Task<bool> AddIconAsync()
    {
        var hwnd = _settingsWindow is not null
            ? WindowNative.GetWindowHandle(_settingsWindow)
            : IntPtr.Zero;
        const string filter = "快捷方式和程序\0*.lnk;*.exe;*.url\0所有文件\0*.*\0\0";
        var path = NativeMethods.ShowOpenFileDialog(hwnd, "选择要添加的图标", filter);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || Icons is null)
        {
            return false;
        }
        await Icons.AddIconAsync(path);
        return true;
    }

    public void Exit()
    {
        if (Interlocked.Exchange(ref _exiting, 1) != 0)
        {
            return;
        }
        try
        {
            AppLogger.Info("程序开始有序退出");
            Icons?.Dispose();
            Tray?.Dispose();
            Update.Dispose();
            Desktops.Dispose();
        }
        catch (Exception ex)
        {
            AppLogger.Error($"退出清理异常：{ex}");
        }
        finally
        {
            _onExited?.Invoke();
            Application.Current.Exit();
        }
    }
}
