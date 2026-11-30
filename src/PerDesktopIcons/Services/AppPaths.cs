namespace PerDesktopIcons.Services;

/// <summary>
/// 统一的数据目录解析：所有运行时数据都放在"程序 exe 所在盘"的 PerDesktopIcons 文件夹下。
///
/// 为什么按 exe 所在盘而不是写死 D 盘？
/// - 写死 D 盘时，装到没有 D 盘的电脑（很多轻薄本只有 C 盘）会因创建目录失败而崩溃。
/// - 跟随 exe 所在盘后：exe 放 D 盘 -> D:\PerDesktopIcons（本机现有数据位置不变，零影响）；
///   exe 放 C 盘 -> C:\PerDesktopIcons；放 E 盘 -> E:\PerDesktopIcons。装哪盘都能用。
///
/// 盘符取自 AppContext.BaseDirectory（.NET 提供的"当前程序所在目录"）。
/// 极端情况下拿不到盘符（如某些网络路径），退回系统用户目录，保证仍能运行。
/// </summary>
public static class AppPaths
{
    private static readonly string _root = BuildRoot();

    /// <summary>数据根目录，例如 D:\PerDesktopIcons 或 C:\PerDesktopIcons。</summary>
    public static string Root => _root;

    /// <summary>按虚拟桌面分组存放的图标文件。</summary>
    public static string DesktopIcons => System.IO.Path.Combine(_root, "DesktopIcons");

    /// <summary>删除操作的撤销备份。</summary>
    public static string Undo => System.IO.Path.Combine(_root, "Undo");

    /// <summary>更新包下载与暂存。</summary>
    public static string Update => System.IO.Path.Combine(_root, "Update");

    /// <summary>Bing 壁纸缓存。</summary>
    public static string BingWallpapers => System.IO.Path.Combine(_root, "Wallpapers", "Bing");

    private static string BuildRoot()
    {
        // Path.GetPathRoot 返回路径的盘符部分，例如 "D:\"。
        var drive = System.IO.Path.GetPathRoot(AppContext.BaseDirectory);
        if (!string.IsNullOrWhiteSpace(drive))
        {
            return System.IO.Path.Combine(drive, "PerDesktopIcons");
        }
        // 兜底：拿不到盘符时退回用户目录，避免崩溃。
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return System.IO.Path.Combine(local, "PerDesktopIcons");
    }
}
