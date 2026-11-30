using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// 检查 GitHub Releases 更新，并把 zip 下载、解压成待安装目录；
/// 真正的替换由生成的 .cmd 脚本在程序退出后执行（替换正在运行的 exe 必须靠外部进程）。
/// 所有下载/暂存都在 D:\PerDesktopIcons\Update，不占 C 盘。
/// </summary>
public sealed class UpdateService : IDisposable
{
    private const string Repo = "why-lu/PerDesktopIcons";
    private const string LatestApi = $"https://api.github.com/repos/{Repo}/releases/latest";
    private const string AssetName = "PerDesktopIcons-Win11-x64.zip";
    private const string ExeName = "PerDesktopIcons.exe";

    private static readonly string UpdateRoot = @"D:\PerDesktopIcons\Update";
    private static readonly string DownloadDir = Path.Combine(UpdateRoot, "download");
    private static readonly string StagingDir = Path.Combine(UpdateRoot, "staging");
    private static readonly string ScriptPath = Path.Combine(UpdateRoot, "apply_update.cmd");
    private static readonly string LogPath = Path.Combine(UpdateRoot, "update.log");

    private readonly HttpClient _http;
    private bool _disposed;

    /// <summary>当前程序版本，来自 csproj 的 &lt;Version&gt;。</summary>
    public static string CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v is null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    /// <summary>程序安装目录（exe 所在目录），更新脚本会替换这里的文件。</summary>
    public static string AppDirectory =>
        Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? string.Empty;

