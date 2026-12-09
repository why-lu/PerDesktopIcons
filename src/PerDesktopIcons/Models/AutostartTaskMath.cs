using System.Xml.Linq;

namespace PerDesktopIcons.Models;

/// <summary>
/// 计划任务 XML 构造、解析与自愈判定纯逻辑（不依赖 schtasks 进程，便于单元测试）。
/// 解决 schtasks /Create 默认开启“使用交流电源才启动 / 切电池即中止 / 72 小时强制结束”
/// 以及升级/移动目录后计划任务仍指向旧 exe 的问题。
/// </summary>
public static class AutostartTaskMath
{
    private static readonly XNamespace TaskNs = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public sealed record ParsedAutostartTask(
        bool TaskEnabled,
        bool TriggerEnabled,
        string CommandPath,
        string WorkingDirectory,
        bool DisallowStartIfOnBatteries,
        bool StopIfGoingOnBatteries,
        string ExecutionTimeLimit,
        string RunLevel);

    /// <summary>生成支持电池开机自启、不断电中止、无 72 小时上限的 Task Scheduler 1.2 XML（UTF-16）。</summary>
    public static string BuildTaskXml(string exePath, string userId, string author)
    {
        var cleanExe = StripSurroundingQuotes(exePath);
        var workingDir = Path.GetDirectoryName(cleanExe) ?? string.Empty;
        var safeUserId = string.IsNullOrWhiteSpace(userId) ? Environment.UserName : userId.Trim();
        var safeAuthor = string.IsNullOrWhiteSpace(author) ? safeUserId : author.Trim();

        var exec = new XElement(TaskNs + "Exec",
            new XElement(TaskNs + "Command", $"\"{cleanExe}\""));
        if (!string.IsNullOrWhiteSpace(workingDir))
        {
            exec.Add(new XElement(TaskNs + "WorkingDirectory", workingDir));
        }

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-16", null),
            new XElement(TaskNs + "Task",
                new XAttribute("version", "1.2"),
                new XElement(TaskNs + "RegistrationInfo",
                    new XElement(TaskNs + "Author", safeAuthor),
                    new XElement(TaskNs + "Description", "PerDesktopIcons auto-start at logon (battery-safe, elevated)")),
                new XElement(TaskNs + "Triggers",
                    new XElement(TaskNs + "LogonTrigger",
                        new XElement(TaskNs + "Enabled", "true"),
                        new XElement(TaskNs + "UserId", safeUserId))),
                new XElement(TaskNs + "Principals",
                    new XElement(TaskNs + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(TaskNs + "UserId", safeUserId),
                        new XElement(TaskNs + "LogonType", "InteractiveToken"),
                        new XElement(TaskNs + "RunLevel", "HighestAvailable"))),
                new XElement(TaskNs + "Settings",
                    new XElement(TaskNs + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(TaskNs + "DisallowStartIfOnBatteries", "false"),
                    new XElement(TaskNs + "StopIfGoingOnBatteries", "false"),
                    new XElement(TaskNs + "AllowHardTerminate", "true"),
                    new XElement(TaskNs + "StartWhenAvailable", "true"),
                    new XElement(TaskNs + "RunOnlyIfNetworkAvailable", "false"),
                    new XElement(TaskNs + "IdleSettings",
                        new XElement(TaskNs + "StopOnIdleEnd", "false"),
                        new XElement(TaskNs + "RestartOnIdle", "false")),
                    new XElement(TaskNs + "AllowStartOnDemand", "true"),
                    new XElement(TaskNs + "Enabled", "true"),
                    new XElement(TaskNs + "Hidden", "false"),
                    new XElement(TaskNs + "RunOnlyIfIdle", "false"),
                    new XElement(TaskNs + "WakeToRun", "false"),
                    new XElement(TaskNs + "ExecutionTimeLimit", "PT0S"),
                    new XElement(TaskNs + "Priority", "7")),
                new XElement(TaskNs + "Actions",
                    new XAttribute("Context", "Author"),
                    exec)));

        using var writer = new StringWriter();
        doc.Save(writer);
        return writer.ToString();
    }

