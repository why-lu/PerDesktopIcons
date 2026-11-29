namespace PerDesktopIcons.Models;

/// <summary>GitHub Releases 上查到的一个可更新版本信息。</summary>
public sealed record UpdateInfo(
    string Version,        // 规范化版本号，如 "1.0.2"（去掉 tag 的 v 前缀）
    string Tag,            // 原始 tag，如 "v1.0.2"
    string DownloadUrl,    // zip 资产的直链
    string ReleasePageUrl, // release 页面，供手动打开
    string Body);          // release 说明

/// <summary>版本比较等纯逻辑，便于单测；不依赖网络与 WinUI。</summary>
public static class UpdateMath
{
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
}
