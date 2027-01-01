using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using PerDesktopIcons.Models;
using PerDesktopIcons.Native;
using WinRT.Interop;

namespace PerDesktopIcons.Services;

/// <summary>
/// A2 模式总装配：用原生桌面图标（按虚拟桌面分组），并统一托管设置窗口生命周期与更新下载状态机。
/// </summary>
public sealed class AppHost
{
    public ConfigService Config { get; } = new();
    public DesktopService Desktops { get; } = new();
    public DesktopIconSyncService? Icons { get; private set; }
    public TrayHost? Tray { get; private set; }
    public UpdateService Update { get; } = new();

    public UpdateInfo? AvailableUpdate { get; private set; }
    public string UpdateStatusText { get; private set; } = string.Empty;
    public bool IsCheckingUpdate { get; private set; }
    public bool IsInstallingUpdate { get; private set; }
    public int UpdateProgress { get; private set; }

    public event Action? UpdateStateChanged;

    private MainWindow? _settingsWindow;
    private DispatcherQueue? _uiDispatcher;
    private Action? _onExited;
    private int _exiting;
    private int _openingSettings;

    public void Start(Action? onExited = null)
    {
        _onExited = onExited;
        _uiDispatcher = DispatcherQueue.GetForCurrentThread();
        Config.Load();
        var installerLang = LocalizationService.ReadInstallerDefaultLanguage(AppContext.BaseDirectory);
        if (string.IsNullOrWhiteSpace(Config.Current.AppLanguage) && !string.IsNullOrWhiteSpace(installerLang))
        {
            Config.Current.AppLanguage = installerLang;
            Config.Save();
        }
        LocalizationService.SetLanguage(Config.Current.AppLanguage, installerLang);
        AppLogger.Initialize(Config.ConfigDirectory, Config.Current.EnableLog);
        if (!Config.Current.NativeIconMode)
        {
            Config.Current.NativeIconMode = true;
            Config.Save();
        }
        AppLogger.Info("程序启动");

        // 迁移旧版 Run 项自启，并在后台异步修复旧版计划任务（电池限制/72h中止/旧路径漂移）
        _ = Task.Run(() =>
        {
            AutostartService.MigrateLegacyRunEntry();
            AutostartService.SyncExistingTaskOnStartup();
        });

        Icons = new DesktopIconSyncService(Config, Desktops);

        Tray = new TrayHost(Desktops, Config.Current.Hotkeys);
        Tray.RequestSettings += OpenSettings;
        Tray.RequestToggleOverlay += () => _ = SetIconsVisibleSafeAsync(!(Icons?.IsVisible ?? true));
        Tray.RequestExit += Exit;
        Tray.RequestOpenDesktopFolder += OpenDesktopFolder;
    }

