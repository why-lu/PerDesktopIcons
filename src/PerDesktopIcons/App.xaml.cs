using Microsoft.UI.Xaml;
using PerDesktopIcons.Services;

namespace PerDesktopIcons;

/// <summary>
/// 应用入口：不显示主窗口，常驻托盘 + 桌面图标覆盖层。
/// </summary>
public partial class App : Application
{
    public static AppHost Host { get; private set; } = null!;

    public App()
    {
        InitializeComponent();
        Host = new AppHost();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // 默认 OnLastWindowClose：关闭设置窗口会连进程一起退出。
        // 改为显式退出后，关掉设置窗口只是隐藏窗口，程序继续在托盘常驻；
        // 只有托盘菜单“退出”才调用 Application.Current.Exit() 真正结束。
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        Host.Start();
    }
}
