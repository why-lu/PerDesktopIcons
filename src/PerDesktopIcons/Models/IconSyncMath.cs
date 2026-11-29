namespace PerDesktopIcons.Models;

/// <summary>
/// 图标同步的纯判定逻辑：当一个图标在"真实桌面"和"该桌面的分组存储"两个位置
/// 都找不到时，说明用户已从系统层面删除它（例如拖进回收站），应从清单中移除。
/// 独立于文件系统与配置，便于单元测试覆盖隐藏/切换等边界。
/// </summary>
public static class IconSyncMath
{
    /// <summary>
    /// 找出确认已删除的图标名。
    /// </summary>
    /// <param name="names">当前桌面清单里的图标文件名。</param>
    /// <param name="onDesktop">判断文件是否仍在真实桌面上。</param>
    /// <param name="inStore">判断文件是否在分组存储文件夹中（隐藏/切换时的归宿）。</param>
    /// <returns>两处都不存在、应视为已删除的名字（保持原有顺序）。</returns>
    public static IReadOnlyList<string> FindMissingIcons(
        IEnumerable<string> names,
        Func<string, bool> onDesktop,
        Func<string, bool> inStore)
    {
        var missing = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name) || !seen.Add(name))
            {
                continue;
            }
            if (!onDesktop(name) && !inStore(name))
            {
                missing.Add(name);
            }
        }
        return missing;
    }
}
