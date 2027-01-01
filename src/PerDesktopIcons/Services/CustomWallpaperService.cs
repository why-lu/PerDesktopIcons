namespace PerDesktopIcons.Services;

/// <summary>自定义壁纸导入结果：成功复制的目标路径列表与被跳过的源文件数量。</summary>
public sealed record CustomWallpaperImportResult(IReadOnlyList<string> Imported, int Skipped);

/// <summary>
/// 自定义壁纸库：把用户选择的本地图片复制到程序数据目录的 `Wallpapers\Custom`
/// （与 Bing 缓存同级、位于 exe 所在盘），之后可像系统壁纸一样为任意虚拟桌面反复选用。
/// 与图标存储一致，写入/删除前校验目录链不含目录联接等链接，防止高权限进程被重定向到目录外。
/// </summary>
public static class CustomWallpaperService
{
    private static readonly string[] SupportedExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".webp" };
    private const string FilePrefix = "custom_";
    private const int MaxBaseNameLength = 60;
    internal const long MaxImportBytes = 256L * 1024 * 1024;

    public static string DirectoryPath => AppPaths.CustomWallpapers;

    public static bool IsSupportedExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }
        var ext = Path.GetExtension(path);
        foreach (var supported in SupportedExtensions)
        {
            if (ext.Equals(supported, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>列出自定义壁纸库中的图片路径（最新导入的排在最前），跳过链接、目录与不支持的扩展名。</summary>
    public static IReadOnlyList<string> ListWallpaperPaths(string? directory = null)
    {
        var dir = string.IsNullOrWhiteSpace(directory) ? DirectoryPath : directory!;
        try
        {
            if (!Directory.Exists(dir) || !IconFileMover.IsPathChainFreeOfLinks(dir))
            {
                return Array.Empty<string>();
            }
            var result = new List<string>();
            foreach (var file in new DirectoryInfo(dir).EnumerateFiles())
            {
                try
                {
                    if ((file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    {
                        continue;
                    }
                    if (!IsSupportedExtension(file.Name))
                    {
                        continue;
                    }
                    result.Add(file.FullName);
                }
                catch
                {
                    // 单个文件在枚举期间被删除或无权访问时跳过，不影响其余壁纸列出
                }
            }
            return result
                .OrderByDescending(SafeLastWriteUtc)
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            AppLogger.Info($"扫描自定义壁纸失败：{ex.Message}");
            return Array.Empty<string>();
        }
    }

    private static DateTime SafeLastWriteUtc(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch
        {
            return DateTime.MinValue;
        }
    }

    /// <summary>把用户选择的图片复制进自定义壁纸库；无效、过大或复制失败的源文件计入 Skipped。</summary>
    public static CustomWallpaperImportResult ImportFiles(IEnumerable<string>? sourcePaths, string? directory = null)
    {
        var sources = sourcePaths?
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList() ?? new List<string>();
        var imported = new List<string>();
        if (sources.Count == 0)
        {
            return new CustomWallpaperImportResult(imported, 0);
        }

        var dir = Path.GetFullPath(string.IsNullOrWhiteSpace(directory) ? DirectoryPath : directory!);
        try
        {
            if (!IconFileMover.IsPathChainFreeOfLinks(dir))
            {
                AppLogger.Warn("自定义壁纸目录路径链包含链接，拒绝导入");
                return new CustomWallpaperImportResult(imported, sources.Count);
            }
            Directory.CreateDirectory(dir);
            foreach (var source in sources)
            {
                try
                {
                    // 符号链接文件可能指向库外任意文件，拒绝导入/沿用，避免高权限进程被当成读取通道
                    if (!File.Exists(source) || IconFileMover.IsLinkFile(source) || !IsSupportedExtension(source))
                    {
                        continue;
                    }
                    var info = new FileInfo(source);
                    if (info.Length <= 0 || info.Length > MaxImportBytes)
                    {
                        continue;
                    }
                    if (!HasRecognizedImageSignature(source))
                    {
                        continue;
                    }
                    // 拖入/选择的文件本来就来自壁纸库：直接沿用原文件，不重复复制出 custom_custom_* 副本
                    if (IsPathInsideLibrary(source, dir))
                    {
                        imported.Add(Path.GetFullPath(source));
                        continue;
                    }
                    var destination = BuildUniqueDestinationPath(dir, info.Name);
                    File.Copy(source, destination, overwrite: false);
                    imported.Add(destination);
                }
                catch (Exception ex)
                {
                    AppLogger.Info($"导入自定义壁纸失败 {Path.GetFileName(source)}：{ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"导入自定义壁纸异常：{ex.Message}");
        }
        return new CustomWallpaperImportResult(imported, sources.Count - imported.Count);
    }

    /// <summary>
    /// 检查文件头是否为受支持的图片签名（JPEG / PNG / BMP / WebP），
    /// 避免仅改扩展名的文本或损坏文件被复制进壁纸库并“假应用”。
    /// </summary>
    public static bool HasRecognizedImageSignature(string path)
    {
        var header = new byte[12];
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var read = 0;
            while (read < header.Length)
            {
                var n = stream.Read(header, read, header.Length - read);
                if (n <= 0) break;
                read += n;
            }
            if (read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF) return true; // JPEG
            if (read >= 8 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47 &&
                header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A) return true; // PNG
            if (read >= 2 && header[0] == 0x42 && header[1] == 0x4D) return true; // BMP
            if (read >= 12 && header[0] == (byte)'R' && header[1] == (byte)'I' && header[2] == (byte)'F' && header[3] == (byte)'F' &&
                header[8] == (byte)'W' && header[9] == (byte)'E' && header[10] == (byte)'B' && header[11] == (byte)'P') return true; // WebP
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>把库内文件名（custom_xxx.ext）还原为便于阅读的显示名，去掉导入前缀。</summary>
    public static string GetDisplayName(string? pathOrFileName)
    {
        if (string.IsNullOrWhiteSpace(pathOrFileName))
        {
            return "wallpaper";
        }
        var name = Path.GetFileNameWithoutExtension(pathOrFileName);
        if (name.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase))
        {
            var trimmed = name[FilePrefix.Length..];
            if (trimmed.Length > 0)
            {
                name = trimmed;
            }
        }
        return string.IsNullOrEmpty(name) ? "wallpaper" : name;
    }

    /// <summary>生成 `custom_&lt;安全名称&gt;[_N].ext` 形式的唯一目标路径（纯逻辑，便于单元测试）。</summary>
    public static string BuildUniqueDestinationPath(string directory, string originalFileName, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        var safeBase = SanitizeBaseName(Path.GetFileNameWithoutExtension(originalFileName));
        var ext = Path.GetExtension(originalFileName).ToLowerInvariant();
        if (!IsSupportedExtension(originalFileName))
        {
            ext = ".jpg";
        }
        var candidate = Path.Combine(directory, FilePrefix + safeBase + ext);
        var index = 2;
        while (exists(candidate))
        {
            candidate = Path.Combine(directory, $"{FilePrefix}{safeBase}_{index}{ext}");
            index++;
        }
        return candidate;
    }

    /// <summary>清理原始文件名中的非法字符与首尾点/空格；为空时回退 wallpaper。</summary>
    public static string SanitizeBaseName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "wallpaper";
        }
        var invalid = Path.GetInvalidFileNameChars();
        var chars = new char[name.Length];
        var length = 0;
        foreach (var ch in name.Trim())
        {
            var mapped = ch < ' ' || Array.IndexOf(invalid, ch) >= 0 ? '_' : ch;
            chars[length++] = mapped;
        }
        var cleaned = new string(chars, 0, length).Trim('.', ' ');
        if (cleaned.Length > MaxBaseNameLength)
        {
            cleaned = cleaned[..MaxBaseNameLength].TrimEnd('.', ' ');
        }
        return cleaned.Length == 0 ? "wallpaper" : cleaned;
    }

    /// <summary>判断路径是否正好位于自定义壁纸库目录内（不会命中子目录或库外路径）。</summary>
    public static bool IsPathInsideLibrary(string? path, string? directory = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }
        try
        {
            var dir = Path.GetFullPath(string.IsNullOrWhiteSpace(directory) ? DirectoryPath : directory!)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var full = Path.GetFullPath(path!);
            var parent = Path.GetDirectoryName(full);
            return parent is not null &&
                   string.Equals(parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), dir, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
