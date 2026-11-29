using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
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
        File.WriteAllText(ScriptPath, script);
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

call :log ==== 开始更新 %DATE% %TIME% ====

set /a WAITCOUNT=0
:waitloop
tasklist /FI ""PID eq %PID%"" 2>NUL | find /I ""%PID%"" >NUL
if errorlevel 1 goto procexit
set /a WAITCOUNT+=1
if %WAITCOUNT% GEQ 60 (
  call :log 超时：主程序 60 秒未退出，放弃更新（未改动程序）
  goto fail
)
timeout /t 1 /nobreak >NUL
goto waitloop
:procexit
call :log 主程序已退出，开始替换

if not exist ""%STAGING%\%EXE%"" (
  call :log 错误：staging 缺少 %EXE%，终止
  goto fail
)

set ""BACKUP=%BACKUPROOT%\%DATE:~0,4%%DATE:~5,2%%DATE:~8,2%-%TIME:~0,2%%TIME:~3,2%%TIME:~6,2%""
set ""BACKUP=%BACKUP: =0%""
if not exist ""%APPDIR%"" (
  call :log 错误：程序目录不存在 %APPDIR%，终止
  goto fail
)

rem 先备份整个程序目录（robocopy /E 复制，含子目录）
robocopy ""%APPDIR%"" ""%BACKUP%"" /E /NFL /NDL /NJH /NJS /NP >NUL
if errorlevel 8 (
  call :log 错误：备份失败，终止（不改动原程序）
  goto fail
)
call :log 已备份到 %BACKUP%

rem 用新版覆盖程序目录（/IS 覆盖同名，/IT 覆盖不同时间戳）
robocopy ""%STAGING%"" ""%APPDIR%"" /E /IS /IT /NFL /NDL /NJH /NJS /NP >NUL
if errorlevel 8 (
  call :log 错误：覆盖失败，尝试回滚
  goto rollback
)
if not exist ""%APPDIR%\%EXE%"" (
  call :log 错误：覆盖后 exe 不存在，尝试回滚
  goto rollback
)
call :log 覆盖完成，重新启动

start """" ""%APPDIR%\%EXE%""
call :log 更新完成
endlocal
exit /b 0

:rollback
call :log 执行回滚：从备份恢复
robocopy ""%BACKUP%"" ""%APPDIR%"" /E /IS /IT /NFL /NDL /NJH /NJS /NP >NUL
start """" ""%APPDIR%\%EXE%""
call :log 已回滚并重启
endlocal
exit /b 1

:fail
call :log 更新失败，未改动程序
endlocal
exit /b 1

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
