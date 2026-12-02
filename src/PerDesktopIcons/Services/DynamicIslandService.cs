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
    /// 返回安装包的完整路径，供 UI 显示结果。任何失败都抛异常给 UI 展示。
    /// </summary>
    public async Task<string> DownloadAndInstallAsync(Action<string>? progress = null,
        CancellationToken ct = default)
    {
        progress?.Invoke("查询最新版本…");
        using var api = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        api.DefaultRequestHeaders.Add("User-Agent", "PerDesktopIcons-DynamicIsland/1.0");
        var json = await api.GetStringAsync(
            $"https://api.github.com/repos/{WinIslandsRepo}/releases/latest", ct);
        using var doc = JsonDocument.Parse(json);
        string? url = null, fileName = null;
        foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? string.Empty;
            if (name.StartsWith(AssetName, StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith("-for-Windows.exe", StringComparison.OrdinalIgnoreCase))
            {
                url = a.GetProperty("browser_download_url").GetString();
                fileName = name;
                break;
            }
        }
        if (url is null || fileName is null)
        {
            throw new IOException("未找到 WinIslands 的 Windows 安装包");
        }

        Directory.CreateDirectory(DownloadDir);
        var target = Path.Combine(DownloadDir, fileName);
        progress?.Invoke($"正在下载 {fileName}…");
        using (var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            using var fs = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            await resp.Content.CopyToAsync(fs, ct);
        }

        progress?.Invoke("正在安装（可能弹 UAC，请点是）…");
        var psi = new ProcessStartInfo(target)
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
        AppLogger.Info($"已启动 WinIslands 安装包：{target}");
        return target;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _http.Dispose();
        _disposed = true;
    }
}
