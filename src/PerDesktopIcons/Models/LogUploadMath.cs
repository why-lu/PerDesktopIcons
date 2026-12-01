using System.Text;
using System.Text.RegularExpressions;

namespace PerDesktopIcons.Models;

/// <summary>
/// 日志上传的纯文本处理逻辑：合并轮转日志、脱敏用户目录。
/// 独立于文件系统与网络，便于单元测试。
/// </summary>
public static class LogUploadMath
{
    /// <summary>
    /// 合并轮转后的两份日志：旧日志（app.log.old）在前，当前日志（app.log）在后，
    /// 中间加分隔标记，便于排查时看出时间分界。
    /// </summary>
    /// <param name="oldContent">app.log.old 的内容，没有则传 null。</param>
    /// <param name="currentContent">app.log 的内容，没有则传 null。</param>
    public static string Merge(string? oldContent, string? currentContent)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(oldContent))
        {
            sb.Append(oldContent.TrimEnd('\r', '\n'));
            sb.AppendLine();
            sb.AppendLine("--- 以下为当前日志 (app.log) ---");
        }
        if (!string.IsNullOrWhiteSpace(currentContent))
        {
            sb.Append(currentContent.TrimEnd('\r', '\n'));
            sb.AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>
    /// 脱敏：把 Windows 用户目录替换成占位符，避免泄露用户名。
    /// 图标文件名保留——那是排查 bug 的关键线索。
    /// 大小写不敏感；userDirectory 为空时原样返回。
    /// </summary>
    public static string RedactUserDirectory(string text, string? userDirectory)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(userDirectory))
        {
            return text;
        }
        try
        {
            return Regex.Replace(text, Regex.Escape(userDirectory.TrimEnd('\\', '/')),
                "<用户目录>", RegexOptions.IgnoreCase);
        }
        catch (ArgumentException)
        {
            // 极端非法字符导致正则构造失败时不脱敏，不影响主流程。
            return text;
        }
    }
}
