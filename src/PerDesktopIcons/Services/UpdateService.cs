using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PerDesktopIcons.Models;
using PerDesktopIcons.Native;

namespace PerDesktopIcons.Services;

/// <summary>
/// 检查 GitHub Releases 更新，并在强制 SHA-256 校验后把 zip 解压到待安装目录；
/// 真正的替换由生成的 .cmd 脚本在程序退出后执行（替换正在运行的 exe 必须靠外部进程）。
/// </summary>
public sealed class UpdateService : IDisposable
{
    private const string Repo = "why-lu/PerDesktopIcons";
    private const string LatestWebUrl = $"https://github.com/{Repo}/releases/latest";
    private const string LatestApi = $"https://api.github.com/repos/{Repo}/releases/latest";
    private const string AssetName = "PerDesktopIcons-Win11-x64.zip";
    private const string ChecksumAssetName = "SHA256SUMS.txt";
    private const string AltChecksumAssetName = AssetName + ".sha256";
    private const string ExeName = "PerDesktopIcons.exe";

    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(15);
    // 不再按总时长取消下载（慢速网络下 130MB 自包含包可能超过 10 分钟）；
    // 仅在连续 60 秒没有收到任何新数据时判定停滞并重试。
    private static readonly TimeSpan DownloadStallTimeout = TimeSpan.FromSeconds(60);
    private const int MaxDownloadAttempts = 3;

    private static readonly string UpdateRoot = AppPaths.Update;
    private static readonly string DownloadDir = Path.Combine(UpdateRoot, "download");
    private static readonly string StagingDir = Path.Combine(UpdateRoot, "staging");
    private static readonly string ScriptPath = Path.Combine(UpdateRoot, "apply_update.cmd");
    private static readonly string LogPath = Path.Combine(UpdateRoot, "update.log");

    private readonly HttpClient _http;
    private readonly HttpClient _noRedirectHttp;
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

