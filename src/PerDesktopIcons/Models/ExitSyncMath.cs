namespace PerDesktopIcons.Models;

/// <summary>
/// 退出同步的纯判定逻辑：退出时把其他虚拟桌面的图标临时复制到系统桌面，
/// 下次启动按清单安全回收，保证用户新加或修改过的同名文件绝不被误删。
/// </summary>
public static class ExitSyncMath
{
    /// <summary>退出同步到系统桌面的候选图标（来自某个虚拟桌面的分组目录）。</summary>
    public sealed record ExitSyncIcon(string DesktopKey, bool IsPublic, string Name, string SourcePath);

    /// <summary>下次启动回收退出同步临时副本时的处置动作。</summary>
    public enum RestoreAction
    {
        /// <summary>桌面文件不存在且无需恢复，跳过。</summary>
        SkipMissing = 0,
        /// <summary>原桌面非当前桌面、副本未被改动且原桌面分组有原件：删除桌面临时副本。</summary>
        RemoveDesktopDuplicate = 1,
        /// <summary>原桌面非当前桌面、副本未被改动但分组原件缺失：把桌面副本移回原桌面分组。</summary>
        MoveBackToOwnerStore = 2,
        /// <summary>原桌面非当前桌面、桌面文件已被用户修改或替换：保留为当前桌面的新文件。</summary>
        KeepAsUserFile = 3,
        /// <summary>原桌面就是启动时的当前桌面：保留桌面文件作为该桌面的正常图标，移除分组里的重复副本。</summary>
        KeepActiveDesktop = 4,
        /// <summary>原桌面就是启动时的当前桌面、桌面副本丢失但分组有原件：从分组移回桌面。</summary>
        RestoreActiveFromStore = 5,
    }

    /// <summary>
    /// 计算退出恢复原有桌面后需要复制到系统桌面的图标清单：
    /// 真实桌面已有同名文件的不覆盖（保持优先级最高），同一个来源下多个桌面存在同名图标时
    /// 只同步优先级最高的一个（基准桌面优先，其次是退出前所在桌面，其余按 key 排序）。
    /// 用户桌面与公共桌面分开判定，各自不冲突。
    /// </summary>
    public static IReadOnlyList<ExitSyncIcon> PlanExitIconSync(
        IEnumerable<ExitSyncIcon> storedIcons,
        IEnumerable<string>? existingUserNames,
        IEnumerable<string>? existingPublicNames,
        string? baselineKey,
        string? lastActiveKey)
    {
        var existingUser = ToNameSet(existingUserNames);
        var existingPublic = ToNameSet(existingPublicNames);
        var plannedUser = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plannedPublic = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int Priority(ExitSyncIcon icon)
        {
            if (MatchesDesktop(icon.DesktopKey, baselineKey)) return 0;
            if (MatchesDesktop(icon.DesktopKey, lastActiveKey)) return 1;
            return 2;
        }

        var ordered = storedIcons
            .Where(c => c is not null &&
                        IconSyncMath.IsValidDesktopKey(c.DesktopKey) &&
                        IconSyncMath.IsSafeIconFileName(c.Name) &&
                        !IconSyncMath.IsIgnoredDesktopFile(c.Name) &&
                        !string.IsNullOrWhiteSpace(c.SourcePath))
            .OrderBy(Priority)
            .ThenBy(c => c.DesktopKey, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.IsPublic);

        var result = new List<ExitSyncIcon>();
        foreach (var icon in ordered)
        {
            var existing = icon.IsPublic ? existingPublic : existingUser;
            var planned = icon.IsPublic ? plannedPublic : plannedUser;
            if (existing.Contains(icon.Name) || !planned.Add(icon.Name))
            {
                continue;
            }
            result.Add(icon);
        }
        return result;
    }

    /// <summary>
    /// 决定一条退出同步记录在下次启动时如何处理。
    /// 只有“原桌面不是当前桌面 + 桌面文件指纹仍等于复制时指纹 + 原桌面分组仍有原件”才允许删除桌面副本；
    /// 用户退出后新增（不在清单里）或修改过的同名文件绝不会被删除。
    /// </summary>
    public static RestoreAction DecideRestore(
        bool ownerIsActive, bool desktopExists, bool fingerprintMatches, bool ownerStoreExists)
    {
        if (ownerIsActive)
        {
            if (desktopExists)
            {
                return RestoreAction.KeepActiveDesktop;
            }
            return ownerStoreExists
                ? RestoreAction.RestoreActiveFromStore
                : RestoreAction.SkipMissing;
        }
        if (!desktopExists)
        {
            return RestoreAction.SkipMissing;
        }
        if (!fingerprintMatches)
        {
            return RestoreAction.KeepAsUserFile;
        }
        return ownerStoreExists
            ? RestoreAction.RemoveDesktopDuplicate
            : RestoreAction.MoveBackToOwnerStore;
    }

    /// <summary>判断桌面文件是否仍与退出同步时的指纹一致（长度 + 最后修改时间 ticks）。</summary>
    public static bool MatchesFingerprint(long length, long lastWriteUtcTicks, ExitSyncEntry entry) =>
        length == entry.Length && lastWriteUtcTicks == entry.LastWriteUtcTicks;

    private static bool MatchesDesktop(string? key, string? expected) =>
        IconSyncMath.IsValidDesktopKey(expected) &&
        string.Equals(key?.Trim(), expected!.Trim(), StringComparison.OrdinalIgnoreCase);

    private static HashSet<string> ToNameSet(IEnumerable<string>? names) =>
        new((names ?? Array.Empty<string>()).Where(n => !string.IsNullOrWhiteSpace(n)), StringComparer.OrdinalIgnoreCase);
}
