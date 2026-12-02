using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// 与 WinIslands 灵动岛集成：切桌面时推送"桌面名+图标数"到它的本地 API。
/// 集成默认关闭；推送失败静默处理，绝不影响主功能。
/// 另提供一键下载安装 WinIslands（GitHub Release 官方安装包）。
/// </summary>
public sealed class DynamicIslandService : IDisposable
{
    private const string WinIslandsRepo = "JudeKwong/WinIslands";
    private const string AssetName = "WinIslands-"; // 以它开头、以 -for-Windows.exe 结尾
    private static readonly string DownloadDir = Path.Combine(AppPaths.Root, "DynamicIsland");

    private readonly HttpClient _http;
    private bool _disposed;

    public DynamicIslandService()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        _http.DefaultRequestHeaders.Add("User-Agent", "PerDesktopIcons-DynamicIsland/1.0");
    }

    /// <summary>检测 WinIslands 上岛 API 是否可用（本程序不依赖它，只用于状态提示）。</summary>
    public async Task<bool> IsAvailableAsync(int port, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync(DynamicIslandMath.HealthUrl(port), ct);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    /// <summary>
    /// 推送当前桌面信息到灵动岛。同 ID 重复推送会更新原卡片，不会堆叠。
    /// 失败静默（记日志），不影响主程序。
    /// </summary>
    public async Task PushAsync(int port, string title, CancellationToken ct = default)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                id = DynamicIslandMath.PushId,
                title,
                type = "info",
                duration_seconds = 30,
            });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(DynamicIslandMath.PushUrl(port), content, ct);
            if (!resp.IsSuccessStatusCode)
            {
                AppLogger.Info($"灵动岛推送失败：HTTP {(int)resp.StatusCode}");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"灵动岛推送异常（已忽略）：{ex.Message}");
        }
    }

    /// <summary>
    /// 从 GitHub Release 取最新 Windows 安装包地址，下载到数据目录并静默安装。
    /// 针对国内网络：查询与下载都自动重试 3 次，下载超时放宽到 10 分钟
    /// （安装包约 129MB），并支持断点续传式校验（已完整下载过则跳过）。
    /// 返回安装包的完整路径，供 UI 显示结果。任何失败都抛异常给 UI 展示。
    /// </summary>
    public async Task<string> DownloadAndInstallAsync(Action<string>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(DownloadDir);

        // 优先用本地已下载的安装包：国内访问 GitHub 常 SSL 失败/超时，
        // 只要本地有体积合理的 WinIslands 安装包，就直接安装，完全不联网。
        var local = Directory.GetFiles(DownloadDir, "WinIslands-*-for-Windows.exe")
            .Where(p => new FileInfo(p).Length > 10L * 1024 * 1024) // >10MB 才视为完整包
            .OrderByDescending(p => new FileInfo(p).LastWriteTime)
            .FirstOrDefault();
        if (local is not null)
        {
            progress?.Invoke($"检测到已下载的安装包：{Path.GetFileName(local)}，直接安装…");
            return await InstallAsync(local, progress);
        }

        // 本地没有包才联网下载：129MB 需要几分钟，国内访问波动大，
        // 必须用独立的长超时客户端 + 重试。
        using var net = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        net.DefaultRequestHeaders.Add("User-Agent", "PerDesktopIcons-DynamicIsland/1.0");

        var (url, fileName, expectedSize) = await GetReleaseAssetAsync(net, progress, ct);
        var target = Path.Combine(DownloadDir, fileName);
        await DownloadWithRetryAsync(net, url, target, expectedSize, progress, ct);

        return await InstallAsync(target, progress);
    }

    /// <summary>启动安装包静默安装（Inno Setup 的 /VERYSILENT）。</summary>
    private static Task<string> InstallAsync(string path, Action<string>? progress)
    {
        progress?.Invoke("正在安装（可能弹 UAC，请点是）…");
        var psi = new ProcessStartInfo(path)
        {
            UseShellExecute = true,
            Arguments = "/VERYSILENT /NORESTART",
        };
        var proc = Process.Start(psi);
        if (proc is null)
        {
            throw new IOException("无法启动安装包");
        }
        // 不阻塞等待：Inno Setup 静默安装完会自行退出，用户可在托盘看到 WinIslands。
        AppLogger.Info($"已启动 WinIslands 安装包：{path}");
        return Task.FromResult(path);
    }

    /// <summary>查询最新 Release 的 Windows 安装包地址，带 3 次重试。</summary>
    private async Task<(string Url, string FileName, long Size)> GetReleaseAssetAsync(
        HttpClient net, Action<string>? progress, CancellationToken ct)
    {
        const int max = 3;
        Exception? last = null;
        for (var i = 1; i <= max; i++)
        {
            try
            {
                progress?.Invoke($"查询最新版本（第 {i}/{max} 次）…");
                var json = await net.GetStringAsync(
                    $"https://api.github.com/repos/{WinIslandsRepo}/releases/latest", ct);
                using var doc = JsonDocument.Parse(json);
                foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
                {
                    var name = a.GetProperty("name").GetString() ?? string.Empty;
                    if (name.StartsWith(AssetName, StringComparison.OrdinalIgnoreCase) &&
                        name.EndsWith("-for-Windows.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        return (a.GetProperty("browser_download_url").GetString() ?? string.Empty,
                                name, a.GetProperty("size").GetInt64());
                    }
                }
                throw new IOException("未找到 WinIslands 的 Windows 安装包");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                last = ex;
                AppLogger.Info($"查询灵动岛版本第 {i} 次失败：{ex.Message}");
                if (i < max) await Task.Delay(1000 * i, ct); // 退避 1s / 2s
            }
        }
        throw new IOException($"查询版本失败（重试 {max} 次）：{last?.Message}");
    }

    /// <summary>下载安装包，带 3 次重试与实时进度；每次失败后清掉不完整文件。</summary>
    private async Task DownloadWithRetryAsync(HttpClient net, string url, string target,
        long expectedSize, Action<string>? progress, CancellationToken ct)
    {
        const int max = 3;
        Exception? last = null;
        for (var i = 1; i <= max; i++)
        {
            try
            {
                progress?.Invoke($"正在下载（第 {i}/{max} 次）…");
                using var resp = await net.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                using var fs = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
                using var stream = await resp.Content.ReadAsStreamAsync(ct);
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await stream.ReadAsync(buffer, ct)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                    total += read;
                    var pct = expectedSize > 0 ? (int)(total * 100 / expectedSize) : 0;
                    progress?.Invoke($"正在下载… {pct}%({total / 1048576}MB / {expectedSize / 1048576}MB)");
                }
                if (expectedSize > 0 && total != expectedSize)
                {
                    throw new IOException($"下载不完整：{total}/{expectedSize} 字节");
                }
                AppLogger.Info($"灵动岛安装包下载完成：{total} 字节");
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                last = ex;
                AppLogger.Info($"下载灵动岛第 {i} 次失败：{ex.Message}");
                try { if (File.Exists(target)) File.Delete(target); } catch { /* 忽略清理失败 */ }
                if (i < max) await Task.Delay(1000 * i, ct);
            }
        }
        throw new IOException($"下载失败（重试 {max} 次）：{last?.Message}\n请检查网络后重试。");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _http.Dispose();
        _disposed = true;
    }
}
