using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace PerDesktopIcons;

/// <summary>
/// 未打包（unpackaged）WinUI 3 应用入口。
/// 先初始化 COM wrappers，再把当前线程切到 WinUI 的 DispatcherQueue。
/// </summary>
public static class Program
{
    [STAThread]
    private static void Main()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        Application.Start(_ =>
        {
            var queue = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(queue));
            _ = new App();
        });
    }
}