        _noRedirectHttp = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _noRedirectHttp.DefaultRequestHeaders.Add("User-Agent", "PerDesktopIcons-UpdateChecker");
    }

    /// <summary>
    /// 查询最新版本：优先走不限流的 github.com /releases/latest 302 重定向探测，
    /// 规避共享代理/NAT 出口频繁触发 api.github.com 60次/小时 HTTP 403 限流；失败时自动回退 REST API。
    /// </summary>
    public async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        var viaRedirect = await CheckViaRedirectAsync(ct).ConfigureAwait(false);
        if (viaRedirect is not null)
        {
            return viaRedirect;
        }
        return await CheckViaApiAsync(ct).ConfigureAwait(false);
    }

    private async Task<UpdateInfo?> CheckViaRedirectAsync(CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(MetadataTimeout);
        try
        {
            using var headReq = new HttpRequestMessage(HttpMethod.Head, LatestWebUrl);
            using var resp = await _noRedirectHttp.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
            var location = resp.Headers.Location?.ToString();
            if (string.IsNullOrWhiteSpace(location))
            {
                using var getReq = new HttpRequestMessage(HttpMethod.Get, LatestWebUrl);
                using var getResp = await _noRedirectHttp.SendAsync(getReq, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
                location = getResp.Headers.Location?.ToString();
            }

            var tag = UpdateMath.ParseTagFromReleaseRedirectUrl(location);
            if (string.IsNullOrEmpty(tag))
            {
                AppLogger.Info($"检查更新（重定向）未解析到版本号，Location={location ?? "空"}");
                return null;
            }

            var zipUrl = UpdateMath.BuildReleaseAssetUrl(Repo, tag, AssetName);
            if (!await AssetExistsAsync(zipUrl, timeoutCts.Token).ConfigureAwait(false))
            {
                AppLogger.Info($"检查更新（重定向）：{tag} 尚未包含 {AssetName} 资产");
                return null;
            }

            var shaUrl = UpdateMath.BuildReleaseAssetUrl(Repo, tag, ChecksumAssetName);
            if (!await AssetExistsAsync(shaUrl, timeoutCts.Token).ConfigureAwait(false))
            {
                AppLogger.Warn("更新校验文件探测失败，将回退 API 检查");
                return null;
            }
            var pageUrl = $"https://github.com/{Repo}/releases/tag/{Uri.EscapeDataString(tag)}";

            return new UpdateInfo(UpdateMath.NormalizeVersion(tag), tag, zipUrl, pageUrl, string.Empty, shaUrl);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"检查更新（重定向）失败，将回退 API：{ex.Message}");
            return null;
        }
    }

    private async Task<bool> AssetExistsAsync(string url, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, url);
            using var resp = await _noRedirectHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var code = (int)resp.StatusCode;
            return code is (>= 200 and < 400);
        }
        catch
        {
            return false;
        }
    }

    private async Task<UpdateInfo?> CheckViaApiAsync(CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(MetadataTimeout);
        try
        {
            using var resp = await _http.GetAsync(LatestApi, timeoutCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                AppLogger.Info($"检查更新失败：HTTP {(int)resp.StatusCode}");
                return null;
            }
            var json = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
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
                        if (UpdateMath.IsTrustedReleaseAssetUrl(download, Repo))
                        {
                            url = download;
                        }
                    }
                    else if (string.Equals(name, ChecksumAssetName, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(name, AltChecksumAssetName, StringComparison.OrdinalIgnoreCase))
                    {
                        if (UpdateMath.IsTrustedReleaseAssetUrl(download, Repo))
                        {
                            sha256Url ??= download;
                        }
                    }
                }
            }
            if (string.IsNullOrEmpty(url))
            {
                AppLogger.Info("检查更新：最新 release 没有找到可信的 zip 资产");
                return null;
            }
            if (string.IsNullOrWhiteSpace(sha256Url))
            {
                AppLogger.Warn("检查更新：最新 release 缺少可信的 SHA-256 校验资产");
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

    /// <summary>下载 zip（带重试与强制 SHA-256 校验）并解压到 staging 目录。</summary>
    public async Task<bool> PrepareAsync(UpdateInfo info, IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            var checksumUrl = info.Sha256Url;
            if (string.IsNullOrWhiteSpace(checksumUrl) ||
                !UpdateMath.IsTrustedReleaseAssetUrl(checksumUrl, Repo) ||
                !UpdateMath.IsTrustedReleaseAssetUrl(info.DownloadUrl, Repo))
            {
                AppLogger.Error("更新缺少 SHA-256 校验文件或下载地址不是可信的 GitHub 发布地址，已拒绝安装");
                return false;
            }
            ValidateUpdatePaths();
            Directory.CreateDirectory(DownloadDir);
            if (Directory.Exists(StagingDir))
            {
                Directory.Delete(StagingDir, true);
            }
            Directory.CreateDirectory(StagingDir);

            // 临时 zip 按版本命名，避免把旧版本残留的半截文件误当作本次续传起点；
            // 同版本重试时则可保留已下载部分继续断点续传。
            var versionToken = new string(info.Version.Where(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_').ToArray());
            if (versionToken.Length == 0)
            {
                versionToken = "latest";
            }
            var zipPath = Path.Combine(DownloadDir, $"PerDesktopIcons-Win11-x64-{versionToken}.zip");
            var downloaded = await DownloadWithRetryAsync(info.DownloadUrl, zipPath, progress, ct).ConfigureAwait(false);
            if (!downloaded)
            {
                return false;
            }

            var verified = await VerifyDownloadedZipAsync(zipPath, checksumUrl, ct).ConfigureAwait(false);
            if (!verified)
            {
                AppLogger.Error("更新包 SHA-256 校验失败，已放弃安装");
                return false;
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
            try
            {
                var existingBytes = File.Exists(destPath) ? new FileInfo(destPath).Length : 0;
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (existingBytes > 0)
                {
                    request.Headers.Range = new RangeHeaderValue(existingBytes, null);
                    AppLogger.Info($"下载更新包第 {attempt}/{MaxDownloadAttempts} 次尝试：已有 {FormatMegabytes(existingBytes)}，尝试断点续传");
                }
                else
                {
                    AppLogger.Info($"下载更新包第 {attempt}/{MaxDownloadAttempts} 次尝试");
                }

                attemptCts.CancelAfter(DownloadStallTimeout);
                using var resp = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attemptCts.Token).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existingBytes > 0)
                {
                    TryDeleteFile(destPath);
                    throw new IOException("服务器拒绝续传范围，已清理临时文件，将在下次重试时重新下载");
                }
                resp.EnsureSuccessStatusCode();

                var contentRange = resp.Content.Headers.ContentRange;
                var plan = UpdateMath.ResolveDownloadResponse(
                    existingBytes,
                    (int)resp.StatusCode,
                    contentRange?.From,
                    contentRange?.Length,
                    resp.Content.Headers.ContentLength);
                if (plan.StartOffset < 0)
                {
                    TryDeleteFile(destPath);
                    throw new IOException("服务器返回的续传范围与本地临时文件不匹配，已清理临时文件，将在下次重试时重新下载");
                }
                if (plan.Append && plan.TotalLength > 0)
                {
                    AppLogger.Info($"从 {FormatMegabytes(plan.StartOffset)} 处续传（总大小 {FormatMegabytes(plan.TotalLength)}）");
                }

                await using var src = await resp.Content.ReadAsStreamAsync(attemptCts.Token).ConfigureAwait(false);
                await using var dst = new FileStream(
                    destPath,
                    plan.Append ? FileMode.Append : FileMode.Create,
                    FileAccess.Write,
                    FileShare.None);
                var buffer = new byte[81920];
                long received = plan.StartOffset;
                var lastPercent = -1;
                if (plan.TotalLength > 0)
                {
                    // 首次从头下载时也报告 0%，续传时从已有字节数对应的百分比继续，避免重试后进度条停留在旧值。
                    lastPercent = (int)Math.Clamp(received * 100 / plan.TotalLength, 0, 100);
                    progress?.Report(lastPercent);
                }
                int n;
                while ((n = await src.ReadAsync(buffer, attemptCts.Token).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, n), attemptCts.Token).ConfigureAwait(false);
                    received += n;
                    // 每收到数据就重置停滞计时器：只要还在持续下载，慢速网络也不会被误判超时。
                    attemptCts.CancelAfter(DownloadStallTimeout);
                    if (plan.TotalLength > 0)
                    {
                        var percent = (int)Math.Clamp(received * 100 / plan.TotalLength, 0, 100);
                        if (percent != lastPercent)
                        {
                            lastPercent = percent;
                            progress?.Report(percent);
                        }
                    }
                }
                if (plan.TotalLength > 0 && received != plan.TotalLength)
                {
                    throw new IOException($"下载不完整：收到 {received}/{plan.TotalLength} 字节");
                }
                if (received == 0)
                {
                    throw new IOException("服务器返回了空内容");
                }
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var reason = attemptCts.IsCancellationRequested
                    ? $"下载停滞超过 {DownloadStallTimeout.TotalSeconds:0} 秒"
                    : ex.Message;
                AppLogger.Warn($"下载更新包第 {attempt}/{MaxDownloadAttempts} 次失败：{reason}");
                if (attempt == MaxDownloadAttempts)
                {
                    return false;
                }
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct).ConfigureAwait(false);
            }
        }
        return false;
    }

    private static string FormatMegabytes(long bytes) => $"{bytes / 1048576.0:0.0} MB";

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"清理未完成的更新包失败：{ex.Message}");
        }
    }

    private async Task<bool> VerifyDownloadedZipAsync(string zipPath, string sha256Url, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(MetadataTimeout);
        using var resp = await _http.GetAsync(sha256Url, timeoutCts.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            AppLogger.Error($"拉取 SHA-256 校验文件失败：HTTP {(int)resp.StatusCode}");
            return false;
        }
        var checksumText = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        var expected = UpdateMath.ParseSha256(checksumText, AssetName);
        if (string.IsNullOrEmpty(expected))
        {
            AppLogger.Error("无法从校验文件中解析目标资产的 SHA-256");
            return false;
        }
        await using var fs = File.OpenRead(zipPath);
        var hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        var actual = Convert.ToHexString(hash).ToLowerInvariant();
        if (!UpdateMath.VerifySha256(actual, expected))
        {
            AppLogger.Error($"SHA-256 不匹配：expected={expected}, actual={actual}");
            // 校验不通过的包已损坏或拼接错误，保留下来只会让下次续传继续失败，直接清理以便重下。
            TryDeleteFile(zipPath);
            return false;
        }
        AppLogger.Info($"更新包 SHA-256 校验通过：{actual[..12]}...");
        return true;
    }

    private static void ValidateUpdatePaths()
    {
        UpdateMath.EnsureSeparate(AppDirectory, UpdateRoot);
        foreach (var path in new[] { AppDirectory, DownloadDir, StagingDir, Path.Combine(UpdateRoot, "backup") })
        {
            for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
            {
                if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("安装或更新路径含目录链接，请使用安装包手动升级。");
            }
        }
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
        ValidateUpdatePaths();
        var backupDir = Path.Combine(UpdateRoot, "backup", DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + pid);
        var script = UpdateMath.BuildUpdateScript(
            appDir, StagingDir, DownloadDir, backupDir, LogPath, ExeName, pid);
        // 脚本内容全为 ASCII：CMD 用系统代码页解析，显式指定 UTF-8 无 BOM + CRLF 换行。
        script = script.Replace("\r\n", "\n").Replace("\n", "\r\n");
        AtomicFileStore.WriteAllTextAtomic(ScriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        AppLogger.Info($"启动更新脚本，PID={pid}，程序目录={appDir}");

        // 不用 `start`：它会为脚本另起一个可见控制台窗口，CreateNoWindow 只作用于本 cmd.exe 进程，
        // 管不到 start 派生的新窗口，更新期间必然闪一个黑框。直接 /c 执行脚本即可全程无窗口。
        var psi = new ProcessStartInfo("cmd.exe", $"/c \"{ScriptPath}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = UpdateRoot,
        };
        using var updater = Process.Start(psi)
            ?? throw new InvalidOperationException("无法启动更新脚本进程。");
    }

    /// <summary>
    /// 在退出主程序前以系统原生消息框显示重启/UAC 提示。
    /// 旧版把该提示写成脚本里的隐藏编码脚本调用，会被火绒等杀软启发式判定为木马并隔离整个更新脚本。
    /// </summary>
    public static void ShowRestartNotice()
    {
        NativeMethods.MessageBoxW(
            IntPtr.Zero,
            LocalizationService.T("Update.RestartNotice"),
            LocalizationService.T("Update.RestartTitle"),
            NativeMethods.MB_OK | NativeMethods.MB_ICONINFORMATION | NativeMethods.MB_SETFOREGROUND | NativeMethods.MB_TOPMOST);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _http.Dispose();
        _noRedirectHttp.Dispose();
    }
}