    public UpdateService()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.Add("User-Agent", "PerDesktopIcons-UpdateChecker");
        _http.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
    }

    /// <summary>查询最新版本；任何网络/格式错误都返回 null，由调用方静默处理。</summary>
    public async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync(LatestApi, ct);
            if (!resp.IsSuccessStatusCode)
            {
                AppLogger.Info($"检查更新失败：HTTP {(int)resp.StatusCode}");
                return null;
            }
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var tag = root.GetProperty("tag_name").GetString() ?? string.Empty;
            var page = root.TryGetProperty("html_url", out var p) ? p.GetString() ?? string.Empty : string.Empty;
            var body = root.TryGetProperty("body", out var b) ? b.GetString() ?? string.Empty : string.Empty;

            string url = string.Empty;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    if (a.TryGetProperty("name", out var n) &&
                        string.Equals(n.GetString(), AssetName, StringComparison.OrdinalIgnoreCase) &&
                        a.TryGetProperty("browser_download_url", out var u))
                    {
                        url = u.GetString() ?? string.Empty;
                        break;
                    }
                }
            }
            if (string.IsNullOrEmpty(url))
            {
                AppLogger.Info("检查更新：最新 release 没有找到 zip 资产");
                return null;
            }
            return new UpdateInfo(UpdateMath.NormalizeVersion(tag), tag, url, page, body);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"检查更新失败：{ex.Message}");
            return null;
        }
    }

    /// <summary>下载 zip 并解压到 staging 目录，返回是否准备好可安装的更新。</summary>
    public async Task<bool> PrepareAsync(UpdateInfo info, IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(DownloadDir);
            if (Directory.Exists(StagingDir))
            {
                Directory.Delete(StagingDir, true);
            }
            Directory.CreateDirectory(StagingDir);

            var zipPath = Path.Combine(DownloadDir, AssetName);
            using (var resp = await _http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? 0;
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                long read = 0;
                int n;
                while ((n = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                    read += n;
                    if (total > 0)
                    {
                        progress?.Report((int)(read * 100 / total));
                    }
                }
            }

            ZipFile.ExtractToDirectory(zipPath, StagingDir, true);
            var exe = Path.Combine(StagingDir, ExeName);
            if (!File.Exists(exe))
            {
                AppLogger.Info("更新包缺少 PerDesktopIcons.exe，放弃安装");
                return false;
            }
            AppLogger.Info($"更新包已解压到 {StagingDir}");
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"下载更新失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 生成更新脚本并启动它，然后由调用方退出程序。
    /// 脚本流程：等进程退出 -> 备份当前目录 -> 用 staging 覆盖 -> 成功删备份、失败回滚 -> 重启程序。
    /// </summary>
    public void LaunchUpdater()
    {
        var appDir = AppDirectory;
        if (string.IsNullOrEmpty(appDir) || !File.Exists(Path.Combine(StagingDir, ExeName)))
        {
            throw new InvalidOperationException("更新尚未准备好，无法启动安装。");
        }
        var pid = Process.GetCurrentProcess().Id;
        var script = BuildScript(appDir, pid);
        // 脚本内容全为 ASCII：CMD 用系统代码页解析，任何非 ASCII 字符都可能被拆成乱码命令。
        // 显式指定 UTF-8 无 BOM + 把换行统一为 CRLF，避免 .NET 默认行为或 LF 换行导致CMD误解析。
        script = script.Replace("\r\n", "\n").Replace("\n", "\r\n");
        File.WriteAllText(ScriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        AppLogger.Info($"启动更新脚本，PID={pid}，程序目录={appDir}");

        var psi = new ProcessStartInfo("cmd.exe", $"/c start \"\" \"{ScriptPath}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = UpdateRoot,
        };
        Process.Start(psi);
    }

    /// <summary>构造 .cmd 更新脚本。用 robocopy 做带备份的替换，失败自动回滚。</summary>
    private static string BuildScript(string appDir, int pid)
    {
        // 备份目录带时间戳，每次更新单独一份，便于回滚
        var backupRoot = Path.Combine(UpdateRoot, "backup");
        return $@"@echo off
setlocal
set ""APPDIR={appDir}""
set ""STAGING={StagingDir}""
set ""BACKUPROOT={backupRoot}""
set ""PID={pid}""
set ""LOG={LogPath}""
set ""EXE={ExeName}""

call :log ""==== Update start %DATE% %TIME% ====""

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
  call :log ""Error: staging missing %EXE%, abort""
  goto fail
)

set ""BACKUP=%BACKUPROOT%\%DATE:~0,4%%DATE:~5,2%%DATE:~8,2%-%TIME:~0,2%%TIME:~3,2%%TIME:~6,2%""
set ""BACKUP=%BACKUP: =0%""
if not exist ""%APPDIR%"" (
  call :log ""Error: app dir not found %APPDIR%, abort""
  goto fail
)

rem Backup whole app dir (robocopy /E copies subdirs too)
robocopy ""%APPDIR%"" ""%BACKUP%"" /E /NFL /NDL /NJH /NJS /NP >NUL
if errorlevel 8 (
  call :log ""Error: backup failed, abort (app unchanged)""
  goto fail
)
call :log ""Backed up to %BACKUP%""

rem Overwrite app dir with new version (/IS same name, /IT different timestamp)
robocopy ""%STAGING%"" ""%APPDIR%"" /E /IS /IT /NFL /NDL /NJH /NJS /NP >NUL
if errorlevel 8 (
  call :log ""Error: overwrite failed, trying rollback""
  goto rollback
)
if not exist ""%APPDIR%\%EXE%"" (
  call :log ""Error: exe missing after overwrite, trying rollback""
  goto rollback
)
call :log ""Overwrite done, restarting""

rem Relaunch via explorer.exe (shell). A plain 'start' on a requireAdministrator
exe can print 'Not enough memory resources' from the elevation path even when
the process does launch; explorer handles elevation cleanly. Redirect output so
no stray error text is left in the console window.
explorer.exe ""%APPDIR%\%EXE%"" >NUL 2>&1
call :log ""Update complete""
endlocal
exit

:rollback
call :log ""Rolling back from backup""
robocopy ""%BACKUP%"" ""%APPDIR%"" /E /IS /IT /NFL /NDL /NJH /NJS /NP >NUL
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

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _http.Dispose();
    }
}
