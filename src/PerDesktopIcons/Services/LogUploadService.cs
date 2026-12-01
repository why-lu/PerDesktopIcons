using System.Net.Http;
using System.Text;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// 匿名临时上传运行日志，供用户把日志链接发给开发者排查问题。
/// 用 litterbox（catbox 的临时版）：无需账号/key，文件 72 小时后自动删除。
/// 上传前必须经用户确认（UI 层负责），内容在内存中脱敏，不落盘。
/// </summary>
public sealed class LogUploadService : IDisposable
{
    private const string ApiUrl = "https://litterbox.catbox.moe/resources/internals/api.php";
    private const string Expire = "72h";

    private readonly HttpClient _http;
    private bool _disposed;

    public LogUploadService()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.Add("User-Agent", "PerDesktopIcons-LogUpload/1.0");
    }

    /// <summary>
    /// 读取两份日志（app.log.old + app.log）、脱敏，返回可展示给用户的文本。
    /// 不修改任何文件。日志路径与 AppLogger 一致：%LOCALAPPDATA%\PerDesktopIcons\。
    /// </summary>
    public string PreparePreview()
    {
        var dir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        dir = Path.Combine(dir, "PerDesktopIcons");
        var oldPath = Path.Combine(dir, "app.log.old");
        var currentPath = Path.Combine(dir, "app.log");

        var old = File.Exists(oldPath) ? SafeRead(oldPath) : null;
        var current = File.Exists(currentPath) ? SafeRead(currentPath) : null;
        var merged = LogUploadMath.Merge(old, current);
        var userDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return LogUploadMath.RedactUserDirectory(merged, userDir);
    }

    /// <summary>
    /// 把已确认的脱敏文本匿名上传，成功返回短链接。
    /// 抛异常由调用方捕获并展示错误；本地日志始终保留不动。
    /// </summary>
    public async Task<string> UploadAsync(string redactedText, CancellationToken ct = default)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("fileupload"), "reqtype");
        form.Add(new StringContent(Expire), "time");
        var fileContent = new ByteArrayContent(Encoding.UTF8.GetBytes(redactedText));
        fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
        form.Add(fileContent, "fileToUpload", "PerDesktopIcons.log");

        using var resp = await _http.PostAsync(ApiUrl, form, ct);
        var body = (await resp.Content.ReadAsStringAsync(ct)).Trim();
        if (!resp.IsSuccessStatusCode)
        {
            throw new IOException($"上传失败：HTTP {(int)resp.StatusCode} {body}");
        }
        // 成功时响应体就是文件 URL，形如 https://litter.catbox.moe/xxxxxx.log
        if (!body.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException($"上传返回异常：{body}");
        }
        AppLogger.Info($"日志已匿名上传（72h 后过期）");
        return body;
    }

    private static string? SafeRead(string path)
    {
        try { return File.ReadAllText(path, Encoding.UTF8); }
        catch { return null; } // 日志读取失败不影响上传流程
    }

    public void Dispose()
    {
        if (_disposed) return;
        _http.Dispose();
        _disposed = true;
    }
}