    /// <summary>解析 schtasks /Query /XML 返回的 XML；非法或缺失核心节点时返回 null。</summary>
    public static ParsedAutostartTask? TryParseTaskXml(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return null;
        }
        try
        {
            var doc = XDocument.Parse(xml);
            var root = doc.Root;
            if (root is null)
            {
                return null;
            }
            var ns = root.Name.Namespace;
            var settings = root.Element(ns + "Settings");
            var taskEnabled = !string.Equals(settings?.Element(ns + "Enabled")?.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
            var disallowBattery = !string.Equals(settings?.Element(ns + "DisallowStartIfOnBatteries")?.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
            var stopOnBattery = !string.Equals(settings?.Element(ns + "StopIfGoingOnBatteries")?.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
            var timeLimit = settings?.Element(ns + "ExecutionTimeLimit")?.Value.Trim() ?? string.Empty;

            var logonTrigger = root.Element(ns + "Triggers")?.Element(ns + "LogonTrigger");
            var triggerEnabled = logonTrigger is not null &&
                !string.Equals(logonTrigger.Element(ns + "Enabled")?.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase);

            var runLevel = root.Element(ns + "Principals")?.Element(ns + "Principal")?.Element(ns + "RunLevel")?.Value.Trim() ?? string.Empty;
            var exec = root.Element(ns + "Actions")?.Element(ns + "Exec");
            var command = StripSurroundingQuotes(exec?.Element(ns + "Command")?.Value);
            var workingDir = StripSurroundingQuotes(exec?.Element(ns + "WorkingDirectory")?.Value);

            return new ParsedAutostartTask(
                taskEnabled,
                triggerEnabled,
                command,
                workingDir,
                disallowBattery,
                stopOnBattery,
                timeLimit,
                runLevel);
        }
        catch
        {
            return null;
        }
    }

    public static string StripSurroundingQuotes(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }
        var trimmed = path.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            return trimmed[1..^1].Trim();
        }
        return trimmed;
    }

    /// <summary>判断是否属于构建输出或临时/更新暂存目录（避免调试运行覆盖正式安装路径）。</summary>
    public static bool IsTransientOrBuildPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return true;
        }
        var normalized = path.Replace('/', '\\');
        return normalized.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains(@"\Update\staging\", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains(@"\AppData\Local\Temp\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 决定启动时是否需要自动修复已存在的计划任务，以及修复后的目标 exe 路径。
    /// 返回 null 表示当前任务已符合要求无需改动（或任务已被用户禁用/当前是临时构建且正式路径仍有效）。
    /// </summary>
    public static string? ResolveRepairTargetExe(
        ParsedAutostartTask task,
        string currentExePath,
        Func<string, bool> fileExists)
    {
        if (!task.TaskEnabled || !task.TriggerEnabled || string.IsNullOrWhiteSpace(currentExePath))
        {
            return null;
        }

        var cleanCurrent = StripSurroundingQuotes(currentExePath);
        var existingPathValid = !string.IsNullOrWhiteSpace(task.CommandPath) && fileExists(task.CommandPath);
        var currentIsTransient = IsTransientOrBuildPath(cleanCurrent);
        var existingIsTransient = IsTransientOrBuildPath(task.CommandPath);

        string targetExe;
        bool pathChanged;
        if (!existingPathValid)
        {
            if (currentIsTransient)
            {
                return null;
            }
            targetExe = cleanCurrent;
            pathChanged = !PathsEqual(task.CommandPath, cleanCurrent);
        }
        else if (currentIsTransient && !existingIsTransient)
        {
            // 当前是在调试/暂存目录运行，保留已安装路径，仅检查电源/时限等设置是否需补齐
            targetExe = task.CommandPath;
            pathChanged = false;
        }
        else if (!currentIsTransient && existingIsTransient)
        {
            // 此前调试运行注册到 bin\Debug，现在用户启动了正式安装版：自动迁回正式路径
            targetExe = cleanCurrent;
            pathChanged = true;
        }
        else if (!PathsEqual(task.CommandPath, cleanCurrent))
        {
            // 用户移动了便携目录或换盘安装（且当前不是临时路径）
            targetExe = cleanCurrent;
            pathChanged = true;
        }
        else
        {
            targetExe = task.CommandPath;
            pathChanged = false;
        }

        var expectedWorkingDir = Path.GetDirectoryName(targetExe) ?? string.Empty;
        var needsSettingsUpgrade =
            task.DisallowStartIfOnBatteries ||
            task.StopIfGoingOnBatteries ||
            !string.Equals(task.ExecutionTimeLimit, "PT0S", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(task.RunLevel, "HighestAvailable", StringComparison.OrdinalIgnoreCase) ||
            !PathsEqual(task.WorkingDirectory, expectedWorkingDir);

        return (pathChanged || needsSettingsUpgrade) ? targetExe : null;
    }

    private static bool PathsEqual(string? left, string? right)
    {
        var a = StripSurroundingQuotes(left).TrimEnd('\\', '/');
        var b = StripSurroundingQuotes(right).TrimEnd('\\', '/');
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
        try
        {
            return string.Equals(
                Path.GetFullPath(a).TrimEnd('\\', '/'),
                Path.GetFullPath(b).TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
