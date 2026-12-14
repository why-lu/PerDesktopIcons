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
            if (!TryGetIconPath(key, name, source, false, out var src) || !TryGetIconPath(key, name, source, true, out var dst)) continue;
            try
            {
                if (File.Exists(src))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    File.Move(src, dst, overwrite: true);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Info($"移出桌面图标 {name} 失败：{ex.Message}");
                onLocked(name);
            }
        }
    }

    /// <summary>把指定桌面的图标从分组目录移回真实桌面（不覆盖已有文件）。</summary>
    public bool MoveIn(string key, IEnumerable<(string Name, DesktopSource Source)> icons)
    {
        var success = true;
        foreach (var (name, source) in icons)
        {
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
                var legacy = Path.Combine(StoreRoot, Sanitize(key));
                var userFolder = FolderFor(key, DesktopSource.User);
                if (!Directory.Exists(legacy))
                {
                    continue;
                }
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

        var migrated = 0;
        try
        {
            foreach (var keyDir in Directory.GetDirectories(legacyExeDriveStoreRoot))
            {
                var keyName = Path.GetFileName(keyDir);
                if (string.IsNullOrEmpty(keyName))
                {
                    continue;
                }
                // 迁移 User / Public 子目录
                foreach (var sub in new[] { "User", "Public" })
                {
                    var oldSub = Path.Combine(keyDir, sub);
                    if (!Directory.Exists(oldSub)) continue;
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
        var onDesktop = Path.Combine(RealDesktopFor(source), name);
        if (File.Exists(onDesktop))
        {
            return onDesktop;
        }
        var keys = new[] { preferredKey }.Concat(allKeys).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var key in keys)
        {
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
