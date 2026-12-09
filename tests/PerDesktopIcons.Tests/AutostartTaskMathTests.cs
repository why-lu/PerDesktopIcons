using PerDesktopIcons.Models;
using Xunit;

namespace PerDesktopIcons.Tests;

public sealed class AutostartTaskMathTests
{
    private const string LegacyBatteryBlockedXml = """
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Principals>
            <Principal id="Author">
              <UserId>S-1-5-21-1001</UserId>
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <DisallowStartIfOnBatteries>true</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>true</StopIfGoingOnBatteries>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
          </Settings>
          <Triggers>
            <LogonTrigger>
              <StartBoundary>2026-11-30T18:33:00</StartBoundary>
            </LogonTrigger>
          </Triggers>
          <Actions Context="Author">
            <Exec>
              <Command>"D:\Projects\PerDesktopIcons\src\PerDesktopIcons\bin\Debug\net8.0-windows10.0.19041.0\PerDesktopIcons.exe"</Command>
            </Exec>
          </Actions>
        </Task>
        """;

    [Fact]
    public void BuildTaskXml_DisablesBatteryRestrictionsAndTimeLimitAndRoundTrips()
    {
        const string exePath = @"D:\PerDesktopIcons\App & Tools\PerDesktopIcons.exe";
        var xml = AutostartTaskMath.BuildTaskXml(exePath, "S-1-5-21-1001", @"PC\User");

        var parsed = AutostartTaskMath.TryParseTaskXml(xml);
        Assert.NotNull(parsed);
        Assert.True(parsed!.TaskEnabled);
        Assert.True(parsed.TriggerEnabled);
        Assert.False(parsed.DisallowStartIfOnBatteries);
        Assert.False(parsed.StopIfGoingOnBatteries);
        Assert.Equal("PT0S", parsed.ExecutionTimeLimit);
        Assert.Equal("HighestAvailable", parsed.RunLevel);
        Assert.Equal(exePath, parsed.CommandPath);
        Assert.Equal(@"D:\PerDesktopIcons\App & Tools", parsed.WorkingDirectory);

        // 刚生成的新任务无需再次修复
        Assert.Null(AutostartTaskMath.ResolveRepairTargetExe(parsed, exePath, _ => true));
    }

    [Fact]
    public void ResolveRepairTargetExe_LegacyDebugTaskWhenRunningInstalledApp_RepairsPathAndBatterySettings()
    {
        var parsed = AutostartTaskMath.TryParseTaskXml(LegacyBatteryBlockedXml)!;
        const string installedExe = @"D:\PerDesktopIcons\App\PerDesktopIcons.exe";

        var repair = AutostartTaskMath.ResolveRepairTargetExe(parsed, installedExe, _ => true);

        Assert.Equal(installedExe, repair);
    }

    [Fact]
    public void ResolveRepairTargetExe_LegacySamePathWithBatteryBlocked_RepairsSettings()
    {
        var xml = LegacyBatteryBlockedXml.Replace(
            @"D:\Projects\PerDesktopIcons\src\PerDesktopIcons\bin\Debug\net8.0-windows10.0.19041.0\PerDesktopIcons.exe",
            @"D:\PerDesktopIcons\App\PerDesktopIcons.exe");
        var parsed = AutostartTaskMath.TryParseTaskXml(xml)!;
        const string installedExe = @"D:\PerDesktopIcons\App\PerDesktopIcons.exe";

        var repair = AutostartTaskMath.ResolveRepairTargetExe(parsed, installedExe, _ => true);

        Assert.Equal(installedExe, repair);
    }

