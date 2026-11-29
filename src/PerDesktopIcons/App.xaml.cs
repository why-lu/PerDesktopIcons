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
        Host.Start();
    }
}
