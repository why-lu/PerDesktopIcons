using PerDesktopIcons.Services;

namespace PerDesktopIcons.Models;

/// <summary>桌面壁纸英雄预览卡的当前来源类型。</summary>
public enum WallpaperHeroSource
{
    None,
    StaticImage,
    BingDaily,
    WallpaperEngine,
    LivelyWallpaper,
    FrameRust,
}

/// <summary>桌面壁纸页顶部 16:9 英雄预览卡的展示快照。</summary>
public sealed record ActiveWallpaperHero(
    WallpaperHeroSource Source,
    string SourceBadge,
    string DisplayName,
    string FilePath,
    string PreviewPath);

/// <summary>虚拟桌面右侧摘要卡片的数据项。</summary>
public sealed record DesktopSummaryItem(
    int Index,
    string Key,
    string Name,
    int IconCount,
    bool IsCurrent,
    string CountLabel)
{
    public string IndexText => Index.ToString();
    public bool IsNotCurrent => !IsCurrent;
    public string ComboDisplayName => IsCurrent
        ? LocalizationService.Format("Common.DesktopCurrentSuffix", Name)
        : Name;

    // 桌面被关闭或调整顺序后，原先显示的编号可能已经指向另一个桌面。
    public bool MatchesDesktopList(IReadOnlyList<Guid> ids) =>
        Index > 0 && Index <= ids.Count &&
        string.Equals(ids[Index - 1].ToString("N"), Key, StringComparison.OrdinalIgnoreCase);
}

/// <summary>设置页快捷键速查表的数据项。</summary>
public sealed record HotkeyDisplayItem(
    string ActionKey,
    string Description,
    string ShortcutLabel,
    bool IsConflicted,
    bool IsCustomized = false)
{
    public string ConflictedLabel => LocalizationService.T("Settings.HotkeyConflicted");
    public string CustomizedLabel => LocalizationService.T("Settings.HotkeyCustomized");
    public string EditTooltip => LocalizationService.Format("Settings.HotkeyEditTooltip", Description);
}

