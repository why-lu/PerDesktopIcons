using System.Text;

namespace PerDesktopIcons.Services;

/// <summary>
/// 原子写文件与损坏备份工具：先写同目录临时文件、刷盘后再原子替换目标文件，
/// 防止写到一半断电或进程崩溃把 config.json / session.json / undo.json 截断为 0 字节。
/// </summary>
public static class AtomicFileStore
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static void WriteAllTextAtomic(string path, string content, Encoding? encoding = null)
    {
        // 高权限进程写文件前拒绝目标路径（自身或任何上级目录）被目录联接/符号链接重定向，
        // 避免配置、会话、撤销记录或更新脚本被写到目录外。
        if (!IconFileMover.IsPathChainFreeOfLinks(path))
        {
            throw new InvalidOperationException("目标路径含目录链接，已拒绝写入：" + path);
        }
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";
        var enc = encoding ?? Utf8NoBom;
        try
        {
            var bytes = enc.GetBytes(content);
            using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            // 杀毒/索引器可能短暂占用目标文件（未共享删除权限），导致原子替换失败；
            // 短暂重试几次，避免一次瞬时占用就让整次配置/会话保存静默丢失。
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(tmpPath, path, overwrite: true);
                    break;
                }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 4)
                {
                    Thread.Sleep(20 * (attempt + 1));
                }
            }
        }
        catch
        {
            try
            {
                if (File.Exists(tmpPath))
                {
                    File.Delete(tmpPath);
                }
            }
            catch
            {
                // 清理临时文件失败不影响外层异常处理
            }
            throw;
        }
    }

    /// <summary>
    /// 反序列化失败时把原文件保留一份带时间戳的 .corrupt 备份，避免后续 Save 直接覆盖用户数据。
    /// 返回备份文件路径（未备份返回 null）。
    /// </summary>
    public static string? BackupCorruptFile(string path)
    {
        try
        {
            if (!IconFileMover.IsPathChainFreeOfLinks(path))
            {
                return null;
            }
            if (!File.Exists(path))
            {
                return null;
            }
            var backup = $"{path}.corrupt.{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
            File.Copy(path, backup, overwrite: true);
            return backup;
        }
        catch
        {
            return null;
        }
    }
}
