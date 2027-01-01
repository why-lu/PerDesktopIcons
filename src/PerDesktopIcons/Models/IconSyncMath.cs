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

    /// <summary>
    /// 判断桌面上扫描到的一个文件是否应作为"新图标"纳入当前桌面。
    /// 场景：切换桌面时若文件被其它程序占用（如 WPS 打开的 docx）而没能搬走，
    /// 它会残留在桌面上；对账时不能把它误判为新图标登记到当前桌面，
    /// 否则同一文件会被重复登记到多个桌面，表现为"被复制到每个桌面"。
    /// </summary>
    /// <param name="name">扫描到的文件名。</param>
    /// <param name="alreadyKnown">当前桌面（或另一来源）清单里是否已有此名字。</param>
    /// <param name="isBlockedByLock">该文件是否因被占用而暂留桌面、等待归位。</param>
    /// <returns>true 表示应作为新图标纳入。</returns>
    public static bool ShouldAdoptAsNewIcon(string name, bool alreadyKnown, bool isBlockedByLock)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }
        if (alreadyKnown)
        {
            return false; // 清单里已有，不重复纳入
        }
        if (isBlockedByLock)
        {
            return false; // 被占用暂留的文件属于别的桌面
        }
        return true;
    }

    /// <summary>物理扫描得到的一个图标候选位置。</summary>
    public sealed record IconCandidate(string Name, bool IsPublic, string DesktopLabel, string SourcePath, string DesktopKey = "");

    /// <summary>桌面名称只用于显示，判断归属始终使用完整的桌面编号。</summary>
    public sealed record MergedIcon(string Name, bool IsPublic, string DesktopLabel, string SourcePath,
        IReadOnlyList<string> DesktopKeys, string UnknownDesktopDetails);

    /// <summary>
    /// 按来源和文件名合并，保留扫描顺序和首个可用路径。不同的未知桌面不丢失。
    /// unknownDesktopLabel / unknownCountFormat 由调用方传入当前语言的“其他桌面”标签与计数模板，
    /// 避免英文界面下仍按中文硬编码匹配而丢失桌面编号详情。
    /// </summary>
    public static IReadOnlyList<MergedIcon> MergePhysicalIcons(
        IEnumerable<IconCandidate> candidates,
        string unknownDesktopLabel = "其他桌面",
        string unknownCountFormat = "{0}（{1} 个）",
        string labelSeparator = "、")
    {
        var result = new List<MergedIcon>();
        var groups = candidates.Where(c => !string.IsNullOrWhiteSpace(c.Name))
            .GroupBy(c => IconLayoutMath.DedupeKey(c.IsPublic, c.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var first = group.First();
            var keys = group.Select(c => c.DesktopKey).Where(k => !string.IsNullOrWhiteSpace(k))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var unknown = group.Where(c => string.Equals(c.DesktopLabel, unknownDesktopLabel, StringComparison.Ordinal) &&
                                           !string.IsNullOrWhiteSpace(c.DesktopKey))
                .Select(c => c.DesktopKey).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var labels = group.Select(c => c.DesktopLabel).Where(l => !string.IsNullOrWhiteSpace(l))
                .Distinct(StringComparer.Ordinal)
                .Select(l => string.Equals(l, unknownDesktopLabel, StringComparison.Ordinal) && unknown.Length > 1
                    ? string.Format(unknownCountFormat, l, unknown.Length)
                    : l);
            var path = group.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.SourcePath))?.SourcePath ?? string.Empty;
            result.Add(new MergedIcon(first.Name, first.IsPublic, string.Join(labelSeparator, labels), path,
                keys, string.Join(labelSeparator, unknown)));
        }
        return result;
    }

    /// <summary>
    /// 从撤销栈里挑出本次 Ctrl+Z 要恢复的条目索引。
    /// 栈顶批次有编号时恢复整批；旧数据没有批次编号时只恢复栈顶一条（保持旧行为）。
    /// </summary>
    /// <param name="batchIds">撤销栈每条记录的批次编号，最后一个是栈顶。</param>
    /// <returns>需要恢复的条目在栈中的索引（按入栈顺序）。</returns>
    public static IReadOnlyList<int> SelectUndoBatchIndexes(IReadOnlyList<string?> batchIds)
    {
        if (batchIds is null || batchIds.Count == 0)
        {
            return Array.Empty<int>();
        }
        var topBatch = batchIds[^1];
        if (string.IsNullOrEmpty(topBatch))
        {
            return new[] { batchIds.Count - 1 };
        }
        var indexes = new List<int>();
        for (var i = 0; i < batchIds.Count; i++)
        {
            if (string.Equals(batchIds[i], topBatch, StringComparison.Ordinal))
            {
                indexes.Add(i);
            }
        }
        return indexes;
    }

    /// <summary>跨桌面移动时的文件处置计划。</summary>
    public sealed record MovePlan(
        string SourcePath,
        string TargetPath,
        bool NeedsCopy,
        IReadOnlyList<string> PathsToDelete);

    /// <summary>
    /// 计算移动图标时要从哪里复制、删除哪些旧位置。目标已存在时不复制；
    /// 只有目标之外的旧位置才删除，避免误删目标文件。
    /// </summary>
    public static MovePlan ComputeMovePlan(IReadOnlyList<string> existingPaths, string targetPath)
    {
        var paths = existingPaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var targetExists = paths.Contains(targetPath, StringComparer.OrdinalIgnoreCase);
        var source = targetExists ? targetPath : paths.FirstOrDefault() ?? string.Empty;
        var toDelete = paths
            .Where(p => !p.Equals(targetPath, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return new MovePlan(source, targetPath, !targetExists && paths.Count > 0, toDelete);
    }

    /// <summary>安全截取桌面 key 短前缀，避免 "unknown" 或空字符串切片越界。</summary>
    public static string ShortKey(string? key, int maxLength = 8)
    {
        if (string.IsNullOrEmpty(key) || maxLength <= 0)
        {
            return "-";
        }
        return key.Length <= maxLength ? key : key[..maxLength];
    }

    /// <summary>
    /// 判断虚拟桌面 key 是否合法：排除空字符串与 Explorer 重启/COM 异常时返回的 "unknown" 哨兵值，
    /// 防止异常期间误触发切换把桌面图标全部搬进 unknown 目录。
    /// </summary>
    public static bool IsValidDesktopKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        var value = key.Trim();
        // 不接受前后带空白：FolderFor 会用 Trim 后的值建目录、配置字典却按原始 key 存，
        // 放行 " key " 会造成目录与配置条目错位。
        if (!string.Equals(key, value, StringComparison.Ordinal)) return false;
        if (value is "." or ".." || string.Equals(value, "unknown", StringComparison.OrdinalIgnoreCase)) return false;
        if (value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        if (IsReservedDeviceName(value)) return false;
        return Path.GetFileName(value).Equals(value, StringComparison.Ordinal);
    }

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// 校验桌面图标文件名。除路径分隔符/非法字符外，还拒绝 Win32 会静默归一化的别名：
    /// 以点或空格结尾（"foo."、"foo " 会被系统视为 "foo"，可能导致误删/误改同名文件）以及
    /// 设备保留名（CON/NUL/COM1 等，访问时会被重定向到设备）。检查针对原始字符串，不做 Trim 放宽。
    /// </summary>
    public static bool IsSafeIconFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.EndsWith('.') || name.EndsWith(' ')) return false;
        var value = name.Trim();
        if (value is "." or "..") return false;
        if (!Path.GetFileName(name).Equals(name, StringComparison.Ordinal)) return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        return !IsReservedDeviceName(name);
    }

    private static bool IsReservedDeviceName(string name)
    {
        var dot = name.IndexOf('.');
        var baseName = (dot >= 0 ? name[..dot] : name).TrimEnd(' ');
        return ReservedDeviceNames.Contains(baseName);
    }

    /// <summary>
    /// 判断一组桌面 key 中是否存在至少一个合法 key。
    /// 供"是否已初始化"判定使用：早期版本在 COM 未就绪时写入过 "unknown" 空条目，
    /// 直接用 Count &gt; 0 会把污染条目误判为已初始化，导致真正的桌面清单永不建立。
    /// </summary>
    public static bool HasAnyValidDesktopKey(IEnumerable<string?> keys) =>
        keys.Any(IsValidDesktopKey);

    /// <summary>
    /// 判断切出 desktopKey 时是否允许搬移桌面上该同名文件：
    /// 若该文件是其它桌面因占用暂留在真实桌面的（blockedOwnerKey != desktopKey），
    /// 绝不能在当前桌面切出时把它搬进当前桌面分组目录，否则会覆盖并毁坏当前桌面自己的同名文件。
    /// </summary>
    public static bool CanMoveOutIcon(string desktopKey, string? blockedOwnerKey) =>
        string.IsNullOrWhiteSpace(blockedOwnerKey) ||
        string.Equals(desktopKey, blockedOwnerKey, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 判断桌面文件名是否属于系统元文件或浏览器/办公软件的未完成临时文件，扫描时应跳过，
    /// 避免把 Chrome .crdownload / Firefox .part / Office ~$ 锁文件误登记为桌面图标并在切换时搬走。
    /// </summary>
    public static bool IsIgnoredDesktopFile(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return true;
        }
        var name = fileName.Trim();
        if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("~$", StringComparison.Ordinal))
        {
            return true;
        }
        var ext = Path.GetExtension(name);
        return ext.Equals(".crdownload", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".part", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".partial", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".opdownload", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".downloading", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".!ut", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".!qb", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 检测用户桌面目录是否位于 OneDrive 同步目录内（如 C:\Users\xxx\OneDrive\Desktop）。
    /// 切换桌面高频搬移文件会触发 OneDrive 反复同步或冲突副本，适合在设置页给出友好提示。
    /// </summary>
    public static bool IsOneDrivePath(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }
        var segments = directoryPath.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        return segments.Any(s => s.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 计算手动添加图标到桌面时的目标文件名：.exe 源文件会生成 .lnk 快捷方式，
    /// 必须把后缀改为 .lnk（WScript.Shell.CreateShortcut 要求路径以 .lnk 或 .url 结尾），
    /// 重名时自动追加 " (2)"、" (3)" 后缀。
    /// </summary>
    public static string ResolveAddedIconFileName(string sourcePath, Func<string, bool> exists)
    {
        var ext = Path.GetExtension(sourcePath);
        var baseName = Path.GetFileNameWithoutExtension(sourcePath);
        var targetExt = ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) ? ".lnk" : ext;
        var fileName = $"{baseName}{targetExt}";
        var index = 1;
        while (exists(fileName))
        {
            fileName = $"{baseName} ({++index}){targetExt}";
        }
        return fileName;
    }

    /// <summary>
    /// 正常启动（无崩溃日志）时，判断真实桌面此刻是否还停留在基准桌面（上次 Dispose 归位的结果），
    /// 需要先把基准桌面图标搬回其分组目录、再把当前所在桌面的图标搬上桌面。
    /// </summary>
    public static bool NeedsStartupBaselineHandoff(bool recoveredFromCrash, string? baselineKey, string? initialKey) =>
        !recoveredFromCrash &&
        IsValidDesktopKey(baselineKey) &&
        IsValidDesktopKey(initialKey) &&
        !string.Equals(baselineKey!.Trim(), initialKey!.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 崩溃恢复时判断崩溃前桌面的某个图标是否应移回其分组目录：
    /// 不属于当前桌面，或当前桌面在自己的分组目录中已有独立副本时，说明桌面上的是旧桌面的副本，应归位。
    /// </summary>
    public static bool ShouldMoveOutStaleCrashIcon(bool isInActiveSet, bool activeStoreHasOwnCopy) =>
        !isInActiveSet || activeStoreHasOwnCopy;

    /// <summary>
    /// 判断退出时应还原到哪个桌面：若原基准桌面仍存在于系统当前虚拟桌面列表中（或枚举失败无法确认），
    /// 仍还原基准桌面；若已确认基准桌面被用户从系统中删除，则改以当前有效桌面为新基准，避免退出后把桌面还原成已删空桌面。
    /// </summary>
    public static string ResolveExitBaselineKey(string? baselineKey, string? currentKey, IReadOnlyCollection<string>? liveDesktopKeys)
    {
        if (!IsValidDesktopKey(baselineKey))
        {
            return IsValidDesktopKey(currentKey) ? currentKey!.Trim() : string.Empty;
        }

        var normalizedBaseline = baselineKey!.Trim();
        if (liveDesktopKeys is null || liveDesktopKeys.Count == 0)
        {
            return normalizedBaseline;
        }

        if (liveDesktopKeys.Any(k => string.Equals(k, normalizedBaseline, StringComparison.OrdinalIgnoreCase)))
        {
            return normalizedBaseline;
        }

        if (IsValidDesktopKey(currentKey) &&
            liveDesktopKeys.Any(k => string.Equals(k, currentKey!.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return currentKey!.Trim();
        }

        return liveDesktopKeys.FirstOrDefault(IsValidDesktopKey) ?? normalizedBaseline;
    }
}
