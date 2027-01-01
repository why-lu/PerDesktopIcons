namespace PerDesktopIcons.Models;

/// <summary>GitHub Releases 上查到的一个可更新版本信息。</summary>
public sealed record UpdateInfo(
    string Version,              // 规范化版本号，如 "2.0.2"（去掉 tag 的 v 前缀）
    string Tag,                  // 原始 tag，如 "v2.0.2"
    string DownloadUrl,          // zip 资产的直链
    string ReleasePageUrl,       // release 页面，供手动打开
    string Body,                 // release 说明
    string? Sha256Url = null);   // SHA-256 校验文件直链，安装更新时必需

/// <summary>版本比较、校验和解析与更新脚本生成等纯逻辑，便于单测；不依赖网络与 WinUI。</summary>
public static class UpdateMath
{
    internal static bool Overlaps(string left, string right)
    {
        var a = Path.GetFullPath(left).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var b = Path.GetFullPath(right).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return a.StartsWith(b, StringComparison.OrdinalIgnoreCase) ||
               b.StartsWith(a, StringComparison.OrdinalIgnoreCase);
    }

    internal static void EnsureSeparate(string appDir, params string[] workDirs)
    {
        if (!Path.IsPathFullyQualified(appDir) || appDir.Contains('%') ||
            workDirs.Any(dir => !Path.IsPathFullyQualified(dir) || dir.Contains('%') || Overlaps(appDir, dir)))
            throw new InvalidOperationException("安装目录与更新目录必须独立，请使用安装包手动升级。");
    }