    private void OpenDesktopFolder(string key)
    {
        try
        {
            var paths = Icons?.GetDesktopFolderPaths(key) ?? Array.Empty<string>();
            var path = paths.FirstOrDefault(Directory.Exists) ?? paths.FirstOrDefault();
            if (path is null) return;
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { AppLogger.Warn($"打开桌面文件夹失败：{ex.Message}"); }
    }

    public void OpenSettings() => _ = OpenSettingsAsync();

    public async Task OpenSettingsAsync()
    {
        if (Volatile.Read(ref _exiting) != 0)
        {
            return;
        }
        // 防止双击托盘或同步等待期间重入，避免并发创建两个设置窗口
        if (Interlocked.CompareExchange(ref _openingSettings, 1, 0) != 0)
        {
            return;
        }
        try
        {
            // 关键：先强制同步图标服务到系统当前桌面，再显示设置窗口。
            if (Icons is not null)
            {
                await Icons.EnsureSyncedAsync();
            }

            if (Volatile.Read(ref _exiting) != 0)
            {
                return;
            }

            // EnsureSyncedAsync 内部使用 ConfigureAwait(false)，若从 Win32 WndProc 触发且无同步上下文，
            // await 后可能落到线程池线程；必须切回 UI 线程创建/激活 WinUI 窗口。
            if (_uiDispatcher is not null && !_uiDispatcher.HasThreadAccess)
            {
                var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                if (_uiDispatcher.TryEnqueue(() =>
                {
                    try
                    {
                        ShowOrActivateSettingsWindowOnUiThread();
                        tcs.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                }))
                {
                    await tcs.Task;
                }
            }
            else
            {
                ShowOrActivateSettingsWindowOnUiThread();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"打开设置窗口异常：{ex}");
        }
        finally
        {
            Interlocked.Exchange(ref _openingSettings, 0);
        }
    }

    private void ShowOrActivateSettingsWindowOnUiThread()
    {
        if (Volatile.Read(ref _exiting) != 0)
        {
            return;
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

    public async Task CheckUpdateAsync(bool silent)
    {
        if (IsCheckingUpdate || IsInstallingUpdate || Volatile.Read(ref _exiting) != 0)
        {
            return;
        }
        IsCheckingUpdate = true;
        if (!silent)
        {
            UpdateStatusText = LocalizationService.T("Update.Checking");
        }
        UpdateStateChanged?.Invoke();

        try
        {
            var info = await Update.CheckAsync();
            if (info is null)
            {
                AvailableUpdate = null;
                UpdateStatusText = silent ? string.Empty : LocalizationService.T("Update.CheckFailedOrLatest");
                return;
            }
            if (UpdateMath.IsNewer(info.Version, UpdateService.CurrentVersion))
            {
                AvailableUpdate = info;
                UpdateStatusText = LocalizationService.Format("Update.Available", info.Version);
            }
            else
            {
                AvailableUpdate = null;
                UpdateStatusText = silent ? string.Empty : LocalizationService.T("Update.UpToDate");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"检查更新异常：{ex.Message}");
            if (!silent)
            {
                UpdateStatusText = LocalizationService.T("Update.CheckFailed");
            }
        }
        finally
        {
            IsCheckingUpdate = false;
            UpdateStateChanged?.Invoke();
        }
    }

    public async Task InstallUpdateAsync()
    {
        if (AvailableUpdate is null || IsInstallingUpdate || Volatile.Read(ref _exiting) != 0)
        {
            return;
        }
        var target = AvailableUpdate;
        IsInstallingUpdate = true;
        UpdateProgress = 0;
        UpdateStatusText = LocalizationService.T("Update.Downloading");
        UpdateStateChanged?.Invoke();

        var launchedUpdater = false;
        var progress = new Progress<int>(p =>
        {
            UpdateProgress = p;
            UpdateStateChanged?.Invoke();
        });

        try
        {
            if (!await Update.PrepareAsync(target, progress))
            {
                UpdateStatusText = LocalizationService.T("Update.DownloadFailed");
                return;
            }
            if (Volatile.Read(ref _exiting) != 0)
            {
                return;
            }
            UpdateProgress = 100;
            UpdateStatusText = LocalizationService.T("Update.Installing");
            UpdateStateChanged?.Invoke();
            // 替换文件前先弹出原生提示（旧实现写在更新脚本里调用隐藏编码命令，会被杀软启发式误报拦截）
            UpdateService.ShowRestartNotice();
            if (Volatile.Read(ref _exiting) != 0)
            {
                return;
            }
            Update.LaunchUpdater();
            launchedUpdater = true;
            Exit();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"安装更新失败：{ex.Message}");
            UpdateStatusText = LocalizationService.T("Update.InstallFailed");
        }
        finally
        {
            if (!launchedUpdater)
            {
                IsInstallingUpdate = false;
                UpdateStateChanged?.Invoke();
            }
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

    /// <summary>把指定文件作为图标加入当前桌面（供拖放/图标库调用），实际添加成功返回 true。</summary>
    public async Task<bool> AddIconAsyncFromFile(string path)
    {
        if (Icons is null || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }
        return await Icons.AddIconAsync(path);
    }

    /// <summary>撤销上一次误删的图标。</summary>
    public async Task<bool> UndoRemoveAsync()
    {
        return Icons is not null && await Icons.UndoLastRemoveAsync();
    }

    /// <summary>
    /// 添加图标到当前桌面。用 Win32 原生文件对话框（管理员权限下 FileOpenPicker 不可用）。
    /// 用户取消选择、文件不存在或写入失败时返回 false。
    /// </summary>
    public async Task<bool> AddIconAsync()
    {
        var hwnd = _settingsWindow is not null
            ? WindowNative.GetWindowHandle(_settingsWindow)
            : IntPtr.Zero;
        var filter = LocalizationService.T("AppHost.PickIconFilter");
        var path = NativeMethods.ShowOpenFileDialog(hwnd, LocalizationService.T("AppHost.PickIconTitle"), filter);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || Icons is null)
        {
            return false;
        }
        return await Icons.AddIconAsync(path);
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
            try
            {
                _settingsWindow?.Close();
            }
            catch
            {
                // 忽略退出时关闭窗口异常
            }
            _settingsWindow = null;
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