    [Fact]
    public void ResolveRepairTargetExe_DevBuildRun_DoesNotHijackValidInstalledTask()
    {
        const string installedExe = @"D:\PerDesktopIcons\App\PerDesktopIcons.exe";
        const string debugExe = @"D:\Projects\PerDesktopIcons\src\PerDesktopIcons\bin\Debug\net8.0-windows10.0.19041.0\PerDesktopIcons.exe";
        var xml = AutostartTaskMath.BuildTaskXml(installedExe, "S-1-5-21-1001", @"PC\User");
        var parsed = AutostartTaskMath.TryParseTaskXml(xml)!;

        // 已经符合要求且当前从 bin\Debug 启动 -> 不得覆盖正式版路径
        Assert.Null(AutostartTaskMath.ResolveRepairTargetExe(parsed, debugExe, _ => true));

        // 就算正式版任务是旧版 XML 需要补电池设置，也不把路径改成 bin\Debug
        var legacyInstalledXml = LegacyBatteryBlockedXml.Replace(debugExe, installedExe);
        var legacyParsed = AutostartTaskMath.TryParseTaskXml(legacyInstalledXml)!;
        Assert.Equal(installedExe, AutostartTaskMath.ResolveRepairTargetExe(legacyParsed, debugExe, _ => true));
    }

    [Fact]
    public void ResolveRepairTargetExe_DeletedOldExe_RepairsToCurrentInstalledExe()
    {
        const string oldExe = @"D:\OldFolder\PerDesktopIcons.exe";
        const string newExe = @"D:\PerDesktopIcons\App\PerDesktopIcons.exe";
        var xml = AutostartTaskMath.BuildTaskXml(oldExe, "S-1-5-21-1001", @"PC\User");
        var parsed = AutostartTaskMath.TryParseTaskXml(xml)!;

        var repair = AutostartTaskMath.ResolveRepairTargetExe(
            parsed,
            newExe,
            p => string.Equals(p, newExe, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(newExe, repair);
    }

    [Fact]
    public void ResolveRepairTargetExe_DisabledTaskOrTrigger_ReturnsNull()
    {
        const string exe = @"D:\PerDesktopIcons\App\PerDesktopIcons.exe";
        var disabledTaskXml = AutostartTaskMath.BuildTaskXml(exe, "S-1-5-21-1001", @"PC\User")
            .Replace("<Enabled>true</Enabled>\r\n    <Hidden>", "<Enabled>false</Enabled>\r\n    <Hidden>")
            .Replace("<Enabled>true</Enabled>\n    <Hidden>", "<Enabled>false</Enabled>\n    <Hidden>");
        var parsed = AutostartTaskMath.TryParseTaskXml(disabledTaskXml)!;

        Assert.False(parsed.TaskEnabled);
        Assert.Null(AutostartTaskMath.ResolveRepairTargetExe(parsed, exe, _ => true));
    }

    [Fact]
    public void BuildTaskXml_NonAsciiChinesePath_RoundTripsCleanly()
    {
        const string exePath = @"D:\桌面工具\PerDesktopIcons\PerDesktopIcons.exe";
        var xml = AutostartTaskMath.BuildTaskXml(exePath, "S-1-5-21-1001", @"电脑\张三");
        var parsed = AutostartTaskMath.TryParseTaskXml(xml);

        Assert.NotNull(parsed);
        Assert.Equal(exePath, parsed!.CommandPath);
        Assert.Equal(@"D:\桌面工具\PerDesktopIcons", parsed.WorkingDirectory);
    }

    [Fact]
    public void TryParseTaskXml_MissingCommand_ReturnsEmptyCommandPath()
    {
        const string xmlWithoutCommand = """
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers>
              <Settings><Enabled>true</Enabled></Settings>
              <Actions Context="Author"><Exec /></Actions>
            </Task>
            """;

        var parsed = AutostartTaskMath.TryParseTaskXml(xmlWithoutCommand);
        Assert.NotNull(parsed);
        Assert.Equal(string.Empty, parsed!.CommandPath);
        Assert.Equal(@"D:\PerDesktopIcons\App\PerDesktopIcons.exe",
            AutostartTaskMath.ResolveRepairTargetExe(parsed, @"D:\PerDesktopIcons\App\PerDesktopIcons.exe", _ => false));
    }
}
