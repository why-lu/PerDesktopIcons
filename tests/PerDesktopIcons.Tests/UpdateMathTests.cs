using PerDesktopIcons.Models;
using PerDesktopIcons.Services;
using Xunit;

namespace PerDesktopIcons.Tests;

/// <summary>版本比较的回归测试：确保带 v 前缀的 tag 能正确判断是否比当前版本新。</summary>
public sealed class UpdateMathTests
{
    [Theory]
    [InlineData(@"D:\PerDesktopIcons\", @"D:\PerDesktopIcons.Update")]
    [InlineData(@"D:\PERDESKTOPICONS\Update\App", @"D:\PerDesktopIcons.Update")]
    [InlineData(@"D:\Apps\PerDesktopIcons", @"D:\PerDesktopIcons\Update")]
    [InlineData(@"D:\PerDesktopIcons\App", @"D:\PerDesktopIcons\Update")]
    public void UpdateRoot_IsOutsideInstallation(string app, string expected)
    {
        var root = AppPaths.ResolveUpdateRoot(app, @"D:\PerDesktopIcons");
        Assert.Equal(expected, root);
        UpdateMath.EnsureSeparate(app, root);
    }

    [Theory]
    [InlineData(@"D:\PerDesktopIcons\Update\backup\old")]
    [InlineData(@"D:\PERDESKTOPICONS\")]
    [InlineData(@"D:\Other\..\PerDesktopIcons\backup")]
    [InlineData(@"D:\")]
    public void Script_RejectsOverlappingBackup(string backup)
    {
        Assert.Throws<InvalidOperationException>(() => UpdateMath.BuildUpdateScript(
            @"D:\PerDesktopIcons", @"D:\Temp\stage", @"D:\Temp\download",
            backup, @"D:\Temp\log", "PerDesktopIcons.exe", 123));
    }

    [Fact]
    public void UpdateRoot_RefusesDriveRootInstallationBeforeStaging()
    {
        Assert.Throws<InvalidOperationException>(() =>
            UpdateMath.EnsureSeparate(@"D:", @"D:\PerDesktopIcons.Update"));
        Assert.Throws<InvalidOperationException>(() =>
            UpdateMath.EnsureSeparate(@"D:\", @"D:\PerDesktopIcons.Update"));
    }

    [Fact]
    public void Backup_SkipsOldUpdateAndDataFoldersAndLimitsRetries()
    {
        var script = UpdateMath.BuildUpdateScript(@"D:\PerDesktopIcons", @"D:\Temp\stage",
            @"D:\Temp\download", @"D:\Temp\backup", @"D:\Temp\log", "PerDesktopIcons.exe", 123);
        var commands = script.Split('\n').Where(s => s.StartsWith("robocopy ")).ToArray();
        Assert.Equal(3, commands.Length);
        Assert.All(commands, cmd => Assert.Contains("/XJ /R:1 /W:1", cmd));
        foreach (var folder in new[] { "Update", "Backups", "DesktopIcons", "Undo", "Wallpapers" })
            Assert.Contains($"\"%APPDIR%\\{folder}\"", commands[0]);
    }

    [Theory]
    [InlineData("v1.0.2", "1.0.1", true)]   // 新版本
    [InlineData("v1.0.1", "1.0.1", false)]  // 相同
    [InlineData("v1.0.0", "1.0.1", false)]  // 旧版本
    [InlineData("1.1.0", "1.0.9", true)]    // 次版本升级
    [InlineData("V2.0.0", "1.9.9", true)]   // 大写 V 前缀
    [InlineData("v1.0.10", "1.0.9", true)]  // 修订号数值比较，不是字符串
    public void IsNewer_ComparesCorrectly(string latest, string current, bool expected)
    {
        Assert.Equal(expected, UpdateMath.IsNewer(latest, current));
    }

    [Theory]
    [InlineData("", "1.0.1")]
    [InlineData("not-a-version", "1.0.1")]
    [InlineData("1.0.2", "")]
    public void IsNewer_InvalidVersion_ReturnsFalse(string latest, string current)
    {
        // 异常数据不应误报“有新版本”
        Assert.False(UpdateMath.IsNewer(latest, current));
    }

    [Fact]
    public void NormalizeVersion_StripsVPrefix()
    {
        Assert.Equal("1.0.2", UpdateMath.NormalizeVersion("v1.0.2"));
        Assert.Equal("1.0.2", UpdateMath.NormalizeVersion("V1.0.2"));
        Assert.Equal("1.0.2", UpdateMath.NormalizeVersion(" 1.0.2 "));
        Assert.Equal("1.0.2", UpdateMath.NormalizeVersion("1.0.2"));
    }

    [Fact]
    public void ParseSha256_SupportsSha256SumsAndSingleHash()
    {
        const string hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        const string other = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

        var multi = $"{other}  other.zip\n{hash}  PerDesktopIcons-Win11-x64.zip\n";
        Assert.Equal(hash, UpdateMath.ParseSha256(multi, "PerDesktopIcons-Win11-x64.zip"));

        var starFormat = $"{hash.ToUpperInvariant()} *PerDesktopIcons-Win11-x64.zip";
        Assert.Equal(hash, UpdateMath.ParseSha256(starFormat, "PerDesktopIcons-Win11-x64.zip"));

        Assert.Equal(hash, UpdateMath.ParseSha256(hash, "PerDesktopIcons-Win11-x64.zip"));
        Assert.Null(UpdateMath.ParseSha256("not-a-hash  PerDesktopIcons-Win11-x64.zip", "PerDesktopIcons-Win11-x64.zip"));
    }

    [Fact]
    public void VerifySha256_CaseInsensitiveAndRejectsMalformed()
    {
        const string hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        Assert.True(UpdateMath.VerifySha256(hash, hash.ToUpperInvariant()));
        Assert.False(UpdateMath.VerifySha256(hash, "short"));
    }

    [Fact]
    public void BuildUpdateScript_UsesExplicitBackupPathAndCleansArtifacts()
    {
        var script = UpdateMath.BuildUpdateScript(
            @"D:\App\",
            @"D:\PerDesktopIcons\Update\staging",
            @"D:\PerDesktopIcons\Update\download",
            @"D:\PerDesktopIcons\Update\backup\20261204-130000",
            @"D:\PerDesktopIcons\Update\update.log",
            "PerDesktopIcons.exe",
            12345);

        // 不再依赖区域相关的 %DATE% / %TIME% 切片，并显式切 UTF-8 代码页支持中文安装路径
        Assert.Contains("chcp 65001 >NUL", script);
        Assert.DoesNotContain("%DATE:~", script);
        Assert.DoesNotContain("%TIME:~", script);
        Assert.Contains(@"set ""BACKUP=D:\PerDesktopIcons\Update\backup\20261204-130000""", script);
        Assert.Contains(@"rmdir /s /q ""%BACKUP%""", script);
        Assert.Contains(@"rmdir /s /q ""%STAGING%""", script);
        Assert.Contains(@"rmdir /s /q ""%DOWNLOAD%""", script);
        Assert.Contains(":rollback", script);
    }

    [Fact]
    public void BuildUpdateScript_AvoidsHiddenEncodedCommandSoAvDoesNotQuarantineIt()
    {
        // 回归：v2.7.2 在更新脚本里调用隐藏窗口的编码脚本解释器弹提示，
        // 火绒启发式将其判定为 HEUR:Trojan/Veil.a 并隔离 apply_update.cmd，导致更新直接失败。
        var script = UpdateMath.BuildUpdateScript(
            @"D:\App",
            @"D:\PerDesktopIcons\Update\staging",
            @"D:\PerDesktopIcons\Update\download",
            @"D:\PerDesktopIcons\Update\backup\run",
            @"D:\PerDesktopIcons\Update\update.log",
            "PerDesktopIcons.exe",
            12345);

        Assert.DoesNotContain("power" + "shell", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-EncodedCommand", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("FromBase64String", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Add-Type -AssemblyName", script, StringComparison.OrdinalIgnoreCase);

        var processExitIndex = script.IndexOf("Main process exited, starting replace", StringComparison.Ordinal);
        var backupIndex = script.IndexOf("rem Exclude legacy update artifacts", StringComparison.Ordinal);
        Assert.True(processExitIndex >= 0 && processExitIndex < backupIndex);
    }

    [Fact]
    public void BuildUpdateScript_DoesNotPassExpandedPathsToLogCommand()
    {
        var script = UpdateMath.BuildUpdateScript(
            @"D:\Apps\Icons&Tools",
            @"D:\PerDesktopIcons\Update\staging",
            @"D:\PerDesktopIcons\Update\download",
            @"D:\PerDesktopIcons\Update\backup\run",
            @"D:\PerDesktopIcons\Update\update.log",
            "PerDesktopIcons.exe",
            12345);

        Assert.Contains("Backup completed", script);
        foreach (var line in script.Split('\n').Where(line => line.Contains("call :log", StringComparison.OrdinalIgnoreCase)))
        {
            Assert.DoesNotContain("%APPDIR%", line);
            Assert.DoesNotContain("%BACKUP%", line);
            Assert.DoesNotContain("%STAGING%", line);
            Assert.DoesNotContain("%EXE%", line);
        }
    }

    [Theory]
    [InlineData("https://github.com/why-lu/PerDesktopIcons/releases/tag/v2.2.1", "v2.2.1")]
    [InlineData("https://github.com/why-lu/PerDesktopIcons/releases/tag/v2.2.1/", "v2.2.1")]
    [InlineData("/why-lu/PerDesktopIcons/releases/tag/v2.2.1?ref=latest", "v2.2.1")]
    [InlineData("https://github.com/why-lu/PerDesktopIcons/releases", null)]
    [InlineData("https://evil.example/why-lu/PerDesktopIcons/releases/tag/v9.9.9", null)]
    [InlineData("http://github.com/why-lu/PerDesktopIcons/releases/tag/v2.2.1", null)]
    [InlineData("https://github.com:8443/why-lu/PerDesktopIcons/releases/tag/v2.2.1", null)]
    [InlineData("https://user@github.com/why-lu/PerDesktopIcons/releases/tag/v2.2.1", null)]
    [InlineData("https://github.com/why-lu/PerDesktopIcons/releases/tag/v2.2.1%2Fevil", null)]
    [InlineData("https://github.com/why-lu/PerDesktopIcons/releases/tag/v2.2.1%5Cevil", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ParseTagFromReleaseRedirectUrl_ExtractsTagSafely(string? location, string? expectedTag)
    {
        Assert.Equal(expectedTag, UpdateMath.ParseTagFromReleaseRedirectUrl(location));
    }

    [Fact]
    public void BuildReleaseAssetUrl_BuildsDeterministicGithubDownloadUrl()
    {
        var url = UpdateMath.BuildReleaseAssetUrl("why-lu/PerDesktopIcons", "v2.2.1", "PerDesktopIcons-Win11-x64.zip");
        Assert.Equal(
            "https://github.com/why-lu/PerDesktopIcons/releases/download/v2.2.1/PerDesktopIcons-Win11-x64.zip",
            url);
    }

    [Fact]
    public void ParseSha256_AcceptsBomPrefixedChecksumFile()
    {
        const string hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var content = "\uFEFF" + hash + "  PerDesktopIcons-Win11-x64.zip\r\n";
        Assert.Equal(hash, UpdateMath.ParseSha256(content, "PerDesktopIcons-Win11-x64.zip"));
    }

    [Fact]
    public void ParseSha256_AcceptsSingleHashWithCommentAndBlankLines()
    {
        const string hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        // 单资产校验文件带注释头/空行时仍能解析
        Assert.Equal(hash, UpdateMath.ParseSha256("# SHA256 checksums\r\n\r\n" + hash + "\r\n", "PerDesktopIcons-Win11-x64.zip"));
        // 多个不同的裸哈希无法判定归属，必须拒绝而不是随便取第一个
        Assert.Null(UpdateMath.ParseSha256(hash + "\r\n" + new string('f', 64) + "\r\n", "PerDesktopIcons-Win11-x64.zip"));
        // 具名行（其它资产）不应被当成裸哈希兜底
        Assert.Null(UpdateMath.ParseSha256("# note\r\n" + new string('a', 64) + "  other.zip\r\n", "PerDesktopIcons-Win11-x64.zip"));
        // 重复的同一个裸哈希仍可解析
        Assert.Equal(hash, UpdateMath.ParseSha256(hash + "\n" + hash.ToUpperInvariant() + "\n", "any.zip"));
    }

    [Theory]
    [InlineData("https://github.com/why-lu/PerDesktopIcons/releases/download/v2.8.2/PerDesktopIcons-Win11-x64.zip", true)]
    [InlineData("https://GitHub.com/why-lu/PerDesktopIcons/releases/download/v2.8.2/PerDesktopIcons-Win11-x64.zip", true)]
    [InlineData("http://github.com/why-lu/PerDesktopIcons/releases/download/v2.8.2/PerDesktopIcons-Win11-x64.zip", false)]
    [InlineData("https://example.com/why-lu/PerDesktopIcons/releases/download/v2.8.2/PerDesktopIcons-Win11-x64.zip", false)]
    [InlineData("https://github.com/other/PerDesktopIcons/releases/download/v2.8.2/PerDesktopIcons-Win11-x64.zip", false)]
    [InlineData("https://github.com/why-lu/PerDesktopIcons/releases/tag/v2.8.2", false)]
    [InlineData("https://github.com:8443/why-lu/PerDesktopIcons/releases/download/v2.8.2/a.zip", false)]
    [InlineData("https://user@github.com/why-lu/PerDesktopIcons/releases/download/v2.8.2/a.zip", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsTrustedReleaseAssetUrl_OnlyAcceptsHttpsGithubReleaseDownloads(string? url, bool expected)
    {
        Assert.Equal(expected, UpdateMath.IsTrustedReleaseAssetUrl(url, "why-lu/PerDesktopIcons"));
    }

    [Fact]
    public void ParseSha256_RejectsConflictingDuplicateHashesForSameAsset()
    {
        const string hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        const string other = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        Assert.Equal(hash, UpdateMath.ParseSha256(
            $"{hash}  PerDesktopIcons-Win11-x64.zip\n{hash.ToUpperInvariant()} *PerDesktopIcons-Win11-x64.zip",
            "PerDesktopIcons-Win11-x64.zip"));
        Assert.Null(UpdateMath.ParseSha256(
            $"{hash}  PerDesktopIcons-Win11-x64.zip\n{other}  PerDesktopIcons-Win11-x64.zip",
            "PerDesktopIcons-Win11-x64.zip"));
    }

    [Fact]
    public void ResolveDownloadResponse_PlansResumeOnlyForMatchingPartialContentRange()
    {
        var resume = UpdateMath.ResolveDownloadResponse(4096, 206, 4096, 10000, 5904);
        Assert.True(resume.Append);
        Assert.Equal(4096, resume.StartOffset);
        Assert.Equal(10000, resume.TotalLength);

        // 总长度可从 Content-Range 或“已有 + 剩余 Content-Length”推算；都缺失时为未知 -1
        var fromLength = UpdateMath.ResolveDownloadResponse(100, 206, 100, null, 900);
        Assert.True(fromLength.Append);
        Assert.Equal(1000, fromLength.TotalLength);
        var unknown = UpdateMath.ResolveDownloadResponse(100, 206, 100, null, null);
        Assert.True(unknown.Append);
        Assert.Equal(-1, unknown.TotalLength);

        // 206 起点与本地文件不一致时不能续写，必须丢弃响应并重下
        var mismatch = UpdateMath.ResolveDownloadResponse(4096, 206, 0, 10000, 10000);
        Assert.False(mismatch.Append);
        Assert.Equal(-1, mismatch.StartOffset);
    }

    [Fact]
    public void ResolveDownloadResponse_RestartsWhenServerIgnoresRange()
    {
        var full = UpdateMath.ResolveDownloadResponse(4096, 200, null, null, 10000);
        Assert.False(full.Append);
        Assert.Equal(0, full.StartOffset);
        Assert.Equal(10000, full.TotalLength);

        var withoutLength = UpdateMath.ResolveDownloadResponse(4096, 200, null, null, null);
        Assert.False(withoutLength.Append);
        Assert.Equal(0, withoutLength.StartOffset);
        Assert.Equal(-1, withoutLength.TotalLength);
    }
}
