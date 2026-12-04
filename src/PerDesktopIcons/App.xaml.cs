using Microsoft.UI.Xaml;
using PerDesktopIcons.Native;
using PerDesktopIcons.Services;

namespace PerDesktopIcons;

/// <summary>
/// 应用入口：不显示主窗口，常驻托盘 + 原生分桌面图标。
/// 包含单实例互斥锁保护与全局未捕获异常记录，防止双开争抢桌面文件或静默闪退。
/// </summary>
public partial class App : Application
{
    public const string SingleInstanceMutexName = "Local\\PerDesktopIcons_SingleInstance";
    public const string ShowSettingsMessageName = "PerDesktopIcons.ShowSettings";

    public static AppHost Host { get; private set; } = null!;

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;

    public App()
    {
        InitializeComponent();

        UnhandledException += OnWinUiUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        Host = new AppHost();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // 单实例检查：若已有实例在运行，唤醒其设置窗口并立即退出，绝不触碰桌面文件或配置。
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out _ownsMutex);
        if (!_ownsMutex)
        {
            SignalExistingInstance();
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Exit();
            return;
        }

        // 默认 OnLastWindowClose：关闭设置窗口会连进程一起退出。
        // 改为显式退出后，关掉设置窗口只是隐藏窗口，程序继续在托盘常驻；
        // 只有托盘菜单“退出”才调用 Application.Current.Exit() 真正结束。
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        Host.Start(ReleaseSingleInstanceMutex);
    }

    private void ReleaseSingleInstanceMutex()
    {
        if (_singleInstanceMutex is null)
        {
            return;
        }
        try
        {
            if (_ownsMutex)
            {
                _singleInstanceMutex.ReleaseMutex();
                _ownsMutex = false;
            }
        }
        catch
        {
            // 释放互斥锁异常可安全忽略
        }
        finally
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
    }

    private static void SignalExistingInstance()
    {
        try
        {
            var hwnd = NativeMethods.FindWindowW(TrayHost.WindowClass, null);
            if (hwnd != IntPtr.Zero)
            {
                var msg = NativeMethods.RegisterWindowMessageW(ShowSettingsMessageName);
                if (msg != 0)
                {
                    NativeMethods.PostMessageW(hwnd, msg, IntPtr.Zero, IntPtr.Zero);
                }
            }
        }
        catch
        {
            // 唤醒失败时静默退出即可
        }
    }

    private static void OnWinUiUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        AppLogger.Error($"WinUI 未捕获异常：{e.Exception}");
    }

    private static void OnDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs e)
    {
        AppLogger.Error($"AppDomain 未捕获异常（Terminating={e.IsTerminating}）：{e.ExceptionObject}");
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLogger.Error($"后台 Task 未观察异常：{e.Exception}");
        e.SetObserved();
    }
}