    /// <summary>去掉 tag 的 v/V 前缀，得到可比较的版本字符串。</summary>
    public static string NormalizeVersion(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return string.Empty;
        }
        var t = tag.Trim();
        return t.StartsWith('v') || t.StartsWith('V') ? t[1..] : t;
    }

    /// <summary>
    /// 从 GitHub `/releases/latest` 的 302 Location 头中解析最新 Tag（如 `.../releases/tag/v2.2.1` -> `"v2.2.1"`）。
    /// 不依赖受 60 次/小时 IP 限流的 `api.github.com`。
    /// </summary>
    public static string? ParseTagFromReleaseRedirectUrl(string? location)
    {
        if (string.IsNullOrWhiteSpace(location))
        {
            return null;
        }
        var clean = location.Trim();
        // 绝对地址只接受 GitHub 官方域名的 HTTPS 默认端口链接（GitHub 也可能返回 "/owner/repo/releases/tag/vX" 相对地址）：
        // 防止被代理/劫持的重定向把任意主机的路径当成版本号来源。
        if (Uri.TryCreate(clean, UriKind.Absolute, out var locationUri))
        {
            if (!string.Equals(locationUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(locationUri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                !locationUri.IsDefaultPort ||
                !string.IsNullOrEmpty(locationUri.UserInfo))
            {
                return null;
            }
        }
        var queryIdx = clean.IndexOfAny(new[] { '?', '#' });
        if (queryIdx >= 0)
        {
            clean = clean[..queryIdx];
        }
        clean = clean.TrimEnd('/');
        const string marker = "/releases/tag/";
        var idx = clean.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return null;
        }
        var tag = clean[(idx + marker.Length)..].Trim();
        if (string.IsNullOrEmpty(tag) || tag.Contains('/') || tag.Contains('\\'))
        {
            return null;
        }
        var decoded = Uri.UnescapeDataString(tag);
        // 百分号编码可能把 %2F / %5C 解码回路径分隔符或控制字符：解码后再次校验，避免拼出越界或异常资产地址
        if (string.IsNullOrEmpty(decoded) ||
            decoded.Contains('/') || decoded.Contains('\\') ||
            decoded.Any(char.IsControl))
        {
            return null;
        }
        return decoded;
    }

    /// <summary>拼接 GitHub Release 资产直链。</summary>
    public static string BuildReleaseAssetUrl(string repo, string tag, string assetName) =>
        $"https://github.com/{repo.Trim('/')}/releases/download/{Uri.EscapeDataString(tag.Trim())}/{Uri.EscapeDataString(assetName.Trim())}";

    /// <summary>
    /// 校验更新资产下载地址：必须是 HTTPS、主机为 github.com、使用默认端口且路径位于指定仓库的
    /// releases/download 下，避免被篡改的接口响应或配置把下载/校验请求引向第三方地址。
    /// </summary>
    public static bool IsTrustedReleaseAssetUrl(string? url, string repo)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(repo))
        {
            return false;
        }
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.IsDefaultPort ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }
        var prefix = "/" + repo.Trim('/') + "/releases/download/";
        return uri.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// latest 是否严格新于 current。任一侧不是合法版本号时返回 false（不因异常数据误报更新）。
    /// </summary>
    public static bool IsNewer(string latest, string current)
    {
        if (!Version.TryParse(NormalizeVersion(latest), out var l) ||
            !Version.TryParse(NormalizeVersion(current), out var c))
        {
            return false;
        }
        return l > c;
    }

    /// <summary>
    /// 从 SHA256SUMS.txt 或单文件 .sha256 文本中解析目标资产的 64 位十六进制 SHA-256。
    /// 支持 "&lt;hex&gt;  filename"、"&lt;hex&gt; *filename" 以及仅含单个 "&lt;hex&gt;" 的格式。
    /// </summary>
    public static string? ParseSha256(string content, string assetName)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        string? singleHashFallback = null;
        string? matchedHash = null;
        var multipleHashOnlyLines = false;
        var lines = content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            // 部分 Windows 工具生成带 BOM 的文本：先去掉 BOM 再校验十六进制，避免合法校验文件解析失败。
            var line = rawLine.Trim().TrimStart('\uFEFF');
            if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
            {
                continue;
            }
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || !IsHex64(parts[0]))
            {
                continue;
            }
            if (parts.Length == 1)
            {
                // 只有哈希的清单文件：允许前后带注释/空行；若出现多个不同的裸哈希则无法判定归属
                if (singleHashFallback is null)
                {
                    singleHashFallback = parts[0].ToLowerInvariant();
                }
                else if (!string.Equals(singleHashFallback, parts[0], StringComparison.OrdinalIgnoreCase))
                {
                    multipleHashOnlyLines = true;
                }
                continue;
            }
            var filePart = parts[1].TrimStart('*');
            var fileName = Path.GetFileName(filePart);
            if (string.Equals(fileName, assetName, StringComparison.OrdinalIgnoreCase))
            {
                var normalized = parts[0].ToLowerInvariant();
                if (matchedHash is not null && !string.Equals(matchedHash, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    // 同一资产出现两条不同的校验值：校验文件被拼接或篡改，拒绝而不是取第一条。
                    return null;
                }
                matchedHash = normalized;
            }
        }
        if (matchedHash is not null)
        {
            return matchedHash;
        }
        return multipleHashOnlyLines ? null : singleHashFallback;
    }

    public static bool VerifySha256(string actualHex, string expectedHex) =>
        IsHex64(actualHex) &&
        IsHex64(expectedHex) &&
        string.Equals(actualHex.Trim(), expectedHex.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 解析下载响应并决定是否续传：206 且 Content-Range 起点等于本地已有字节数时从该偏移追加；
    /// 200 表示服务器忽略 Range，需要从头写入（截断已有文件）。StartOffset 为 -1 表示 206 范围与本地不匹配，
    /// 响应体不可复用。返回的 TotalLength 未知时为 -1。
    /// </summary>
    public static (long StartOffset, bool Append, long TotalLength) ResolveDownloadResponse(
        long existingBytes,
        int statusCode,
        long? contentRangeFrom,
        long? contentRangeLength,
        long? contentLength)
    {
        if (statusCode == 206)
        {
            if (existingBytes <= 0 || !contentRangeFrom.HasValue || contentRangeFrom.Value != existingBytes)
            {
                return (-1, false, contentRangeLength ?? -1);
            }
            var total = contentRangeLength
                        ?? (contentLength.HasValue ? existingBytes + contentLength.Value : -1);
            return (existingBytes, true, total >= 0 ? total : -1);
        }
        return (0, false, contentLength ?? -1);
    }

    private static bool IsHex64(string value)
    {
        var s = value.Trim();
        if (s.Length != 64)
        {
            return false;
        }
        foreach (var c in s)
        {
            var isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!isHex)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// 构造 .cmd 更新脚本。由 C# 传入固定格式的时间戳目录（不依赖区域相关的 %DATE%/%TIME% 切片），
    /// 替换成功重启后自动清理临时下载、解压和本次备份目录，避免每次 120MB 更新持续占用磁盘。
    /// 注意：脚本只保留纯 ASCII 的 cmd 命令，不调用隐藏窗口的编码脚本解释器——
    /// 该写法会被火绒启发式判定为 HEUR:Trojan/Veil.a 并隔离脚本，导致更新直接失败；
    /// 更新重启提示改由主程序退出前用系统原生 MessageBox 展示。
    /// </summary>
    public static string BuildUpdateScript(
        string appDir,
        string stagingDir,
        string downloadDir,
        string backupDir,
        string logPath,
        string exeName,
        int pid)
    {
        EnsureSeparate(appDir, stagingDir, downloadDir, backupDir, Path.GetDirectoryName(logPath)!);
        var cleanAppDir = appDir.TrimEnd('\\', '/');
        var cleanStaging = stagingDir.TrimEnd('\\', '/');
        var cleanDownload = downloadDir.TrimEnd('\\', '/');
        var cleanBackup = backupDir.TrimEnd('\\', '/');

        return $@"@echo off
chcp 65001 >NUL
setlocal DisableDelayedExpansion
set ""APPDIR={cleanAppDir}""
set ""STAGING={cleanStaging}""
set ""DOWNLOAD={cleanDownload}""
set ""BACKUP={cleanBackup}""
set ""PID={pid}""
set ""LOG={logPath}""
set ""EXE={exeName}""

call :log ""==== Update start (PID=%PID%) ====""

set /a WAITCOUNT=0
:waitloop
tasklist /FI ""PID eq %PID%"" 2>NUL | find /I ""%PID%"" >NUL
if errorlevel 1 goto procexit
set /a WAITCOUNT+=1
if %WAITCOUNT% GEQ 60 (
  call :log ""Timeout: main process did not exit in 60s, abort (no changes made)""
  goto fail
)
timeout /t 1 /nobreak >NUL
goto waitloop
:procexit
call :log ""Main process exited, starting replace""

if not exist ""%STAGING%\%EXE%"" (
  call :log ""Error: staging missing executable, abort""
  goto fail
)

if not exist ""%APPDIR%"" (
  call :log ""Error: app directory not found, abort""
  goto fail
)

rem Exclude legacy update artifacts and user data when installed in the data root.
robocopy ""%APPDIR%"" ""%BACKUP%"" /E /XJ /R:1 /W:1 /NFL /NDL /NJH /NJS /NP /XD ""%APPDIR%\Update"" ""%APPDIR%\Backups"" ""%APPDIR%\DesktopIcons"" ""%APPDIR%\Undo"" ""%APPDIR%\Wallpapers"" >>""%LOG%"" 2>&1
if errorlevel 8 (
  call :log ""Error: backup failed, abort (app unchanged)""
  goto fail
)
call :log ""Backup completed""

rem Overwrite app dir with new version (/IS same name, /IT different timestamp)
robocopy ""%STAGING%"" ""%APPDIR%"" /E /XJ /R:1 /W:1 /IS /IT /NFL /NDL /NJH /NJS /NP >>""%LOG%"" 2>&1
if errorlevel 8 (
  call :log ""Error: overwrite failed, trying rollback""
  goto rollback
)
if not exist ""%APPDIR%\%EXE%"" (
  call :log ""Error: exe missing after overwrite, trying rollback""
  goto rollback
)
call :log ""Overwrite done, restarting""

rem Relaunch via explorer.exe (shell) so UAC elevation behaves cleanly.
explorer.exe ""%APPDIR%\%EXE%"" >NUL 2>&1

rem Clean up backup, staging, and download folders on success to reclaim disk space.
if exist ""%BACKUP%"" rmdir /s /q ""%BACKUP%"" >NUL 2>&1
if exist ""%STAGING%"" rmdir /s /q ""%STAGING%"" >NUL 2>&1
if exist ""%DOWNLOAD%"" rmdir /s /q ""%DOWNLOAD%"" >NUL 2>&1
call :log ""Update complete and temporary artifacts cleaned""
endlocal
exit

:rollback
call :log ""Rolling back from backup""
robocopy ""%BACKUP%"" ""%APPDIR%"" /E /XJ /R:1 /W:1 /IS /IT /NFL /NDL /NJH /NJS /NP >>""%LOG%"" 2>&1
if errorlevel 8 (
  call :log ""Error: rollback failed, backup retained""
  exit /b 1
)
explorer.exe ""%APPDIR%\%EXE%"" >NUL 2>&1
call :log ""Rolled back and restarted""
endlocal
exit

:fail
call :log ""Update failed, app unchanged""
endlocal
exit

:log
>>""%LOG%"" echo %~1
exit /b 0
";
    }
}
