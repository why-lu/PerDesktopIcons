using PerDesktopIcons.Models;
using Xunit;

namespace PerDesktopIcons.Tests;

/// <summary>
/// 日志上传的纯逻辑测试：合并轮转日志、脱敏用户目录。
/// </summary>
public sealed class LogUploadMathTests
{
    [Fact]
    public void Merge_BothLogs_KeepsOldFirstWithSeparator()
    {
        var result = LogUploadMath.Merge("旧日志内容", "新日志内容");

        Assert.Contains("旧日志内容", result);
        Assert.Contains("新日志内容", result);
        Assert.True(result.IndexOf("旧日志内容", StringComparison.Ordinal) <
                    result.IndexOf("新日志内容", StringComparison.Ordinal));
        Assert.Contains("app.log", result);
    }

    [Fact]
    public void Merge_OnlyCurrent_NoSeparator()
    {
        var result = LogUploadMath.Merge(null, "当前日志");

        Assert.Equal("当前日志" + Environment.NewLine, result.Replace("\r\n", "\n").Replace("\n", Environment.NewLine));
        Assert.DoesNotContain("---", result);
    }

    [Fact]
    public void Merge_Nothing_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, LogUploadMath.Merge(null, null));
    }

    [Fact]
    public void RedactUserDirectory_ReplacesPathCaseInsensitively()
    {
        var text = "日志 C:\\Users\\LENOVO\\Desktop\\xxx.docx 和 c:\\users\\lenovo\\docs";

        var result = LogUploadMath.RedactUserDirectory(text, @"C:\Users\LENOVO");

        Assert.Contains("<用户目录>", result);
        Assert.DoesNotContain("LENOVO", result);
        Assert.DoesNotContain("lenovo", result);
        Assert.Contains("xxx.docx", result); // 文件名必须保留，排查需要
    }

    [Fact]
    public void RedactUserDirectory_EmptyInput_ReturnsAsIs()
    {
        Assert.Equal("原文", LogUploadMath.RedactUserDirectory("原文", null));
        Assert.Equal("原文", LogUploadMath.RedactUserDirectory("原文", "   "));
        Assert.Equal(string.Empty, LogUploadMath.RedactUserDirectory(string.Empty, @"C:\Users\X"));
    }
}
