using System.Security.Cryptography;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

internal enum IconDesktopResult { Completed, AlreadyPresent, Conflict, DesktopChanged, Failed }

/// <summary>跨桌面整理同名文件前，检查所有副本。无法确认内容一致时，保留原文件。</summary>
public static class IconCopyGuard
{
    /// <summary>当前桌面也可能出现在分组清单中，同一文件只检查一次。</summary>
    public static string[] ExistingCopies(IEnumerable<string> candidates) =>
        candidates.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>只允许恢复到空目标，或目标内容已与备份一致的路径。</summary>
    public static bool CanRestoreWithoutOverwrite(string sourcePath, string targetPath)
    {
        if (!File.Exists(sourcePath) || Directory.Exists(targetPath)) return false;
        return !File.Exists(targetPath) || HaveSameContent(new[] { sourcePath, targetPath });
    }

    /// <summary>恢复备份时永不覆盖不同内容，允许安全重试已完成的恢复。</summary>
    public static bool RestoreFileWithoutOverwrite(string sourcePath, string targetPath)
    {
        if (!CanRestoreWithoutOverwrite(sourcePath, targetPath)) return false;
        if (File.Exists(targetPath)) return true;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            File.Copy(sourcePath, targetPath, overwrite: false);
            return true;
        }
        catch (IOException) when (File.Exists(targetPath))
        {
            return HaveSameContent(new[] { sourcePath, targetPath });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                   or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }

    internal static IconDesktopResult AddCopy(IReadOnlyList<string> paths, string targetPath, Func<bool> targetStillValid)
    {
        if (File.Exists(targetPath)) return IconDesktopResult.AlreadyPresent;
        if (paths.Count == 0) return IconDesktopResult.Failed;
        if (!HaveSameContent(paths)) return IconDesktopResult.Conflict;
        if (!targetStillValid()) return IconDesktopResult.DesktopChanged;
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        File.Copy(paths[0], targetPath, overwrite: false);
        return IconDesktopResult.Completed;
    }

    /// <summary>永不覆盖。复制完成后再次核对目标，失去目标时保留所有原文件。</summary>
    internal static IconDesktopResult KeepOnly(IReadOnlyList<string> paths, string targetPath, Func<bool> targetStillValid)
    {
        if (paths.Count == 0) return IconDesktopResult.Failed;
        var plan = IconSyncMath.ComputeMovePlan(paths, targetPath);
        if (!targetStillValid()) return IconDesktopResult.DesktopChanged;
        if (plan.NeedsCopy)
        {
            if (!HaveSameContent(paths)) return IconDesktopResult.Conflict;
            Directory.CreateDirectory(Path.GetDirectoryName(plan.TargetPath)!);
            File.Copy(plan.SourcePath, plan.TargetPath, overwrite: false);
        }

        // 复制期间原件仍可能被编辑。删除之前重新比对，核对和删除之间不允许写入。
        var originals = new List<FileStream>();
        try
        {
            using var destination = File.Open(plan.TargetPath, FileMode.Open, FileAccess.Read, FileShare.None);
            foreach (var path in plan.PathsToDelete)
            {
                // 从只读源文件复制出的副本会继承只读属性，直接删除会失败。
                // 此处已确认目标与所有原件内容一致且桌面仍有效，删除前清除只读属性即可安全完成整理。
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                }
                originals.Add(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Delete));
            }
            if (!SameContents(destination, originals)) return IconDesktopResult.Conflict;
            if (!targetStillValid()) return IconDesktopResult.DesktopChanged;
            foreach (var original in originals) File.Delete(original.Name);
            return IconDesktopResult.Completed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return IconDesktopResult.Failed;
        }
        finally
        {
            foreach (var original in originals) original.Dispose();
        }
    }

    private static bool SameContents(FileStream first, IEnumerable<FileStream> copies)
    {
        byte[]? expected = null;
        foreach (var copy in copies)
        {
            if (copy.Length != first.Length) return false;
            expected ??= SHA256.HashData(first);
            if (!expected.SequenceEqual(SHA256.HashData(copy))) return false;
        }
        return true;
    }

    /// <param name="paths">已按路径去重的文件列表。</param>
    public static bool HaveSameContent(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return false;

        try
        {
            // 单个文件也要确认能打开，避免把已被占用的文件当成可操作的副本。
            using var first = File.Open(paths[0], FileMode.Open, FileAccess.Read, FileShare.None);
            IEnumerable<FileStream> ReadCopies()
            {
                for (var i = 1; i < paths.Count; i++)
                {
                    using var copy = File.Open(paths[i], FileMode.Open, FileAccess.Read, FileShare.None);
                    yield return copy;
                }
            }
            return SameContents(first, ReadCopies());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                   or NotSupportedException or CryptographicException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
