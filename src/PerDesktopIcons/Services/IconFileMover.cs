using System.Runtime.InteropServices;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// 桌面图标物理文件搬移与目录管理：
/// 负责真实桌面（用户/公共）与分组目录之间的文件移动、旧目录/跨盘目录平滑迁移、
/// 目录扫描、路径解析和 .lnk 快捷方式生成。
/// </summary>
public sealed class IconFileMover
{
    private static readonly HashSet<string> VirtualNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "此电脑", "This PC", "我的电脑", "My Computer", "回收站", "Recycle Bin", "网络", "Network",
    };

    public string StoreRoot { get; }
    public string UserDesktop { get; }
    public string PublicDesktop { get; }

    public IconFileMover(string storeRoot, string userDesktop, string publicDesktop)
    {
        StoreRoot = storeRoot;
        UserDesktop = userDesktop;
        PublicDesktop = publicDesktop;
        Directory.CreateDirectory(StoreRoot);
    }

    public string RealDesktopFor(DesktopSource source) =>
        source == DesktopSource.User ? UserDesktop : PublicDesktop;

    public string FolderFor(string key, DesktopSource source)
    {
        if (!IconSyncMath.IsValidDesktopKey(key))
            throw new ArgumentException("无效的桌面 key。", nameof(key));
        return Path.Combine(StoreRoot, key.Trim(), source == DesktopSource.User ? "User" : "Public");
    }

    public void EnsureFolder(string key, DesktopSource source) =>
        Directory.CreateDirectory(FolderFor(key, source));

    public static string Sanitize(string key)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(key.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private static bool IsSafePath(string root, string path)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(path);
        return fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 校验分组存储路径（StoreRoot / 桌面 key 目录 / User|Public 子目录）中没有目录链接/联接点：
    /// 本程序以管理员权限运行，若存储目录被替换成指向系统目录的 junction，搬移/覆盖文件会波及目录外文件。
    /// </summary>
    public bool IsStoreFolderSafe(string key, DesktopSource source)
    {
        if (!IconSyncMath.IsValidDesktopKey(key)) return false;
        try
        {
            var dirs = new[]
            {
                StoreRoot,
                Path.Combine(StoreRoot, key.Trim()),
                FolderFor(key, source),
            };
            foreach (var dir in dirs)
            {
                if (Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                {
                    AppLogger.Warn($"拒绝通过目录链接访问图标存储目录：{dir}");
                    return false;
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"校验图标存储目录失败（{key}）：{ex.Message}");
            return false;
        }
    }

    /// <summary>删除文件（清除只读属性）：用于删除从只读源复制出的桌面/分组图标副本。</summary>
    public static void DeleteFileForce(string path)
    {
        if (!File.Exists(path)) return;
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
        File.Delete(path);
    }

    private bool TryGetIconPath(string key, string name, DesktopSource source, bool stored, out string path)
    {
        path = string.Empty;
        if (!IconSyncMath.IsValidDesktopKey(key) || !IconSyncMath.IsSafeIconFileName(name)) return false;
        var root = stored ? FolderFor(key, source) : RealDesktopFor(source);
        path = Path.Combine(root, name);
        return IsSafePath(stored ? StoreRoot : root, path);
    }

    public static List<string> ScanDesktop(string directory)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return new List<string>();
            }
            return Directory.GetFiles(directory)
                .Select(path => Path.GetFileName(path) ?? string.Empty)
                .Where(name => !IconSyncMath.IsIgnoredDesktopFile(name))
                .Where(name => !VirtualNames.Contains(name))
                .ToList();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"扫描桌面失败 {directory}：{ex.Message}");
            return new List<string>();
        }
    }

    /// <summary>把指定桌面的图标从真实桌面移出到分组目录；被占用无法移动的项通过 onLocked 回调登记。</summary>
    public void MoveOut(string key, IEnumerable<(string Name, DesktopSource Source)> icons, Action<string> onLocked)
    {
        foreach (var (name, source) in icons)
        {
            if (!TryMoveOut(key, name, source))
            {
                onLocked(name);
            }
        }
    }

    /// <summary>
    /// 把单个图标从真实桌面移入分组目录，成功（含桌面文件已不存在）返回 true。
    /// 分组目录里可能残留同名的旧副本（崩溃恢复、历史退出同步、撤销恢复等场景），
    /// 直接 File.Move 会因目标已存在而永久失败，使该图标每次切出都被登记为“被占用”并滞留在桌面；
    /// 此时桌面副本是当前桌面正在使用的真身，应清除只读属性后覆盖旧副本完成归位。
    /// </summary>
    public bool TryMoveOut(string key, string name, DesktopSource source)
    {
        if (!TryGetIconPath(key, name, source, false, out var src) || !TryGetIconPath(key, name, source, true, out var dst))
        {
            return false;
        }
        if (!IsStoreFolderSafe(key, source))
        {
            return false;
        }
        try
        {
            if (!File.Exists(src))
            {
                return true;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            if (File.Exists(dst))
            {
                var attributes = File.GetAttributes(dst);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(dst, attributes & ~FileAttributes.ReadOnly);
                }
            }
            File.Move(src, dst, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"移出桌面图标 {name} 失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>把指定桌面的图标从分组目录移回真实桌面（不覆盖已有文件）。</summary>
    public bool MoveIn(string key, IEnumerable<(string Name, DesktopSource Source)> icons)
    {
        var success = true;
        foreach (var (name, source) in icons)
        {
            if (!IconSyncMath.IsValidDesktopKey(key) || !IsStoreFolderSafe(key, source))
            {
                success = false;
                continue;
            }
            if (!TryGetIconPath(key, name, source, true, out var src) || !TryGetIconPath(key, name, source, false, out var dst)) { success = false; continue; }
            var realDesktop = RealDesktopFor(source);
            try
            {
                if (File.Exists(src) && !File.Exists(dst))
                {
                    Directory.CreateDirectory(realDesktop);
                    File.Move(src, dst);
                }
            }
            catch (Exception ex)
            {
                success = false;
                AppLogger.Info($"移入桌面图标 {name} 失败：{ex.Message}");
            }
        }
        return success;
    }

    /// <summary>崩溃恢复：把分组目录中的图标移回真实桌面（幂等：不覆盖已有文件）。</summary>
    public void RestoreIconsToDesktop(string key, IEnumerable<string> userNames, IEnumerable<string> publicNames)
    {
        RestoreSource(key, DesktopSource.User, userNames);
        RestoreSource(key, DesktopSource.Public, publicNames);
    }

    private void RestoreSource(string key, DesktopSource source, IEnumerable<string> names)
    {
        if (!IconSyncMath.IsValidDesktopKey(key) || !IsStoreFolderSafe(key, source))
        {
            return;
        }
        var folder = FolderFor(key, source);
        var realDesktop = RealDesktopFor(source);
        if (!Directory.Exists(folder))
        {
            return;
        }
        foreach (var name in names)
        {
            try
            {
                if (!IconSyncMath.IsSafeIconFileName(name)) continue;
                var stored = Path.Combine(folder, name);
                var target = Path.Combine(realDesktop, name);
                if (File.Exists(stored) && !File.Exists(target))
                {
                    File.Move(stored, target);
                    AppLogger.Info($"崩溃恢复：{name} 已移回桌面");
                }
            }
            catch (Exception ex)
            {
                AppLogger.Info($"崩溃恢复 {name} 失败：{ex.Message}");
            }
        }
    }

    /// <summary>
    /// 两类平滑迁移（幂等、不覆盖已有文件）：
    /// 1) 旧版把用户桌面图标放在 &lt;StoreRoot&gt;\&lt;key&gt; 根目录 -> 移入 User 子目录；
    /// 2) 旧版按 exe 所在盘（如 D:\PerDesktopIcons\DesktopIcons）存放 -> 迁移到与桌面同盘的 StoreRoot。
    /// </summary>
    public void MigrateLegacyStores(IEnumerable<string> knownKeys, string legacyExeDriveStoreRoot)
    {
        // 1) 同 StoreRoot 内根目录 -> User 子目录
        foreach (var key in knownKeys)
        {
            try
            {
                if (!IconSyncMath.IsValidDesktopKey(key) || !IsStoreFolderSafe(key, DesktopSource.User))
                {
                    continue;
                }
                var legacy = Path.Combine(StoreRoot, Sanitize(key));
                if (!Directory.Exists(legacy) || (File.GetAttributes(legacy) & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }
                var userFolder = FolderFor(key, DesktopSource.User);
                Directory.CreateDirectory(userFolder);
                foreach (var file in Directory.GetFiles(legacy))
                {
                    var dst = Path.Combine(userFolder, Path.GetFileName(file));
                    if (!File.Exists(dst))
                    {
                        File.Move(file, dst);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Info($"迁移旧图标目录失败：{ex.Message}");
            }
        }

        // 2) 跨盘旧目录（如 D:\PerDesktopIcons\DesktopIcons）-> 同盘 StoreRoot
        if (string.IsNullOrWhiteSpace(legacyExeDriveStoreRoot) ||
            string.Equals(
                Path.GetFullPath(legacyExeDriveStoreRoot).TrimEnd('\\', '/'),
                Path.GetFullPath(StoreRoot).TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(legacyExeDriveStoreRoot))
        {
            return;
        }

        if (Directory.Exists(legacyExeDriveStoreRoot) &&
            (File.GetAttributes(legacyExeDriveStoreRoot) & FileAttributes.ReparsePoint) != 0)
        {
            AppLogger.Warn($"跳过通过目录链接指向的旧版图标目录：{legacyExeDriveStoreRoot}");
            return;
        }

        var migrated = 0;
        try
        {
            foreach (var keyDir in Directory.GetDirectories(legacyExeDriveStoreRoot))
            {
                var keyName = Path.GetFileName(keyDir);
                if (string.IsNullOrEmpty(keyName) || !IconSyncMath.IsValidDesktopKey(keyName)) continue;
                if ((File.GetAttributes(keyDir) & FileAttributes.ReparsePoint) != 0) continue;
                // 迁移 User / Public 子目录
                foreach (var sub in new[] { "User", "Public" })
                {
                    var oldSub = Path.Combine(keyDir, sub);
                    if (!Directory.Exists(oldSub) || (File.GetAttributes(oldSub) & FileAttributes.ReparsePoint) != 0) continue;
                    var sourceKind = sub == "User" ? DesktopSource.User : DesktopSource.Public;
                    if (!IsStoreFolderSafe(keyName, sourceKind)) continue;
                    var newSub = Path.Combine(StoreRoot, keyName, sub);
                    Directory.CreateDirectory(newSub);
                    foreach (var file in Directory.GetFiles(oldSub))
                    {
                        var dst = Path.Combine(newSub, Path.GetFileName(file));
                        if (!File.Exists(dst))
                        {
                            File.Move(file, dst);
                            migrated++;
                        }
                    }
                }
                // 兼容极早期直接在 keyDir 根目录的文件
                if (!IsStoreFolderSafe(keyName, DesktopSource.User)) continue;
                var targetUser = Path.Combine(StoreRoot, keyName, "User");
                foreach (var file in Directory.GetFiles(keyDir))
                {
                    Directory.CreateDirectory(targetUser);
                    var dst = Path.Combine(targetUser, Path.GetFileName(file));
                    if (!File.Exists(dst))
                    {
                        File.Move(file, dst);
                        migrated++;
                    }
                }
            }
            if (migrated > 0)
            {
                AppLogger.Info($"已平滑迁移 {migrated} 个跨盘旧分组图标至同盘目录：{StoreRoot}");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"迁移跨盘旧分组目录时出现异常（未覆盖已有文件）：{ex.Message}");
        }
    }

    public string ResolveSourcePath(string name, DesktopSource source, string preferredKey, IEnumerable<string> allKeys)
    {
        if (!IconSyncMath.IsSafeIconFileName(name))
        {
            return string.Empty;
        }
        var onDesktop = Path.Combine(RealDesktopFor(source), name);
        if (File.Exists(onDesktop))
        {
            return onDesktop;
        }
        // 过滤非法 key（历史上曾被写入 "unknown" 等哨兵值）：FolderFor 会对非法 key 抛异常，
        // 不能让一条受污染的配置把整个图标列表查询打断。
        var keys = new[] { preferredKey }.Concat(allKeys)
            .Where(IconSyncMath.IsValidDesktopKey)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var key in keys)
        {
            if (!IsStoreFolderSafe(key, source)) continue;
            var stored = Path.Combine(FolderFor(key, source), name);
            if (File.Exists(stored))
            {
                return stored;
            }
        }
        return string.Empty;
    }

    public static void CreateShortcut(string shortcutPath, string targetPath)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("无法创建 WScript.Shell 实例。");
        object? shellObj = null;
        object? shortcutObj = null;
        try
        {
            shellObj = Activator.CreateInstance(shellType)!;
            dynamic shell = shellObj;
            shortcutObj = shell.CreateShortcut(shortcutPath);
            dynamic shortcut = shortcutObj;
            shortcut.TargetPath = targetPath;
            shortcut.WorkingDirectory = Path.GetDirectoryName(targetPath) ?? string.Empty;
            shortcut.IconLocation = $"{targetPath},0";
            shortcut.Save();
        }
        finally
        {
            if (shortcutObj is not null && Marshal.IsComObject(shortcutObj))
            {
                Marshal.FinalReleaseComObject(shortcutObj);
            }
            if (shellObj is not null && Marshal.IsComObject(shellObj))
            {
                Marshal.FinalReleaseComObject(shellObj);
            }
        }
    }
}