/// <summary>
/// 纯 C# UI 状态推导逻辑（无 WinUI 依赖，便于独立单元测试）：
/// 主题值归一化、多源壁纸英雄卡优先级裁决、虚拟桌面摘要构建、全局快捷键与冲突映射。
/// </summary>
public static class UiStateMath
{
    /// <summary>将配置中的主题字符串归一化为 "System" / "Light" / "Dark"。</summary>
    public static string NormalizeAppTheme(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "System";
        }
        var trimmed = raw.Trim();
        if (trimmed.Equals("Light", StringComparison.OrdinalIgnoreCase))
        {
            return "Light";
        }
        if (trimmed.Equals("Dark", StringComparison.OrdinalIgnoreCase))
        {
            return "Dark";
        }
        return "System";
    }

    /// <summary>
    /// 按 Windows 桌面真实渲染层级裁决英雄预览卡应展示的壁纸：
    /// 已启用 Wallpaper Engine > 已启用 Lively Wallpaper > 已启用 frame-rust > 静态/Bing 壁纸 > 系统默认。
    /// </summary>
    public static ActiveWallpaperHero ResolveActiveWallpaperHero(
        bool enableWe,
        string? wePath,
        string? weName,
        string? wePreviewPath,
        bool enableLively,
        string? livelyPath,
        string? livelyName,
        string? livelyPreviewPath,
        bool enableStatic,
        string? staticPath,
        string? bingCacheDir,
        bool enableFrameRust = false,
        string? frameRustPath = null,
        string? frameRustName = null,
        string? frameRustPreviewPath = null)
    {
        _ = enableStatic;

        if (enableWe && !string.IsNullOrWhiteSpace(wePath))
        {
            var path = wePath.Trim();
            var name = string.IsNullOrWhiteSpace(weName) ? Path.GetFileName(path) : weName.Trim();
            var preview = string.IsNullOrWhiteSpace(wePreviewPath) ? string.Empty : wePreviewPath.Trim();
            return new ActiveWallpaperHero(
                WallpaperHeroSource.WallpaperEngine,
                "Wallpaper Engine",
                name,
                path,
                preview);
        }

        if (enableLively && !string.IsNullOrWhiteSpace(livelyPath))
        {
            var path = livelyPath.Trim();
            var name = string.IsNullOrWhiteSpace(livelyName) ? Path.GetFileName(path) : livelyName.Trim();
            var preview = string.IsNullOrWhiteSpace(livelyPreviewPath) ? string.Empty : livelyPreviewPath.Trim();
            return new ActiveWallpaperHero(
                WallpaperHeroSource.LivelyWallpaper,
                "Lively Wallpaper",
                name,
                path,
                preview);
        }

        if (enableFrameRust && !string.IsNullOrWhiteSpace(frameRustPath))
        {
            var path = frameRustPath.Trim();
            var name = string.IsNullOrWhiteSpace(frameRustName) ? Path.GetFileName(path) : frameRustName.Trim();
            var preview = string.IsNullOrWhiteSpace(frameRustPreviewPath) ? string.Empty : frameRustPreviewPath.Trim();
            return new ActiveWallpaperHero(
                WallpaperHeroSource.FrameRust,
                "frame-rust",
                name,
                path,
                preview);
        }

        if (!string.IsNullOrWhiteSpace(staticPath))
        {
            var path = staticPath.Trim();
            var isBing = IsPathInsideDirectory(path, bingCacheDir);
            return new ActiveWallpaperHero(
                isBing ? WallpaperHeroSource.BingDaily : WallpaperHeroSource.StaticImage,
                isBing ? LocalizationService.T("Wallpaper.HeroBadge.Bing") : LocalizationService.T("Wallpaper.HeroBadge.Static"),
                Path.GetFileName(path),
                path,
                path);
        }

        return new ActiveWallpaperHero(
            WallpaperHeroSource.None,
            LocalizationService.T("Wallpaper.HeroDefaultBadge"),
            LocalizationService.T("Wallpaper.HeroDefaultTitle"),
            string.Empty,
            string.Empty);
    }

    /// <summary>构建虚拟桌面摘要列表（1 起编号、当前标记与图标数量标签）。</summary>
    public static IReadOnlyList<DesktopSummaryItem> BuildDesktopSummaries(
        IReadOnlyList<Guid> desktopIds,
        string? currentKey,
        Func<string, int> countResolver)
    {
        var result = new List<DesktopSummaryItem>(desktopIds.Count);
        for (var i = 0; i < desktopIds.Count; i++)
        {
            var key = desktopIds[i].ToString("N");
            var count = Math.Max(0, countResolver(key));
            var isCurrent = !string.IsNullOrEmpty(currentKey) &&
                            string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase);
            result.Add(new DesktopSummaryItem(
                Index: i + 1,
                Key: key,
                Name: LocalizationService.Format("Common.DesktopIndex", i + 1),
                IconCount: count,
                IsCurrent: isCurrent,
                CountLabel: LocalizationService.Format("Common.CountItems", count)));
        }
        return result;
    }

    /// <summary>构建设置页全局快捷键列表（桌面切换动作按实际桌面数量生成），并与 TrayHost.FailedHotkeys 匹配冲突状态。</summary>
    public static IReadOnlyList<HotkeyDisplayItem> BuildHotkeyDisplayItems(
        IReadOnlyDictionary<string, HotkeyBinding>? customBindings,
        IReadOnlyList<string>? failedHotkeys,
        IReadOnlyDictionary<string, int>? legacyHotkeys = null,
        int desktopCount = HotkeyMath.DefaultDesktopActionCount)
    {
        var failedSet = failedHotkeys is { Count: > 0 }
            ? new HashSet<string>(failedHotkeys, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var actions = HotkeyMath.GetActions(desktopCount);
        var effective = HotkeyMath.ResolveBindings(customBindings, legacyHotkeys, desktopCount);

        var result = new List<HotkeyDisplayItem>(actions.Count);
        foreach (var action in actions)
        {
            var binding = effective[action.ActionKey];
            var label = HotkeyMath.FormatBinding(binding);
            var isCustomized = !HotkeyMath.AreEqual(binding, HotkeyMath.CreateDefault(action.ActionKey));
            result.Add(new HotkeyDisplayItem(
                ActionKey: action.ActionKey,
                Description: HotkeyMath.DescribeAction(action),
                ShortcutLabel: label,
                IsConflicted: failedSet.Contains(label),
                IsCustomized: isCustomized));
        }
        return result;
    }

    /// <summary>兼容旧版仅虚拟键码（固定 Ctrl+Alt）的调用。</summary>
    public static IReadOnlyList<HotkeyDisplayItem> BuildHotkeyDisplayItems(
        IReadOnlyDictionary<string, int>? customHotkeys,
        IReadOnlyList<string>? failedHotkeys,
        int desktopCount = HotkeyMath.DefaultDesktopActionCount) =>
        BuildHotkeyDisplayItems(null, failedHotkeys, customHotkeys, desktopCount);

    private static bool IsPathInsideDirectory(string filePath, string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }
        try
        {
            var fullFile = Path.GetFullPath(filePath);
            var fullDir = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                          + Path.DirectorySeparatorChar;
            return fullFile.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>将逻辑 DIP 尺寸按窗口 DPI（96 为 100%）换算为物理像素，供 AppWindow.Resize/MinSize 使用。</summary>
    public static int ScaleByDpi(int dip, uint dpi)
    {
        var effectiveDpi = dpi == 0 ? 96u : dpi;
        return (int)Math.Round(dip * (effectiveDpi / 96.0));
    }

    /// <summary>
    /// 在可能处于搜索过滤状态的视图中，计算选中项向上/向下移动一位时对应到完整列表的目标索引；
    /// 已在可见列表边界或找不到项时返回 -1。
    /// </summary>
    public static int ComputeFilteredMoveTargetIndex<T>(
        IReadOnlyList<T> fullList,
        IReadOnlyList<T> visibleList,
        T selectedItem,
        int delta)
    {
        if (delta == 0 || fullList.Count == 0 || visibleList.Count == 0)
        {
            return -1;
        }
        var comparer = EqualityComparer<T>.Default;
        var visibleIndex = -1;
        for (var i = 0; i < visibleList.Count; i++)
        {
            if (comparer.Equals(visibleList[i], selectedItem))
            {
                visibleIndex = i;
                break;
            }
        }
        var targetVisibleIndex = visibleIndex + delta;
        if (visibleIndex < 0 || targetVisibleIndex < 0 || targetVisibleIndex >= visibleList.Count)
        {
            return -1;
        }
        var neighbor = visibleList[targetVisibleIndex];
        for (var i = 0; i < fullList.Count; i++)
        {
            if (comparer.Equals(fullList[i], neighbor))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>区分“系统默认未配置”与“已配置但无缩略图预览”时的英雄卡占位提示文案。</summary>
    public static string ResolveHeroPlaceholderText(WallpaperHeroSource source) =>
        LocalizationService.T(source == WallpaperHeroSource.None ? "Wallpaper.HeroPlaceholder" : "Wallpaper.HeroNoPreview");

    /// <summary>
    /// 将 AppWindow.TitleBar.RightInset（物理像素）按当前窗口 DPI 换算为安全留白 DIP；
    /// 尚未初始化（<= 0）时回退默认留白宽度。
    /// </summary>
    public static int ComputeTitleBarInsetDip(int rightInsetPx, uint dpi, int fallbackDip = 148)
    {
        if (rightInsetPx <= 0)
        {
            return fallbackDip;
        }
        var scale = (dpi == 0 ? 96u : dpi) / 96.0;
        return (int)Math.Ceiling(rightInsetPx / scale) + 4;
    }

    /// <summary>生成英雄预览卡顶部桌面状态标题，当静态/Bing 同步开关关闭时明确标注。</summary>
    public static string FormatHeroDesktopLabel(string desktopDisplayName, WallpaperHeroSource source, bool enableStatic)
    {
        var name = string.IsNullOrWhiteSpace(desktopDisplayName)
            ? LocalizationService.T("Desktop.CurrentDesktop")
            : desktopDisplayName.Trim();
        if (source == WallpaperHeroSource.None)
        {
            return LocalizationService.Format("Wallpaper.HeroLabelNone", name);
        }
        if ((source == WallpaperHeroSource.StaticImage || source == WallpaperHeroSource.BingDaily) && !enableStatic)
        {
            return LocalizationService.Format("Wallpaper.HeroLabelStaticDisabled", name);
        }
        return LocalizationService.Format("Wallpaper.HeroDesktopLabel", name);
    }

    /// <summary>
    /// 按持久化槽位（IconSlots）对混合来源（用户+公共）图标做稳定排序，
    /// 保证跨用户/公共边界上移/下移后顺序持久不回弹；未分配槽位的项按原序排在末尾。
    /// </summary>
    public static List<T> OrderBySlot<T>(
        IEnumerable<T> items,
        Func<T, string> nameSelector,
        IReadOnlyDictionary<string, int>? slots)
    {
        if (slots is null || slots.Count == 0)
        {
            return items.ToList();
        }
        return items
            .OrderBy(item =>
            {
                var name = nameSelector(item);
                return !string.IsNullOrEmpty(name) && slots.TryGetValue(name, out var slot)
                    ? slot
                    : int.MaxValue;
            })
            .ToList();
    }

    /// <summary>
    /// 计算保持原图宽高比的 cover 缩略图尺寸（配合 UniformToFill 居中裁切不拉扁，且不放大小图）。
    /// </summary>
    public static (uint Width, uint Height) ComputeProportionalThumbnailSize(
        uint pixelWidth,
        uint pixelHeight,
        int targetWidth,
        int targetHeight)
    {
        if (pixelWidth == 0 || pixelHeight == 0 || targetWidth <= 0 || targetHeight <= 0)
        {
            return (Math.Max(1u, pixelWidth), Math.Max(1u, pixelHeight));
        }
        var scaleX = (double)targetWidth / pixelWidth;
        var scaleY = (double)targetHeight / pixelHeight;
        var scale = Math.Min(1.0, Math.Max(scaleX, scaleY));
        var w = (uint)Math.Max(1, Math.Round(pixelWidth * scale));
        var h = (uint)Math.Max(1, Math.Round(pixelHeight * scale));
        return (w, h);
    }

    /// <summary>
    /// 增量同步列表集合（Diff），避免 Clear+Add 全量重建导致的 UI 闪烁、滚动跳动与焦点丢失。
    /// 仅移除不在目标集合的项、就地更新保留项元数据，并按目标顺序插入/调整位置。
    /// </summary>
    public static void SyncCollection<T>(
        IList<T> target,
        IReadOnlyList<T> desired,
        Func<T, T, bool> areSame,
        Action<T, T>? updateInPlace = null)
    {
        // 1. 移除不再需要的项（倒序遍历保证索引安全）
        for (var i = target.Count - 1; i >= 0; i--)
        {
            var existing = target[i];
            var stillNeeded = false;
            for (var j = 0; j < desired.Count; j++)
            {
                if (areSame(existing, desired[j]))
                {
                    stillNeeded = true;
                    break;
                }
            }
            if (!stillNeeded)
            {
                target.RemoveAt(i);
            }
        }

        // 2. 按 desired 顺序插入或就地调整位置并更新元数据
        for (var targetIdx = 0; targetIdx < desired.Count; targetIdx++)
        {
            var desiredItem = desired[targetIdx];
            var foundIdx = -1;
            for (var k = targetIdx; k < target.Count; k++)
            {
                if (areSame(target[k], desiredItem))
                {
                    foundIdx = k;
                    break;
                }
            }

            if (foundIdx < 0)
            {
                target.Insert(targetIdx, desiredItem);
            }
            else
            {
                updateInPlace?.Invoke(target[foundIdx], desiredItem);
                if (foundIdx != targetIdx)
                {
                    var item = target[foundIdx];
                    target.RemoveAt(foundIdx);
                    target.Insert(targetIdx, item);
                }
            }
        }
    }

    /// <summary>
    /// 带键选择器的增量同步：按键 O(n) 匹配已有项与目标项，避免大列表下 areSame 两两比较的 O(n²) 开销。
    /// 匹配到的已有项保留对象实例并就地更新元数据，未匹配的旧项移除，缺失的目标项插入，最终顺序与 desired 一致。
    /// </summary>
    public static void SyncCollection<T, TKey>(
        IList<T> target,
        IReadOnlyList<T> desired,
        Func<T, TKey> keyOf,
        Action<T, T>? updateInPlace = null,
        IEqualityComparer<TKey>? keyComparer = null) where TKey : notnull
    {
        var comparer = keyComparer ?? EqualityComparer<TKey>.Default;
        var reusablePositions = new Dictionary<TKey, Queue<int>>(comparer);
        for (var i = 0; i < target.Count; i++)
        {
            var key = keyOf(target[i]);
            if (!reusablePositions.TryGetValue(key, out var queue))
            {
                queue = new Queue<int>();
                reusablePositions[key] = queue;
            }
            queue.Enqueue(i);
        }

        var matched = new HashSet<int>();
        var result = new List<T>(desired.Count);
        foreach (var desiredItem in desired)
        {
            var key = keyOf(desiredItem);
            if (reusablePositions.TryGetValue(key, out var queue) && queue.Count > 0)
            {
                var existingIndex = queue.Dequeue();
                var existing = target[existingIndex];
                updateInPlace?.Invoke(existing, desiredItem);
                result.Add(existing);
                matched.Add(existingIndex);
            }
            else
            {
                result.Add(desiredItem);
            }
        }

        // 倒序移除不再需要的旧项：索引向前移动不影响尚未处理的前面元素
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!matched.Contains(i))
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < result.Count; i++)
        {
            var wanted = result[i];
            if (i < target.Count && EqualityComparer<T>.Default.Equals(target[i], wanted))
            {
                continue;
            }
            var found = -1;
            for (var j = i + 1; j < target.Count; j++)
            {
                if (EqualityComparer<T>.Default.Equals(target[j], wanted))
                {
                    found = j;
                    break;
                }
            }
            if (found >= 0)
            {
                target.RemoveAt(found);
            }
            target.Insert(i, wanted);
        }
    }

    /// <summary>图标列表来源过滤枚举。</summary>
    public enum IconOriginFilter
    {
        All,
        User,
        Public,
    }

    /// <summary>统一判定图标项是否满足“来源筛选 + 搜索关键字”。</summary>
    public static bool MatchesIconFilter(
        string name,
        string fileName,
        string originLabel,
        string desktopsLabel,
        bool isPublic,
        string? query,
        IconOriginFilter originFilter = IconOriginFilter.All,
        bool matchDesktopsLabel = false)
    {
        if (originFilter == IconOriginFilter.User && isPublic)
        {
            return false;
        }
        if (originFilter == IconOriginFilter.Public && !isPublic)
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }
        var q = query.Trim();
        return name.Contains(q, StringComparison.OrdinalIgnoreCase)
            || fileName.Contains(q, StringComparison.OrdinalIgnoreCase)
            || originLabel.Contains(q, StringComparison.OrdinalIgnoreCase)
            || (matchDesktopsLabel && desktopsLabel.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 生成清爽的图标主显示名：去掉冗余的“（公共）”/“(公共)”标注，并隐藏 .lnk / .url 快捷方式后缀；
    /// 普通文档扩展名（如 .pdf、.docx）保留以便识别。
    /// </summary>
    public static string FormatCleanIconDisplayName(string? name, string? fileName)
    {
        var raw = !string.IsNullOrWhiteSpace(fileName) ? fileName.Trim() : (name?.Trim() ?? string.Empty);
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        // 兜底剔除可能残留在 name 末尾的“（公共）”或“(公共)”后缀
        if (raw.EndsWith("（公共）", StringComparison.Ordinal))
        {
            raw = raw[..^4].TrimEnd();
        }
        else if (raw.EndsWith("(公共)", StringComparison.Ordinal))
        {
            raw = raw[..^4].TrimEnd();
        }

        if (raw.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && raw.Length > 4)
        {
            raw = raw[..^4];
        }
        else if (raw.EndsWith(".url", StringComparison.OrdinalIgnoreCase) && raw.Length > 4)
        {
            raw = raw[..^4];
        }

        return raw;
    }
}
