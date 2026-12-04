using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// 检查 GitHub Releases 更新，并把 zip 下载、可选 SHA-256 校验后解压成待安装目录；
/// 真正的替换由生成的 .cmd 脚本在程序退出后执行（替换正在运行的 exe 必须靠外部进程）。
/// </summary>
public sealed class UpdateService : IDisposable
{
    private const string Repo = "why-lu/PerDesktopIcons";
    private const string LatestApi = $"https://api.github.com/repos/{Repo}/releases/latest";
    private const string AssetName = "PerDesktopIcons-Win11-x64.zip";
    private const string ChecksumAssetName = "SHA256SUMS.txt";
    private const string AltChecksumAssetName = AssetName + ".sha256";
    private const string ExeName = "PerDesktopIcons.exe";

    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);
    private const int MaxDownloadAttempts = 3;

    private static readonly string UpdateRoot = AppPaths.Update;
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
        AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public UpdateService()
    {
        // 用 InfiniteTimeSpan + 每次请求独立的 CancellationTokenSource，
        // 避免元数据短超时（15s）误杀 121MB 自包含包的长下载（10min）。
        _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.Add("User-Agent", "PerDesktopIcons-UpdateChecker");
        _http.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
    }

    /// <summary>查询最新版本；任何网络/格式错误都返回 null，由调用方静默处理。</summary>
    public async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(MetadataTimeout);
        try
        {
            using var resp = await _http.GetAsync(LatestApi, timeoutCts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                AppLogger.Info($"检查更新失败：HTTP {(int)resp.StatusCode}");
                return null;
            }
            var json = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var tag = root.GetProperty("tag_name").GetString() ?? string.Empty;
            var page = root.TryGetProperty("html_url", out var p) ? p.GetString() ?? string.Empty : string.Empty;
            var body = root.TryGetProperty("body", out var b) ? b.GetString() ?? string.Empty : string.Empty;

            string url = string.Empty;
            string? sha256Url = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    if (!a.TryGetProperty("name", out var n) ||
                        !a.TryGetProperty("browser_download_url", out var u))
                    {
                        continue;
                    }
                    var name = n.GetString() ?? string.Empty;
                    var download = u.GetString() ?? string.Empty;
                    if (string.Equals(name, AssetName, StringComparison.OrdinalIgnoreCase))
                    {
                        url = download;
                    }
                    else if (string.Equals(name, ChecksumAssetName, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(name, AltChecksumAssetName, StringComparison.OrdinalIgnoreCase))
                    {
                        sha256Url ??= download;
                    }
                }
            }
            if (string.IsNullOrEmpty(url))
            {
                AppLogger.Info("检查更新：最新 release 没有找到 zip 资产");
                return null;
            }
            return new UpdateInfo(UpdateMath.NormalizeVersion(tag), tag, url, page, body, sha256Url);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"检查更新失败：{ex.Message}");
            return null;
        }
    }

    /// <summary>下载 zip（带重试与可选 SHA-256 校验）并解压到 staging 目录，返回是否准备好可安装的更新。</summary>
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
            var downloaded = await DownloadWithRetryAsync(info.DownloadUrl, zipPath, progress, ct);
            if (!downloaded)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(info.Sha256Url))
            {
                var verified = await VerifyDownloadedZipAsync(zipPath, info.Sha256Url, ct);
                if (!verified)
                {
                    AppLogger.Error("更新包 SHA-256 校验失败，已放弃安装");
                    return false;
                }
            }
            else
            {
                AppLogger.Warn("当前 Release 未附带 SHA-256 校验文件，跳过完整性校验");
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
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"下载更新失败：{ex.Message}");
            return false;
        }
    }

    private async Task<bool> DownloadWithRetryAsync(string url, string destPath, IProgress<int>? progress, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= MaxDownloadAttempts; attempt++)
        {
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attemptCts.CancelAfter(DownloadTimeout);
            try
            {
                progress?.Report(0);
                using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, attemptCts.Token);
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? 0;
                await using var src = await resp.Content.ReadAsStreamAsync(attemptCts.Token);
                await using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                long read = 0;
                int n;
                while ((n = await src.ReadAsync(buffer, attemptCts.Token)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, n), attemptCts.Token);
                    read += n;
                    if (total > 0)
                    {
                        progress?.Report((int)(read * 100 / total));
                    }
                }
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"下载更新包第 {attempt}/{MaxDownloadAttempts} 次失败：{ex.Message}");
                if (attempt == MaxDownloadAttempts)
                {
                    return false;
                }
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct);
            }
        }
        return false;
    }

    private async Task<bool> VerifyDownloadedZipAsync(string zipPath, string sha256Url, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(MetadataTimeout);
        using var resp = await _http.GetAsync(sha256Url, timeoutCts.Token);
        if (!resp.IsSuccessStatusCode)
        {
            AppLogger.Error($"拉取 SHA-256 校验文件失败：HTTP {(int)resp.StatusCode}");
            return false;
        }
        var checksumText = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
        var expected = UpdateMath.ParseSha256(checksumText, AssetName);
        if (string.IsNullOrEmpty(expected))
        {
            AppLogger.Error("无法从校验文件中解析目标资产的 SHA-256");
            return false;
        }
        await using var fs = File.OpenRead(zipPath);
        var hash = await SHA256.HashDataAsync(fs, ct);
        var actual = Convert.ToHexString(hash).ToLowerInvariant();
        if (!UpdateMath.VerifySha256(actual, expected))
        {
            AppLogger.Error($"SHA-256 不匹配：expected={expected}, actual={actual}");
            return false;
        }
        AppLogger.Info($"更新包 SHA-256 校验通过：{actual[..12]}...");
        return true;
    }

    /// <summary>
    /// 生成更新脚本并启动它，然后由调用方退出程序。
    /// 脚本流程：等进程退出 -> 备份当前目录 -> 用 staging 覆盖 -> 成功删备份与临时目录、失败回滚 -> 重启程序。
    /// </summary>
    public void LaunchUpdater()
    {
        var appDir = AppDirectory;
        if (string.IsNullOrEmpty(appDir) || !File.Exists(Path.Combine(StagingDir, ExeName)))
        {
            throw new InvalidOperationException("更新尚未准备好，无法启动安装。");
        }
        var pid = Process.GetCurrentProcess().Id;
        var backupDir = Path.Combine(UpdateRoot, "backup", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        var script = UpdateMath.BuildUpdateScript(
            appDir, StagingDir, DownloadDir, backupDir, LogPath, ExeName, pid);
        // 脚本内容全为 ASCII：CMD 用系统代码页解析，显式指定 UTF-8 无 BOM + CRLF 换行。
        script = script.Replace("\r\n", "\n").Replace("\n", "\r\n");
        AtomicFileStore.WriteAllTextAtomic(ScriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        AppLogger.Info($"启动更新脚本，PID={pid}，程序目录={appDir}");

        var psi = new ProcessStartInfo("cmd.exe", $"/c start \"\" \"{ScriptPath}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = UpdateRoot,
        };
        Process.Start(psi);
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
