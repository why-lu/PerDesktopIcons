namespace PerDesktopIcons.Services;

/// <summary>
/// 统一的数据目录解析：
/// - Update / Undo / BingWallpapers / CustomWallpapers 放在 exe 所在盘的 PerDesktopIcons 目录（大文件不挤占 C 盘）；
/// - DesktopIcons（每次切换虚拟桌面都要高频搬移）优先放在与用户桌面同一盘符的目录，
///   让 NTFS File.Move 保持微秒级原子重命名（零拷贝），避免 exe 在 D 盘而桌面在 C 盘时
///   每次切桌面退化为跨卷完整拷贝。
/// </summary>
public static class AppPaths
{
    private static readonly string _root = BuildExeDriveRoot(
        AppContext.BaseDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    private static readonly string _desktopIcons = ResolveDesktopIconsRoot(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        AppContext.BaseDirectory);

    /// <summary>exe 所在盘的数据根目录，例如 D:\PerDesktopIcons 或 C:\PerDesktopIcons。</summary>
    public static string Root => _root;

    /// <summary>按虚拟桌面分组存放的图标文件（与用户桌面同盘符，确保同卷原子移动）。</summary>
    public static string DesktopIcons => _desktopIcons;

    /// <summary>旧版按 exe 所在盘存放的图标分组目录（用于首次升级时的平滑迁移）。</summary>
    public static string LegacyExeDriveDesktopIcons => Path.Combine(_root, "DesktopIcons");

    /// <summary>删除操作的撤销备份。</summary>
    public static string Undo => Path.Combine(_root, "Undo");

    /// <summary>首次运行自动冷备份与手动桌面快照目录。</summary>
    public static string Backups => Path.Combine(_root, "Backups");

    /// <summary>每次图标变更使用的有限滚动恢复快照。</summary>
    public static string IconChangeBackups => Path.Combine(Backups, "IconChanges");

    /// <summary>更新包下载与暂存。</summary>
    public static string Update => ResolveUpdateRoot(AppContext.BaseDirectory, _root);

    internal static string ResolveUpdateRoot(string appDir, string dataRoot)
    {
        var preferred = Path.Combine(dataRoot, "Update");
        return Models.UpdateMath.Overlaps(appDir, preferred)
            ? Path.GetFullPath(dataRoot).TrimEnd('\\', '/') + ".Update"
            : preferred;
    }

    /// <summary>Bing 壁纸缓存。</summary>
    public static string BingWallpapers => Path.Combine(_root, "Wallpapers", "Bing");

    /// <summary>用户导入的自定义壁纸库（位于 exe 所在盘，避免占用 C 盘空间）。</summary>
    public static string CustomWallpapers => Path.Combine(_root, "Wallpapers", "Custom");

    /// <summary>纯路径计算（便于单元测试）：决定 DesktopIcons 的同盘存放位置。</summary>
    public static string ResolveDesktopIconsRoot(
        string userDesktopPath,
        string localAppDataPath,
        string appBaseDirectory)
    {
        var desktopRoot = GetNormalizedDriveRoot(userDesktopPath);
        var localRoot = GetNormalizedDriveRoot(localAppDataPath);
        var appRoot = GetNormalizedDriveRoot(appBaseDirectory);

        // 1. 优先与用户桌面同盘且位于 LocalAppData（例如两者都在 C:\），避免在盘符根目录新建文件夹
        if (!string.IsNullOrEmpty(desktopRoot) &&
            string.Equals(desktopRoot, localRoot, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(localAppDataPath))
        {
            return Path.Combine(localAppDataPath, "PerDesktopIcons", "DesktopIcons");
        }

        // 2. 用户把桌面移到了非系统盘（如 D:\Desktop），直接落到该盘 PerDesktopIcons\DesktopIcons
        if (!string.IsNullOrEmpty(desktopRoot))
        {
            return Path.Combine(desktopRoot, "PerDesktopIcons", "DesktopIcons");
        }

        // 3. 兜底退回 exe 所在盘
        return Path.Combine(BuildExeDriveRoot(appBaseDirectory, localAppDataPath), "DesktopIcons");
    }

    internal static string BuildExeDriveRoot(string appBaseDirectory, string localAppDataPath)
    {
        var drive = GetNormalizedDriveRoot(appBaseDirectory);
        if (!string.IsNullOrEmpty(drive))
        {
            return Path.Combine(drive, "PerDesktopIcons");
        }
        return Path.Combine(localAppDataPath, "PerDesktopIcons");
    }

    private static string GetNormalizedDriveRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }
        var root = Path.GetPathRoot(path);
        // 仅接受带盘符的本地根路径（如 "C:\"），排除 UNC 共享路径
        if (string.IsNullOrWhiteSpace(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return string.Empty;
        }
        return root;
    }
}
