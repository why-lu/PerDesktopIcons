using System.Globalization;

namespace PerDesktopIcons.Services;

/// <summary>内置界面语言信息：代码与在语言下拉框中显示的母语名称。</summary>
public sealed record LanguageInfo(string Code, string NativeName);

/// <summary>
/// 轻量级多语言本地化服务，支持设置页即时切换、安装器默认语言文件（default-language.txt）读取与系统语言自动回退。
/// 各语言词条表按语言拆分在 Services/Localization 目录的 partial 文件中。
/// </summary>
public static partial class LocalizationService
{
    public const string LanguageSystem = "System";
    public const string LanguageZhCn = "zh-CN";
    public const string LanguageZhTw = "zh-TW";
    public const string LanguageEnUs = "en-US";
    public const string LanguageJaJp = "ja-JP";
    public const string LanguageKoKr = "ko-KR";
    public const string LanguageEsEs = "es-ES";
    public const string LanguageFrFr = "fr-FR";
    public const string LanguageDeDe = "de-DE";
    public const string LanguagePtBr = "pt-BR";
    public const string LanguageRuRu = "ru-RU";
    public const string LanguageArSa = "ar-SA";
    public const string LanguageHiIn = "hi-IN";
    public const string LanguageItIt = "it-IT";
    public const string LanguageIdId = "id-ID";
    public const string LanguageTrTr = "tr-TR";
    public const string LanguageViVn = "vi-VN";
    public const string LanguageThTh = "th-TH";
    public const string InstallerDefaultLanguageFileName = "default-language.txt";

    /// <summary>设置页语言下拉框中列出的内置语言（不含“跟随系统”）。</summary>
    public static IReadOnlyList<LanguageInfo> SupportedLanguages { get; } = new[]
    {
        new LanguageInfo(LanguageZhCn, "简体中文"),
        new LanguageInfo(LanguageZhTw, "繁體中文"),
        new LanguageInfo(LanguageEnUs, "English"),
        new LanguageInfo(LanguageJaJp, "日本語"),
        new LanguageInfo(LanguageKoKr, "한국어"),
        new LanguageInfo(LanguageEsEs, "Español"),
        new LanguageInfo(LanguageFrFr, "Français"),
        new LanguageInfo(LanguageDeDe, "Deutsch"),
        new LanguageInfo(LanguagePtBr, "Português (Brasil)"),
        new LanguageInfo(LanguageRuRu, "Русский"),
        new LanguageInfo(LanguageArSa, "العربية"),
        new LanguageInfo(LanguageHiIn, "हिन्दी"),
        new LanguageInfo(LanguageItIt, "Italiano"),
        new LanguageInfo(LanguageIdId, "Bahasa Indonesia"),
        new LanguageInfo(LanguageTrTr, "Türkçe"),
        new LanguageInfo(LanguageViVn, "Tiếng Việt"),
        new LanguageInfo(LanguageThTh, "ไทย"),
    };

    // 完整语言代码 -> 支持的语言代码（同时用于解析不带地区后缀的系统语言，如 ja、es-MX）
    private static readonly (string Prefix, string Code)[] LanguageAliases =
    {
        ("zh-tw", LanguageZhTw),
        ("zh-hk", LanguageZhTw),
        ("zh-mo", LanguageZhTw),
        ("zh-hant", LanguageZhTw),
        ("zh-hans", LanguageZhCn),
        ("zh", LanguageZhCn),
        ("en", LanguageEnUs),
        ("ja", LanguageJaJp),
        ("ko", LanguageKoKr),
        ("es", LanguageEsEs),
        ("fr", LanguageFrFr),
        ("de", LanguageDeDe),
        ("pt", LanguagePtBr),
        ("ru", LanguageRuRu),
        ("ar", LanguageArSa),
        ("hi", LanguageHiIn),
        ("it", LanguageItIt),
        ("id", LanguageIdId),
        ("in", LanguageIdId),
        ("tr", LanguageTrTr),
        ("vi", LanguageViVn),
        ("th", LanguageThTh),
    };

    private static string _currentLanguage = LanguageZhCn;

    public static string CurrentLanguage => _currentLanguage;
    public static bool IsEnglish => string.Equals(_currentLanguage, LanguageEnUs, StringComparison.OrdinalIgnoreCase);
    public static bool IsRightToLeft => IsRightToLeftLanguage(_currentLanguage);

    /// <summary>判断某个语言代码是否为从右到左书写的语言（当前为阿拉伯语）。</summary>
    public static bool IsRightToLeftLanguage(string? language) =>
        string.Equals(NormalizeAppLanguage(language), LanguageArSa, StringComparison.OrdinalIgnoreCase);

    /// <summary>中文/日文使用顿号作为列表分隔符，其余语言使用逗号（阿拉伯语使用阿拉伯逗号）。</summary>
    public static string ListSeparator =>
        _currentLanguage is LanguageZhCn or LanguageZhTw or LanguageJaJp ? "、"
        : _currentLanguage == LanguageArSa ? "، "
        : ", ";

    /// <summary>中文/日文语句句号，其余语言使用英文句点加空格。</summary>
    public static string SentenceSeparator =>
        _currentLanguage is LanguageZhCn or LanguageZhTw or LanguageJaJp ? "。" : ". ";

    public static event Action? LanguageChanged;

    /// <summary>将配置/系统文化中的语言字符串归一化为 "System" 或某个内置语言代码。</summary>
    public static string NormalizeAppLanguage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return LanguageSystem;
        }
        var trimmed = raw.Trim().Replace('_', '-');
        if (trimmed.Equals(LanguageSystem, StringComparison.OrdinalIgnoreCase))
        {
            return LanguageSystem;
        }
        foreach (var info in SupportedLanguages)
        {
            if (trimmed.Equals(info.Code, StringComparison.OrdinalIgnoreCase))
            {
                return info.Code;
            }
        }
        var lower = trimmed.ToLowerInvariant();
        foreach (var (prefix, code) in LanguageAliases)
        {
            if (lower.Equals(prefix, StringComparison.Ordinal) ||
                lower.StartsWith(prefix + "-", StringComparison.Ordinal))
            {
                return code;
            }
        }
        return LanguageSystem;
    }

    /// <summary>
    /// 决定最终生效语言：
    /// 1) 用户在 config.json 中明确选择的内置语言；
    /// 2) 若 config 未设置（null/空），优先采用安装器写入的 default-language.txt；
    /// 3) 否则（包括显式选择 "System"）按系统当前 UI 语言匹配内置语言，不支持的界面语言回退英文。
    /// </summary>
    public static string ResolveEffectiveLanguage(
        string? configuredLanguage,
        string? installerDefaultLanguage,
        string? systemUiCultureName)
    {
        if (!string.IsNullOrWhiteSpace(configuredLanguage))
        {
            var normalized = NormalizeAppLanguage(configuredLanguage);
            if (!string.Equals(normalized, LanguageSystem, StringComparison.Ordinal))
            {
                return normalized;
            }
            return ResolveSystemLanguage(systemUiCultureName);
        }

        if (!string.IsNullOrWhiteSpace(installerDefaultLanguage))
        {
            var normalizedInstaller = NormalizeAppLanguage(installerDefaultLanguage);
            if (!string.Equals(normalizedInstaller, LanguageSystem, StringComparison.Ordinal))
            {
                return normalizedInstaller;
            }
        }

        return ResolveSystemLanguage(systemUiCultureName);
    }

    private static string ResolveSystemLanguage(string? cultureName)
    {
        var normalized = NormalizeAppLanguage(cultureName);
        return string.Equals(normalized, LanguageSystem, StringComparison.Ordinal)
            ? LanguageEnUs
            : normalized;
    }

    /// <summary>读取安装器写入的默认语言文件（不存在或无效时返回 null）。</summary>
    public static string? ReadInstallerDefaultLanguage(string? baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            return null;
        }
        try
        {
            var path = Path.Combine(baseDirectory, InstallerDefaultLanguageFileName);
            if (!File.Exists(path))
            {
                return null;
            }
            var content = File.ReadAllText(path).Trim();
            var normalized = NormalizeAppLanguage(content);
            return string.Equals(normalized, LanguageSystem, StringComparison.Ordinal) ? null : normalized;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>应用语言设置并在语言发生变化时通知界面即时刷新。</summary>
    public static void SetLanguage(string? configuredLanguage, string? installerDefaultLanguage = null)
    {
        var resolved = ResolveEffectiveLanguage(
            configuredLanguage,
            installerDefaultLanguage,
            CultureInfo.CurrentUICulture.Name);

        if (string.Equals(_currentLanguage, resolved, StringComparison.Ordinal))
        {
            return;
        }

        _currentLanguage = resolved;
        LanguageChanged?.Invoke();
    }

    public static string T(string key)
    {
        var table = GetTable(_currentLanguage);
        if (table.TryGetValue(key, out var value))
        {
            return value;
        }
        if (ZhCn.TryGetValue(key, out var fallback))
        {
            return fallback;
        }
        return EnUs.TryGetValue(key, out var enFallback) ? enFallback : key;
    }

    public static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(key), args);

    public static IReadOnlyCollection<string> GetKeys(string language)
    {
        var code = NormalizeAppLanguage(language);
        return GetTable(string.Equals(code, LanguageSystem, StringComparison.Ordinal) ? ZhCnLanguage() : code).Keys;
    }

    public static string? GetTemplate(string language, string key)
    {
        var code = NormalizeAppLanguage(language);
        var table = GetTable(string.Equals(code, LanguageSystem, StringComparison.Ordinal) ? ZhCnLanguage() : code);
        return table.TryGetValue(key, out var value) ? value : null;
    }

    private static string ZhCnLanguage() => LanguageZhCn;

    private static Dictionary<string, string> GetTable(string? language) => language switch
    {
        LanguageZhCn => ZhCn,
        LanguageZhTw => ZhTw,
        LanguageEnUs => EnUs,
        LanguageJaJp => JaJp,
        LanguageKoKr => KoKr,
        LanguageEsEs => EsEs,
        LanguageFrFr => FrFr,
        LanguageDeDe => DeDe,
        LanguagePtBr => PtBr,
        LanguageRuRu => RuRu,
        LanguageArSa => ArSa,
        LanguageHiIn => HiIn,
        LanguageItIt => ItIt,
        LanguageIdId => IdId,
        LanguageTrTr => TrTr,
        LanguageViVn => ViVn,
        LanguageThTh => ThTh,
        _ => EnUs,
    };

    private static readonly Dictionary<string, string> ZhCn = new(StringComparer.Ordinal)
    {
        // Common / Units
        ["Common.On"] = "开启",
        ["Common.Off"] = "关闭",
        ["Common.Enabled"] = "已开启",
        ["Common.Disabled"] = "已关闭",
        ["Common.User"] = "用户",
        ["Common.Public"] = "公共",
        ["Common.UserDesktop"] = "用户桌面",
        ["Common.PublicDesktop"] = "公共桌面",
        ["Common.DesktopIndex"] = "桌面 {0}",
        ["Common.CountItems"] = "{0} 项",
        ["Common.DesktopCurrentSuffix"] = "{0} · 当前",
        ["Common.SelectAll"] = "全选",
        ["Common.DeselectAll"] = "取消全选",
        ["Common.Retry"] = "重试",
        ["Common.Cancel"] = "取消",
        ["Common.UnknownDesktop"] = "未知桌面",
        ["Common.OtherDesktop"] = "其他桌面",

        // TrayHost
        ["Tray.Tooltip"] = "PerDesktopIcons - 分桌面图标",
        ["Tray.Settings"] = "设置…",
        ["Tray.ToggleIcons"] = "显示/隐藏桌面图标",
        ["Tray.SwitchDesktop"] = "切换桌面",
        ["Tray.OpenFolders"] = "打开桌面文件夹",
        ["Tray.Exit"] = "退出",

        // MainWindow
        ["Main.Nav.Desktop"] = "桌面管理",
        ["Main.Nav.Library"] = "图标库",
        ["Main.Nav.Wallpaper"] = "桌面壁纸",
        ["Main.Nav.Settings"] = "设置与关于",
        ["Main.QuickSwitch.AutoName"] = "快速切换虚拟桌面",
        ["Main.QuickSwitch.Tooltip"] = "点击快速切换虚拟桌面或控制图标显示",
        ["Main.QuickSwitch.Header"] = "切换虚拟桌面",
        ["Main.QuickSwitch.ShowIcons"] = "显示当前桌面图标",
        ["Main.QuickSwitch.ShowIconsHint"] = "快捷键 {0}",
        ["Main.QuickSwitch.StatusRestricted"] = "{0} · 受限",
        ["Main.QuickSwitch.DisplayProfile"] = "显示配置：{0}",
        ["Main.TitleUpdate.NewVersion"] = "新版本 v{0}",
        ["Main.TitleUpdate.Updating"] = "正在更新 {0}%",
        ["Main.TitleUpdate.AutoName"] = "查看新版本更新",
        ["Main.SupportError.Title"] = "当前系统虚拟桌面接口不可用",
        ["Main.SupportError.Message"] = "系统：{0}（Build {1}）| {2}。当前系统版本下分桌面功能受限。",
        ["Main.ServiceError.Title"] = "桌面图标服务初始化失败",
        ["Main.ServiceError.Message"] = "本次以仅托盘与设置模式运行，桌面图标暂未接管。请查看运行日志后重启应用。",
        ["Main.OneDrive.Title"] = "检测到桌面位于 OneDrive 同步目录",
        ["Main.OneDrive.Message"] = "切换虚拟桌面会高频移动桌面文件，可能触发 OneDrive 反复同步或产生冲突副本。建议在 OneDrive 设置中关闭“桌面”文件夹备份后再使用。",
        ["Main.HotkeyWarning.Title"] = "部分全局热键已被其它程序占用",
        ["Main.HotkeyWarning.Action"] = "查看热键",
        ["Main.HotkeyWarning.Message"] = "注册失败的热键：{0}",
        ["Main.SwitchingDesktop"] = "正在切换到桌面 {0} 并同步图标…",
        ["Main.OrganizeInterrupted"] = "整理中断，请刷新后核对图标",
        ["Main.Status.IconsShown"] = "已显示当前桌面图标",
        ["Main.Status.IconsHidden"] = "已隐藏当前桌面图标",
        ["Main.Status.UndoSuccess"] = "已撤销上一次删除",
        ["Main.Status.UndoFailed"] = "撤销删除失败，请检查文件状态",

        // DesktopIconsTab
        ["Desktop.Title"] = "桌面管理",
        ["Desktop.SearchPlaceholder"] = "搜索当前桌面的图标",
        ["Desktop.ViewList"] = "列表视图",
        ["Desktop.ViewGrid"] = "网格视图",
        ["Desktop.MultiSelectTooltip"] = "开启/关闭复选框多选（平时按住 Ctrl/Shift 也可多选）",
        ["Desktop.MultiSelectName"] = "批量多选模式",
        ["Desktop.UndoTooltip"] = "撤销上一次删除 (Ctrl+Z)",
        ["Desktop.UndoName"] = "撤销上一次删除",
        ["Desktop.RefreshTooltip"] = "刷新当前桌面状态",
        ["Desktop.RefreshName"] = "刷新当前桌面状态",
        ["Desktop.AddIcon"] = "添加图标",
        ["Desktop.BrowseIconLibrary"] = "从图标库添加",
        ["Desktop.BrowseIconLibraryTooltip"] = "从其他桌面的图标中选择并添加到当前桌面",
        ["Desktop.CurrentDesktop"] = "当前桌面",
        ["Desktop.VirtualDesktop"] = "虚拟桌面",
        ["Desktop.CountUnit"] = "个图标",
        ["Desktop.CountUnitFiltered"] = "/ {0} 个图标",
        ["Desktop.IdleHint"] = "拖入文件可添加，Ctrl 或 Shift 可多选",
        ["Desktop.SyncingDefault"] = "正在同步当前桌面图标…",
        ["Desktop.SelectedCount"] = "已选 {0} 项",
        ["Desktop.Organizing"] = "正在整理…",
        ["Desktop.Deleting"] = "正在删除…",
        ["Desktop.TargetDesktopPlaceholder"] = "目标桌面",
        ["Desktop.AddToDesktop"] = "添加到该桌面",
        ["Desktop.AddToDesktopTooltip"] = "保留原桌面的图标，另加一份到目标桌面",
        ["Desktop.KeepOnlyHere"] = "仅保留在该桌面",
        ["Desktop.KeepOnlyHereTooltip"] = "移除其他桌面上的同名副本，操作前会再次确认",
        ["Desktop.MoveUpTooltip"] = "上移排序（单选）",
        ["Desktop.MoveUpName"] = "上移排序",
        ["Desktop.MoveDownTooltip"] = "下移排序（单选）",
        ["Desktop.MoveDownName"] = "下移排序",
        ["Desktop.DeleteTooltip"] = "从当前桌面删除（Ctrl+Z 可撤销）",
        ["Desktop.DeleteName"] = "从当前桌面删除",
        ["Desktop.ClearSelectionTooltip"] = "取消选择",
        ["Desktop.DropOverlay"] = "松开鼠标将文件添加到当前桌面",
        ["Desktop.DragCaption"] = "加入当前桌面",
        ["Desktop.EmptyTitle"] = "当前桌面还没有图标",
        ["Desktop.EmptySubtitle"] = "点击上方“添加图标”或直接把文件拖到这里",
        ["Desktop.NoMatchTitle"] = "没有匹配的图标",
        ["Desktop.NoMatchSubtitle"] = "未找到包含“{0}”的图标",
        ["Desktop.ClearSearch"] = "清除搜索",
        ["Desktop.SwitchDesktopTitle"] = "切换桌面",
        ["Desktop.DesktopCountBadge"] = "共 {0} 个",
        ["Desktop.ShowCurrentIcons"] = "显示当前桌面图标",
        ["Desktop.ShowCurrentIconsHint"] = "隐藏后可随时恢复",
        ["Desktop.ShortcutSwitch"] = "切换桌面",
        ["Desktop.ShortcutToggle"] = "显隐图标",
        ["Desktop.ShortcutCustom"] = "自定义",
        ["Desktop.Status.AddedMultiple"] = "已添加 {0} 个图标到当前桌面",
        ["Desktop.Status.AddedSingle"] = "已添加图标到当前桌面",
        ["Desktop.Status.RemovedAll"] = "已删除{0}（Ctrl+Z 可撤销）",
        ["Desktop.Status.RemovedPartial"] = "已删除 {0} 项，{1} 项未删除，请核对当前桌面和文件状态",
        ["Desktop.Status.Refreshed"] = "已刷新当前桌面图标",
        ["Desktop.Status.MovedUp"] = "已上移",
        ["Desktop.Status.MovedDown"] = "已下移",
        ["Desktop.Status.SelectTarget"] = "请先选择目标桌面",
        ["Desktop.Status.AlreadyOnTarget"] = "当前就在该桌面",
        ["Desktop.Status.AddFailed"] = "添加图标失败，请检查文件是否被占用",

        // IconDesktopActions
        ["Actions.SubjectSingle"] = "「{0}」",
        ["Actions.SubjectMultiple"] = "这 {0} 个图标",
        ["Actions.KeepOnlyTitle"] = "仅保留在“{0}”？",
        ["Actions.KeepOnlyContent"] = "{0}将只保留在“{1}”。其他桌面上对应的文件或快捷方式副本也会被移除，无法用 Ctrl+Z 撤销。\n\n想保留原来的副本，请取消后选择“添加到该桌面”。",
        ["Actions.KeepOnlyConfirm"] = "仅保留",
        ["Actions.DesktopChanged"] = "桌面已变化，已停止整理。已完成 {0} 项，请重新选择桌面",
        ["Actions.KeptOnlyResult"] = "已将 {0} 个图标仅保留在“{1}”",
        ["Actions.AddedResult"] = "已添加 {0} 个图标到“{1}”",
        ["Actions.SkippedExisting"] = "目标已有 {0} 项，已跳过",
        ["Actions.ConflictsSkipped"] = "{0} 项同名冲突、被占用或无法读取，已保留原文件",
        ["Actions.FailedItems"] = "{0} 项未完成，请检查文件和权限",

        // IconLibraryTab
        ["Library.Title"] = "图标库",
        ["Library.CountTotal"] = "共 {0} 项",
        ["Library.CountFiltered"] = "{0} / {1} 项",
        ["Library.SearchPlaceholder"] = "搜索图标或桌面",
        ["Library.FilterAll"] = "全部",
        ["Library.FilterUser"] = "用户",
        ["Library.FilterPublic"] = "公共",
        ["Library.MultiSelectTooltip"] = "开启/关闭复选框多选",
        ["Library.SelectionSyncing"] = "正在同步…",
        ["Library.SelectionHint"] = "选择图标批量整理",
        ["Library.SelectionWithExisting"] = "已选 {0} · 已有 {1}",
        ["Library.ChooseDesktopPlaceholder"] = "选择桌面",
        ["Library.AddFromLibraryTooltip"] = "复制到所选桌面，跳过已有图标，保留其他桌面的副本",
        ["Library.ColName"] = "图标名称",
        ["Library.ColDesktops"] = "所在桌面",
        ["Library.ColOrigin"] = "来源",
        ["Library.ColCurrentDesktop"] = "当前桌面",
        ["Library.AlreadyAdded"] = "已有",
        ["Library.Add"] = "添加",
        ["Library.QuickAddTooltip"] = "添加到当前桌面，保留其他桌面的图标",
        ["Library.QuickAddName"] = "添加到当前桌面",
        ["Library.AlreadyOnCurrentTooltip"] = "当前桌面已有",
        ["Library.EmptyTitle"] = "还没有可用图标",
        ["Library.EmptySubtitle"] = "在“桌面管理”添加图标或直接拖入文件后会在此汇总",
        ["Library.NoMatchSubtitle"] = "尝试更换关键词或切换回“全部”来源筛选",
        ["Library.ClearFilters"] = "清除搜索与筛选",
        ["Library.TooltipDetails"] = "{0} · {1}\n所在桌面：{2}{3}\n{4}",
        ["Library.TooltipOtherDesktopIds"] = "\n其他桌面编号：{0}",
        ["Library.OtherDesktopCount"] = "{0}（{1} 个）",

        // WallpaperTab
        ["Wallpaper.Title"] = "桌面壁纸",
        ["Wallpaper.Subtitle"] = "为每个桌面选择静态或动态壁纸",
        ["Wallpaper.SwitchWithDesktop"] = "静态与 Bing 随桌面切换",
        ["Wallpaper.SwitchWithDesktopName"] = "静态和 Bing 壁纸随桌面切换",
        ["Wallpaper.HeroPlaceholder"] = "使用系统默认壁纸",
        ["Wallpaper.HeroNoPreview"] = "暂无缩略图预览",
        ["Wallpaper.HeroDesktopLabel"] = "{0} · 当前生效壁纸",
        ["Wallpaper.HeroLabelNone"] = "{0} · 当前壁纸",
        ["Wallpaper.HeroLabelStaticDisabled"] = "{0} · 已选静态壁纸（同步已关闭）",
        ["Wallpaper.HeroDefaultBadge"] = "系统默认",
        ["Wallpaper.HeroDefaultTitle"] = "未设置独立壁纸",
        ["Wallpaper.HeroDefaultPath"] = "从下方壁纸库选择，或点击“选择本地图片…”为当前桌面设定壁纸",
        ["Wallpaper.PickLocal"] = "选择本地图片…",
        ["Wallpaper.ClearCurrent"] = "清除当前壁纸",
        ["Wallpaper.SourceSystem"] = "系统壁纸",
        ["Wallpaper.SourceWe"] = "Wallpaper Engine",
        ["Wallpaper.SourceLively"] = "Lively Wallpaper",
        ["Wallpaper.SourceFrameRust"] = "frame-rust",
        ["Wallpaper.SourceBing"] = "Bing 每日壁纸",
        ["Wallpaper.ActiveTileTooltip"] = "当前桌面正在使用",
        ["Wallpaper.SystemHint"] = "点击任意壁纸，立即应用到当前虚拟桌面",
        ["Wallpaper.SystemScanning"] = "正在扫描系统壁纸…",
        ["Wallpaper.Detecting"] = "正在检测安装…",
        ["Wallpaper.SystemEmptyTitle"] = "未扫描到系统壁纸",
        ["Wallpaper.SystemEmptySubtitle"] = "可点击上方“选择本地图片…”手动指定当前桌面壁纸",
        ["Wallpaper.WeSyncTitle"] = "Wallpaper Engine 同步",
        ["Wallpaper.WeSyncName"] = "启用 Wallpaper Engine 同步",
        ["Wallpaper.WeClear"] = "清除当前桌面 WE 壁纸",
        ["Wallpaper.WeScanning"] = "正在扫描 Wallpaper Engine 壁纸库…",
        ["Wallpaper.WeNotDetected"] = "未检测到安装（Steam AppID 431960）",
        ["Wallpaper.WeInstalled"] = "已安装：{0}",
        ["Wallpaper.WeEmptyTitle"] = "未检测到 Wallpaper Engine",
        ["Wallpaper.WeEmptySubtitle"] = "安装 Steam 版 Wallpaper Engine（AppID 431960）后可自动扫描并按桌面同步动态壁纸",
        ["Wallpaper.WeNoItemsTitle"] = "已安装但未扫描到壁纸",
        ["Wallpaper.WeNoItemsSubtitle"] = "请确认已在 Steam 创意工坊订阅或下载壁纸后刷新",
        ["Wallpaper.LivelySyncTitle"] = "Lively Wallpaper 同步",
        ["Wallpaper.LivelySyncName"] = "启用 Lively Wallpaper 同步",
        ["Wallpaper.LivelyClear"] = "清除当前桌面 Lively 壁纸",
        ["Wallpaper.LivelyScanning"] = "正在扫描 Lively Wallpaper 壁纸库…",
        ["Wallpaper.LivelyNotDetected"] = "未检测到安装（开源免费：rocksdanister.com/lively）",
        ["Wallpaper.LivelyInstalled"] = "已安装：{0}",
        ["Wallpaper.LivelyEmptyTitle"] = "未检测到 Lively Wallpaper",
        ["Wallpaper.LivelyEmptySubtitle"] = "安装开源免费的 Lively Wallpaper 后即可按虚拟桌面自动切换动态壁纸",
        ["Wallpaper.LivelyNoItemsTitle"] = "已安装但未扫描到壁纸",
        ["Wallpaper.LivelyNoItemsSubtitle"] = "请在 Lively Wallpaper 中添加壁纸后刷新",
        ["Wallpaper.FrameRustSyncTitle"] = "frame-rust 同步",
        ["Wallpaper.BingFetch"] = "拉取最新壁纸",
        ["Wallpaper.FrameRustSyncName"] = "启用 frame-rust 同步",
        ["Wallpaper.BingReady"] = "已就绪",
        ["Wallpaper.FrameRustClear"] = "清除当前桌面 frame-rust 壁纸",
        ["Wallpaper.BingFetching"] = "正在拉取最近 Bing 每日壁纸…",
        ["Wallpaper.FrameRustScanning"] = "正在扫描 frame-rust 壁纸库…",
        ["Wallpaper.BingCacheHint"] = "缓存目录：{0}",
        ["Wallpaper.FrameRustNotDetected"] = "未检测到安装（开源免费：github.com/aliumutidiz/frame-rust）",
        ["Wallpaper.BingErrorTitle"] = "拉取 Bing 壁纸失败",
        ["Wallpaper.FrameRustInstalled"] = "已安装：{0}",
        ["Wallpaper.BingErrorMessage"] = "{0}。请检查网络连接后点击右侧重试。",
        ["Wallpaper.FrameRustEmptyTitle"] = "未检测到 frame-rust",
        ["Wallpaper.BingCachedCount"] = "本地已缓存 {0} 张壁纸",
        ["Wallpaper.FrameRustEmptySubtitle"] = "安装开源免费的 frame-rust 后即可按虚拟桌面自动切换动态壁纸",
        ["Wallpaper.BingNoCache"] = "暂无本地缓存",
        ["Wallpaper.BingScanning"] = "正在读取本地缓存…",
        ["Wallpaper.FrameRustNoItemsTitle"] = "已安装但未扫描到壁纸",
        ["Wallpaper.BingCachedFallback"] = "已展示本地缓存（最近拉取失败）",
        ["Wallpaper.FrameRustNoItemsSubtitle"] = "请在 frame-rust 导入壁纸或配置额外壁纸目录后刷新",
        ["Wallpaper.BingFetchFailed"] = "拉取失败",
        ["Wallpaper.BingImageDownloadFailed"] = "壁纸图片下载失败",
        ["Wallpaper.BingEmptyTitle"] = "本地还没有 Bing 壁纸缓存",
        ["Wallpaper.BingEmptySubtitle"] = "点击上方“拉取最新壁纸”下载最近两周的高清每日壁纸",
        ["Wallpaper.Status.WeCleared"] = "已清除当前桌面 WE 壁纸",
        ["Wallpaper.Status.LivelyCleared"] = "已清除当前桌面 Lively 壁纸",
        ["Wallpaper.Status.FrameRustCleared"] = "已清除当前桌面 frame-rust 壁纸",
        ["Wallpaper.Status.StaticCleared"] = "已清除当前桌面壁纸",
        ["Wallpaper.Status.ApplyFailed"] = "壁纸应用失败，已保留当前生效壁纸",
        ["Wallpaper.Status.StaticSet"] = "已将壁纸设到当前桌面：{0}",
        ["Wallpaper.Status.WeSet"] = "WE 壁纸已设到当前桌面：{0}",
        ["Wallpaper.Status.LivelySet"] = "Lively 壁纸已设到当前桌面：{0}",
        ["Wallpaper.Status.FrameRustSet"] = "frame-rust 壁纸已设到当前桌面：{0}",
        ["Wallpaper.Status.BingFailed"] = "拉取 Bing 壁纸失败，请检查网络",
        ["Wallpaper.Status.BingFetched"] = "已拉取 {0} 张 Bing 壁纸",
        ["Wallpaper.HeroBadge.Bing"] = "Bing 壁纸",
        ["Wallpaper.HeroBadge.Static"] = "静态壁纸",
        ["Wallpaper.HeroBadge.Custom"] = "自定义壁纸",
        ["Wallpaper.OpenDialogTitle"] = "选择桌面壁纸",
        ["Wallpaper.OpenDialogFilter"] = "图片文件\0*.jpg;*.jpeg;*.png;*.bmp;*.webp\0所有文件\0*.*\0\0",
        ["Wallpaper.SourceCustom"] = "自定义壁纸",
        ["Wallpaper.CustomImport"] = "导入壁纸…",
        ["Wallpaper.CustomHint"] = "把本地图片导入壁纸库，可多次选用；保存位置：{0}",
        ["Wallpaper.CustomScanning"] = "正在读取自定义壁纸…",
        ["Wallpaper.CustomEmptyTitle"] = "还没有自定义壁纸",
        ["Wallpaper.CustomEmptySubtitle"] = "点击上方“导入壁纸…”选择本地图片（支持 JPG / PNG / BMP / WebP），也可直接把图片拖到这里",
        ["Wallpaper.CustomCount"] = "已导入 {0} 张自定义壁纸",
        ["Wallpaper.CustomDeleteTooltip"] = "从壁纸库删除",
        ["Wallpaper.CustomDeleteTitle"] = "删除自定义壁纸？",
        ["Wallpaper.CustomDeleteContent"] = "将从壁纸库删除“{0}”{1}。此操作不可撤销。",
        ["Wallpaper.CustomDeleteInUse"] = "，并清除正在使用它的 {0} 个桌面壁纸",
        ["Wallpaper.CustomDeleteConfirm"] = "删除",
        ["Wallpaper.ImportDialogTitle"] = "选择要导入的壁纸图片（可多选）",
        ["Wallpaper.DragCaption"] = "松开以导入到自定义壁纸库",
        ["Wallpaper.Status.CustomImported"] = "已导入 {0} 张壁纸，并已将第一张应用到当前桌面",
        ["Wallpaper.Status.CustomImportedOnly"] = "已导入 {0} 张壁纸，点击卡片即可设为当前桌面壁纸",
        ["Wallpaper.Status.CustomImportSkipped"] = "（跳过 {0} 个无效或过大的文件）",
        ["Wallpaper.Status.CustomImportFailed"] = "未导入任何图片，请选择 JPG / PNG / BMP / WebP 图片",
        ["Wallpaper.Status.CustomDeleted"] = "已从自定义壁纸库删除",
        ["Wallpaper.Status.CustomDeleteFailed"] = "删除自定义壁纸失败，请稍后重试",

        // SettingsTab
        ["Settings.Title"] = "设置与关于",
        ["Settings.Section.Status"] = "运行状态",
        ["Settings.VdInterface"] = "虚拟桌面接口",
        ["Settings.VdOkPill"] = "接口正常",
        ["Settings.VdErrorPill"] = "接口受限",
        ["Settings.VdProbing"] = "正在检测虚拟桌面支持状态…",
        ["Settings.VdOkDetail"] = "{0}（Build {1}）· 虚拟桌面接口支持正常",
        ["Settings.VdErrorDetail"] = "{0}（Build {1}）· 虚拟桌面不可用：{2}",
        ["Settings.Section.General"] = "常规与外观",
        ["Settings.AutoStart"] = "开机自动启动",
        ["Settings.AutoStartCaption"] = "登录后静默驻留系统托盘，自动接管分桌面图标与壁纸",
        ["Settings.AutoStartQuerying"] = "正在查询计划任务自启状态…",
        ["Settings.AutoStartQueryFailed"] = "查询计划任务状态失败，可手动切换重试",
        ["Settings.AutoStartToggleFailed"] = "修改开机自启失败，请检查权限",
        ["Settings.AutoStartEnabled"] = "已开启开机自动启动",
        ["Settings.AutoStartDisabled"] = "已关闭开机自动启动",
        ["Settings.Theme"] = "应用主题",
        ["Settings.ThemeCaption"] = "选择窗口配色模式，立即生效并自动保存",
        ["Settings.ThemeSystem"] = "跟随系统",
        ["Settings.ThemeLight"] = "浅色",
        ["Settings.ThemeDark"] = "深色",
        ["Settings.Language"] = "应用语言",
        ["Settings.LanguageCaption"] = "切换界面显示语言，立即生效并自动保存",
        ["Settings.LanguageSystem"] = "跟随系统",
        ["Settings.Section.Hotkeys"] = "全局快捷键",
        ["Settings.OpenConfigFolder"] = "打开配置目录",
        ["Settings.HotkeysHint"] = "点击右侧快捷键即可录制新的组合键，保存后立即生效并写入配置。冲突的快捷键会标注“已被占用”。",
        ["Settings.HotkeyConflicted"] = "已被占用",
        ["Settings.HotkeyCustomized"] = "自定义",
        ["Settings.HotkeyEditTooltip"] = "点击修改“{0}”的快捷键",
        ["Settings.HotkeyChanged"] = "已更新“{0}”的快捷键为 {1}",
        ["Settings.HotkeyUnavailable"] = "当前无法修改快捷键，请稍后重试。",
        ["Settings.HotkeyRestoreDefault"] = "恢复默认",
        ["Settings.HotkeySave"] = "保存",
        ["Settings.HotkeyDialog.Title"] = "修改快捷键",
        ["Settings.HotkeyDialog.Header"] = "为“{0}”录制新的快捷键",
        ["Settings.HotkeyDialog.Hint"] = "点击下方输入框后直接按下新的组合键，录制期间全局快捷键会暂时挂起。需包含 Ctrl、Alt 或 Win 修饰键，或使用 F1–F24 功能键；按 Enter 保存、Esc 取消。单独按 Win 键可能被系统开始菜单截获，请按住 Win 再按主键（如 Win+K）。部分系统保留组合键（如 Win+L）无法注册。",
        ["Settings.HotkeyDialog.PressKeys"] = "请按下快捷键…",
        ["Settings.HotkeyDialog.NeedModifier"] = "快捷键需包含 Ctrl、Alt 或 Win 修饰键，或改用 F1–F24 功能键。",
        ["Settings.HotkeyDialog.UnsupportedKey"] = "不支持将该按键设为全局快捷键，请换一个按键。",
        ["Settings.HotkeyDialog.Duplicate"] = "与“{0}”的快捷键冲突，请换一个组合。",
        ["Settings.HotkeyDialog.RegisterFailed"] = "快捷键 {0} 注册失败，可能已被其他程序占用；已保留原快捷键。",
        ["Settings.Hotkey.SwitchToDesktop"] = "切换到桌面 {0}",
        ["Settings.Hotkey.Prev"] = "切换到上一个桌面",
        ["Settings.Hotkey.Next"] = "切换到下一个桌面",
        ["Settings.Hotkey.Toggle"] = "显示 / 隐藏桌面图标",
        ["Settings.Section.Diagnostics"] = "诊断与存储",
        ["Settings.Logging"] = "运行日志（排障用）",
        ["Settings.LoggingCaption"] = "记录桌面切换、图标对账与壁纸同步状态到 app.log",
        ["Settings.OpenLogFolder"] = "打开日志目录",
        ["Settings.LogEnabled"] = "已开启运行日志",
        ["Settings.LogDisabled"] = "已关闭运行日志",
        ["Settings.Backup"] = "桌面原始备份",
        ["Settings.BackupDefault"] = "首次运行会自动备份原始桌面（单文件限 50 MB），也可随时点击“立即备份”",
        ["Settings.BackupNow"] = "立即备份",
        ["Settings.BackupRunning"] = "正在备份…",
        ["Settings.NoAutoBackupYet"] = "还没有可打开的操作快照",
        ["Settings.OpenBackupFolder"] = "打开备份目录",
        ["Settings.BackupKindInitial"] = "首次自动备份",
        ["Settings.BackupKindManual"] = "手动备份",
        ["Settings.BackupSkippedSuffix"] = "，跳过 {0} 个大文件",
        ["Settings.BackupSummary"] = "最近备份：{0}（{1}，{2} 个文件{3} · 共 {4} 份）",
        ["Settings.BackupSuccess"] = "已备份当前桌面 {0} 个文件{1}",
        ["Settings.BackupSuccessSkipped"] = "（跳过 {0} 个超过 50 MB 的文件）",
        ["Settings.BackupFailed"] = "备份失败，请查看日志",
        ["Settings.AutoBackupDefault"] = "每次添加、删除或整理图标前自动保存最新恢复快照",
        ["Settings.AutoBackupSummary"] = "最新操作快照：{0}，{1} 个文件（仅保留最新快照）",
        ["Settings.OpenLatestAutoBackup"] = "打开最新操作快照",
        ["Settings.EnvExpander"] = "环境与存储路径详情",
        ["Settings.DisplayProfile"] = "当前屏幕档位",
        ["Settings.IconStorage"] = "图标分组存储",
        ["Settings.Section.About"] = "关于与更新",
        ["Settings.AboutCaption"] = "查看当前版本并检查更新",
        ["Settings.CheckUpdate"] = "检查更新",
        ["Settings.InstallUpdate"] = "下载并安装",
        ["Settings.DirNotFound"] = "目录不存在：{0}",
        ["Settings.OpenDirFailed"] = "打开目录失败",

        // AppHost / Update
        ["Update.Checking"] = "正在检查更新…",
        ["Update.CheckFailedOrLatest"] = "检查失败或已是最新，请稍后重试",
        ["Update.Available"] = "发现新版本 v{0}，可立即下载并安装",
        ["Update.UpToDate"] = "当前已是最新版本",
        ["Update.CheckFailed"] = "检查失败，请稍后重试",
        ["Update.Downloading"] = "正在下载更新包…",
        ["Update.DownloadFailed"] = "下载或校验失败，请稍后重试",
        ["Update.Installing"] = "下载完成，正在安装并重启…",
        ["Update.RestartTitle"] = "正在更新 PerDesktopIcons",
        ["Update.RestartNotice"] = "更新即将开始。点击“确定”后会继续安装并自动重启，随后可能弹出用户账户控制（UAC）提示，请选择“是”。",
        ["Update.InstallFailed"] = "安装失败，请稍后重试",
        ["AppHost.PickIconTitle"] = "选择要添加的图标",
        ["AppHost.PickIconFilter"] = "快捷方式和程序\0*.lnk;*.exe;*.url\0所有文件\0*.*\0\0",
    };

    private static readonly Dictionary<string, string> EnUs = new(StringComparer.Ordinal)
    {
        // Common / Units
        ["Common.On"] = "On",
        ["Common.Off"] = "Off",
        ["Common.Enabled"] = "On",
        ["Common.Disabled"] = "Off",
        ["Common.User"] = "User",
        ["Common.Public"] = "Public",
        ["Common.UserDesktop"] = "User Desktop",
        ["Common.PublicDesktop"] = "Public Desktop",
        ["Common.DesktopIndex"] = "Desktop {0}",
        ["Common.CountItems"] = "{0}",
        ["Common.DesktopCurrentSuffix"] = "{0} (Current)",
        ["Common.SelectAll"] = "Select All",
        ["Common.DeselectAll"] = "Deselect All",
        ["Common.Retry"] = "Retry",
        ["Common.Cancel"] = "Cancel",
        ["Common.UnknownDesktop"] = "Unknown Desktop",
        ["Common.OtherDesktop"] = "Other Desktop",

        // TrayHost
        ["Tray.Tooltip"] = "PerDesktopIcons - Per-Desktop Icons",
        ["Tray.Settings"] = "Settings…",
        ["Tray.ToggleIcons"] = "Show / Hide Desktop Icons",
        ["Tray.SwitchDesktop"] = "Switch Desktop",
        ["Tray.OpenFolders"] = "Open Desktop Folders",
        ["Tray.Exit"] = "Exit",

        // MainWindow
        ["Main.Nav.Desktop"] = "Desktops",
        ["Main.Nav.Library"] = "Icon Library",
        ["Main.Nav.Wallpaper"] = "Wallpapers",
        ["Main.Nav.Settings"] = "Settings & About",
        ["Main.QuickSwitch.AutoName"] = "Quick switch virtual desktop",
        ["Main.QuickSwitch.Tooltip"] = "Click to switch virtual desktops or toggle desktop icons",
        ["Main.QuickSwitch.Header"] = "Switch Virtual Desktop",
        ["Main.QuickSwitch.ShowIcons"] = "Show Desktop Icons",
        ["Main.QuickSwitch.ShowIconsHint"] = "Shortcut {0}",
        ["Main.QuickSwitch.StatusRestricted"] = "{0} · Limited",
        ["Main.QuickSwitch.DisplayProfile"] = "Display: {0}",
        ["Main.TitleUpdate.NewVersion"] = "Update v{0}",
        ["Main.TitleUpdate.Updating"] = "Updating {0}%",
        ["Main.TitleUpdate.AutoName"] = "View available update",
        ["Main.SupportError.Title"] = "Virtual desktop interface unavailable",
        ["Main.SupportError.Message"] = "OS: {0} (Build {1}) | {2}. Per-desktop features are limited on this build.",
        ["Main.ServiceError.Title"] = "Desktop icon service failed to start",
        ["Main.ServiceError.Message"] = "Running in tray/settings-only mode without desktop icon management. Check the runtime log and restart the app.",
        ["Main.OneDrive.Title"] = "Desktop is inside a OneDrive-synced folder",
        ["Main.OneDrive.Message"] = "Switching virtual desktops frequently moves desktop files, which may trigger OneDrive sync loops or conflict copies. Consider disabling Desktop backup in OneDrive settings.",
        ["Main.HotkeyWarning.Title"] = "Some global hotkeys are already in use",
        ["Main.HotkeyWarning.Action"] = "View Hotkeys",
        ["Main.HotkeyWarning.Message"] = "Failed to register hotkeys: {0}",
        ["Main.SwitchingDesktop"] = "Switching to Desktop {0} and syncing icons…",
        ["Main.OrganizeInterrupted"] = "Operation interrupted; please refresh and check your icons",
        ["Main.Status.IconsShown"] = "Desktop icons shown",
        ["Main.Status.IconsHidden"] = "Desktop icons hidden",
        ["Main.Status.UndoSuccess"] = "Undid last deletion",
        ["Main.Status.UndoFailed"] = "Undo failed; please check file status",

        // DesktopIconsTab
        ["Desktop.Title"] = "Desktops",
        ["Desktop.SearchPlaceholder"] = "Search icons on current desktop",
        ["Desktop.ViewList"] = "List View",
        ["Desktop.ViewGrid"] = "Grid View",
        ["Desktop.MultiSelectTooltip"] = "Toggle checkbox multi-select (Ctrl/Shift also works)",
        ["Desktop.MultiSelectName"] = "Multi-select mode",
        ["Desktop.UndoTooltip"] = "Undo last deletion (Ctrl+Z)",
        ["Desktop.UndoName"] = "Undo last deletion",
        ["Desktop.RefreshTooltip"] = "Refresh current desktop state",
        ["Desktop.RefreshName"] = "Refresh current desktop state",
        ["Desktop.AddIcon"] = "Add Icon",
        ["Desktop.BrowseIconLibrary"] = "Add from Icon Library",
        ["Desktop.BrowseIconLibraryTooltip"] = "Choose an icon from another desktop and add it here",
        ["Desktop.CurrentDesktop"] = "Current Desktop",
        ["Desktop.VirtualDesktop"] = "Virtual Desktop",
        ["Desktop.CountUnit"] = "icons",
        ["Desktop.CountUnitFiltered"] = "/ {0} icons",
        ["Desktop.IdleHint"] = "Drop files to add; Ctrl or Shift to multi-select",
        ["Desktop.SyncingDefault"] = "Syncing current desktop icons…",
        ["Desktop.SelectedCount"] = "{0} selected",
        ["Desktop.Organizing"] = "Organizing…",
        ["Desktop.Deleting"] = "Deleting…",
        ["Desktop.TargetDesktopPlaceholder"] = "Target desktop",
        ["Desktop.AddToDesktop"] = "Add to Desktop",
        ["Desktop.AddToDesktopTooltip"] = "Keep icons on the current desktop and copy to the target desktop",
        ["Desktop.KeepOnlyHere"] = "Keep Only Here",
        ["Desktop.KeepOnlyHereTooltip"] = "Remove copies from other desktops (asks for confirmation)",
        ["Desktop.MoveUpTooltip"] = "Move up (single selection)",
        ["Desktop.MoveUpName"] = "Move up",
        ["Desktop.MoveDownTooltip"] = "Move down (single selection)",
        ["Desktop.MoveDownName"] = "Move down",
        ["Desktop.DeleteTooltip"] = "Remove from current desktop (Ctrl+Z to undo)",
        ["Desktop.DeleteName"] = "Remove from current desktop",
        ["Desktop.ClearSelectionTooltip"] = "Clear selection",
        ["Desktop.DropOverlay"] = "Release to add files to the current desktop",
        ["Desktop.DragCaption"] = "Add to current desktop",
        ["Desktop.EmptyTitle"] = "No icons on this desktop yet",
        ["Desktop.EmptySubtitle"] = "Click \"Add Icon\" above or drag and drop files here",
        ["Desktop.NoMatchTitle"] = "No matching icons",
        ["Desktop.NoMatchSubtitle"] = "No icons found matching \"{0}\"",
        ["Desktop.ClearSearch"] = "Clear Search",
        ["Desktop.SwitchDesktopTitle"] = "Switch Desktop",
        ["Desktop.DesktopCountBadge"] = "{0} total",
        ["Desktop.ShowCurrentIcons"] = "Show Desktop Icons",
        ["Desktop.ShowCurrentIconsHint"] = "Can be restored anytime",
        ["Desktop.ShortcutSwitch"] = "Switch",
        ["Desktop.ShortcutToggle"] = "Toggle Icons",
        ["Desktop.ShortcutCustom"] = "Custom",
        ["Desktop.Status.AddedMultiple"] = "Added {0} icons to current desktop",
        ["Desktop.Status.AddedSingle"] = "Added icon to current desktop",
        ["Desktop.Status.RemovedAll"] = "Removed {0} (Ctrl+Z to undo)",
        ["Desktop.Status.RemovedPartial"] = "Removed {0} items; {1} could not be removed. Please check file status.",
        ["Desktop.Status.Refreshed"] = "Refreshed current desktop icons",
        ["Desktop.Status.MovedUp"] = "Moved up",
        ["Desktop.Status.MovedDown"] = "Moved down",
        ["Desktop.Status.SelectTarget"] = "Please select a target desktop first",
        ["Desktop.Status.AlreadyOnTarget"] = "Already on that desktop",
        ["Desktop.Status.AddFailed"] = "Failed to add icon. Check whether the file is in use.",

        // IconDesktopActions
        ["Actions.SubjectSingle"] = "\"{0}\"",
        ["Actions.SubjectMultiple"] = "these {0} icons",
        ["Actions.KeepOnlyTitle"] = "Keep only on \"{0}\"?",
        ["Actions.KeepOnlyContent"] = "{0} will only be kept on \"{1}\". Copies on other desktops will be removed and cannot be undone with Ctrl+Z.\n\nTo keep existing copies, cancel and choose \"Add to Desktop\".",
        ["Actions.KeepOnlyConfirm"] = "Keep Only Here",
        ["Actions.DesktopChanged"] = "Desktops changed; operation stopped after {0} items. Please select a desktop again.",
        ["Actions.KeptOnlyResult"] = "Kept {0} icons only on \"{1}\"",
        ["Actions.AddedResult"] = "Added {0} icons to \"{1}\"",
        ["Actions.SkippedExisting"] = "{0} already on target (skipped)",
        ["Actions.ConflictsSkipped"] = "{0} skipped due to name conflict, lock, or read error",
        ["Actions.FailedItems"] = "{0} failed; please check files and permissions",

        // IconLibraryTab
        ["Library.Title"] = "Icon Library",
        ["Library.CountTotal"] = "{0} items",
        ["Library.CountFiltered"] = "{0} / {1}",
        ["Library.SearchPlaceholder"] = "Search icons or desktops",
        ["Library.FilterAll"] = "All",
        ["Library.FilterUser"] = "User",
        ["Library.FilterPublic"] = "Public",
        ["Library.MultiSelectTooltip"] = "Toggle checkbox multi-select",
        ["Library.SelectionSyncing"] = "Syncing…",
        ["Library.SelectionHint"] = "Select icons to organize in bulk",
        ["Library.SelectionWithExisting"] = "{0} selected · {1} existing",
        ["Library.ChooseDesktopPlaceholder"] = "Select desktop",
        ["Library.AddFromLibraryTooltip"] = "Copy to selected desktop, skipping existing items and keeping copies elsewhere",
        ["Library.ColName"] = "Icon Name",
        ["Library.ColDesktops"] = "Desktops",
        ["Library.ColOrigin"] = "Source",
        ["Library.ColCurrentDesktop"] = "Current",
        ["Library.AlreadyAdded"] = "Added",
        ["Library.Add"] = "Add",
        ["Library.QuickAddTooltip"] = "Add to current desktop, keeping copies on other desktops",
        ["Library.QuickAddName"] = "Add to current desktop",
        ["Library.AlreadyOnCurrentTooltip"] = "Already on current desktop",
        ["Library.EmptyTitle"] = "No icons available yet",
        ["Library.EmptySubtitle"] = "Icons added or dropped in Desktops will appear here",
        ["Library.NoMatchSubtitle"] = "Try a different keyword or switch back to the \"All\" filter",
        ["Library.ClearFilters"] = "Clear Search & Filters",
        ["Library.TooltipDetails"] = "{0} · {1}\nDesktops: {2}{3}\n{4}",
        ["Library.TooltipOtherDesktopIds"] = "\nOther desktop IDs: {0}",
        ["Library.OtherDesktopCount"] = "{0} ({1})",

        // WallpaperTab
        ["Wallpaper.Title"] = "Wallpapers",
        ["Wallpaper.Subtitle"] = "Choose a static or dynamic wallpaper for each desktop",
        ["Wallpaper.SwitchWithDesktop"] = "Switch Static & Bing with desktop",
        ["Wallpaper.SwitchWithDesktopName"] = "Switch Static and Bing wallpapers with desktop",
        ["Wallpaper.HeroPlaceholder"] = "Using system default wallpaper",
        ["Wallpaper.HeroNoPreview"] = "No thumbnail preview",
        ["Wallpaper.HeroDesktopLabel"] = "{0} · Active Wallpaper",
        ["Wallpaper.HeroLabelNone"] = "{0} · Current Wallpaper",
        ["Wallpaper.HeroLabelStaticDisabled"] = "{0} · Static Selected (Sync Off)",
        ["Wallpaper.HeroDefaultBadge"] = "System Default",
        ["Wallpaper.HeroDefaultTitle"] = "No custom wallpaper set",
        ["Wallpaper.HeroDefaultPath"] = "Pick from the gallery below, or click \"Choose Local Image…\" for this desktop",
        ["Wallpaper.PickLocal"] = "Choose Local Image…",
        ["Wallpaper.ClearCurrent"] = "Clear Wallpaper",
        ["Wallpaper.SourceSystem"] = "System",
        ["Wallpaper.SourceWe"] = "Wallpaper Engine",
        ["Wallpaper.SourceLively"] = "Lively Wallpaper",
        ["Wallpaper.SourceFrameRust"] = "frame-rust",
        ["Wallpaper.SourceBing"] = "Bing Daily",
        ["Wallpaper.ActiveTileTooltip"] = "Currently active on this desktop",
        ["Wallpaper.SystemHint"] = "Click any wallpaper to apply it to the current virtual desktop",
        ["Wallpaper.SystemScanning"] = "Scanning system wallpapers…",
        ["Wallpaper.Detecting"] = "Detecting installation...",
        ["Wallpaper.SystemEmptyTitle"] = "No system wallpapers found",
        ["Wallpaper.SystemEmptySubtitle"] = "Click \"Choose Local Image…\" above to pick a wallpaper manually",
        ["Wallpaper.WeSyncTitle"] = "Wallpaper Engine Sync",
        ["Wallpaper.WeSyncName"] = "Enable Wallpaper Engine sync",
        ["Wallpaper.WeClear"] = "Clear WE Wallpaper",
        ["Wallpaper.WeScanning"] = "Scanning Wallpaper Engine library…",
        ["Wallpaper.WeNotDetected"] = "Not detected (Steam AppID 431960)",
        ["Wallpaper.WeInstalled"] = "Installed: {0}",
        ["Wallpaper.WeEmptyTitle"] = "Wallpaper Engine Not Detected",
        ["Wallpaper.WeEmptySubtitle"] = "Install Steam Wallpaper Engine (AppID 431960) to automatically scan and sync dynamic wallpapers per desktop",
        ["Wallpaper.WeNoItemsTitle"] = "Installed, but no wallpapers found",
        ["Wallpaper.WeNoItemsSubtitle"] = "Subscribe to or download wallpapers in Steam Workshop, then refresh",
        ["Wallpaper.LivelySyncTitle"] = "Lively Wallpaper Sync",
        ["Wallpaper.LivelySyncName"] = "Enable Lively Wallpaper sync",
        ["Wallpaper.LivelyClear"] = "Clear Lively Wallpaper",
        ["Wallpaper.LivelyScanning"] = "Scanning Lively Wallpaper library…",
        ["Wallpaper.LivelyNotDetected"] = "Not detected (free & open-source: rocksdanister.com/lively)",
        ["Wallpaper.LivelyInstalled"] = "Installed: {0}",
        ["Wallpaper.LivelyEmptyTitle"] = "Lively Wallpaper Not Detected",
        ["Wallpaper.LivelyEmptySubtitle"] = "Install free open-source Lively Wallpaper to switch dynamic wallpapers per virtual desktop",
        ["Wallpaper.LivelyNoItemsTitle"] = "Installed, but no wallpapers found",
        ["Wallpaper.LivelyNoItemsSubtitle"] = "Add wallpapers in Lively Wallpaper, then refresh",
        ["Wallpaper.FrameRustSyncTitle"] = "frame-rust Sync",
        ["Wallpaper.BingFetch"] = "Fetch Latest",
        ["Wallpaper.FrameRustSyncName"] = "Enable frame-rust sync",
        ["Wallpaper.BingReady"] = "Ready",
        ["Wallpaper.FrameRustClear"] = "Clear frame-rust Wallpaper",
        ["Wallpaper.BingFetching"] = "Fetching recent Bing daily wallpapers…",
        ["Wallpaper.FrameRustScanning"] = "Scanning frame-rust library…",
        ["Wallpaper.BingCacheHint"] = "Cache folder: {0}",
        ["Wallpaper.FrameRustNotDetected"] = "Not detected (free & open-source: github.com/aliumutidiz/frame-rust)",
        ["Wallpaper.BingErrorTitle"] = "Failed to fetch Bing wallpapers",
        ["Wallpaper.FrameRustInstalled"] = "Installed: {0}",
        ["Wallpaper.BingErrorMessage"] = "{0}. Check your network connection and click Retry.",
        ["Wallpaper.FrameRustEmptyTitle"] = "frame-rust Not Detected",
        ["Wallpaper.BingCachedCount"] = "{0} wallpapers cached locally",
        ["Wallpaper.FrameRustEmptySubtitle"] = "Install free open-source frame-rust to switch dynamic wallpapers per virtual desktop",
        ["Wallpaper.BingNoCache"] = "No local cache yet",
        ["Wallpaper.BingScanning"] = "Reading local cache...",
        ["Wallpaper.FrameRustNoItemsTitle"] = "Installed, but no wallpapers found",
        ["Wallpaper.BingCachedFallback"] = "Showing local cache (latest fetch failed)",
        ["Wallpaper.FrameRustNoItemsSubtitle"] = "Import wallpapers or add extra library folders in frame-rust, then refresh",
        ["Wallpaper.BingFetchFailed"] = "Fetch failed",
        ["Wallpaper.BingImageDownloadFailed"] = "Failed to download wallpaper images",
        ["Wallpaper.BingEmptyTitle"] = "No Bing wallpapers cached yet",
        ["Wallpaper.BingEmptySubtitle"] = "Click \"Fetch Latest\" above to download HD daily wallpapers from the past two weeks",
        ["Wallpaper.Status.WeCleared"] = "Cleared Wallpaper Engine wallpaper for this desktop",
        ["Wallpaper.Status.LivelyCleared"] = "Cleared Lively wallpaper for this desktop",
        ["Wallpaper.Status.FrameRustCleared"] = "Cleared frame-rust wallpaper for this desktop",
        ["Wallpaper.Status.StaticCleared"] = "Cleared wallpaper for this desktop",
        ["Wallpaper.Status.ApplyFailed"] = "Failed to apply wallpaper; the current wallpaper was kept",
        ["Wallpaper.Status.StaticSet"] = "Wallpaper set for current desktop: {0}",
        ["Wallpaper.Status.WeSet"] = "WE wallpaper set for current desktop: {0}",
        ["Wallpaper.Status.LivelySet"] = "Lively wallpaper set for current desktop: {0}",
        ["Wallpaper.Status.FrameRustSet"] = "frame-rust wallpaper set for current desktop: {0}",
        ["Wallpaper.Status.BingFailed"] = "Failed to fetch Bing wallpapers; please check your network",
        ["Wallpaper.Status.BingFetched"] = "Fetched {0} Bing wallpapers",
        ["Wallpaper.HeroBadge.Bing"] = "Bing Daily",
        ["Wallpaper.HeroBadge.Static"] = "Static Image",
        ["Wallpaper.HeroBadge.Custom"] = "Custom Wallpaper",
        ["Wallpaper.OpenDialogTitle"] = "Select Desktop Wallpaper",
        ["Wallpaper.OpenDialogFilter"] = "Image Files\0*.jpg;*.jpeg;*.png;*.bmp;*.webp\0All Files\0*.*\0\0",
        ["Wallpaper.SourceCustom"] = "Custom Wallpapers",
        ["Wallpaper.CustomImport"] = "Import Wallpapers…",
        ["Wallpaper.CustomHint"] = "Import local images into your wallpaper library for reuse; stored in {0}",
        ["Wallpaper.CustomScanning"] = "Loading custom wallpapers…",
        ["Wallpaper.CustomEmptyTitle"] = "No custom wallpapers yet",
        ["Wallpaper.CustomEmptySubtitle"] = "Click \"Import Wallpapers…\" above to add local images (JPG / PNG / BMP / WebP), or drop images here",
        ["Wallpaper.CustomCount"] = "{0} custom wallpapers in library",
        ["Wallpaper.CustomDeleteTooltip"] = "Remove from library",
        ["Wallpaper.CustomDeleteTitle"] = "Remove custom wallpaper?",
        ["Wallpaper.CustomDeleteContent"] = "\"{0}\" will be removed from your wallpaper library{1}. This cannot be undone.",
        ["Wallpaper.CustomDeleteInUse"] = " and cleared from {0} desktop(s) using it",
        ["Wallpaper.CustomDeleteConfirm"] = "Remove",
        ["Wallpaper.ImportDialogTitle"] = "Select Wallpaper Images to Import (multiple allowed)",
        ["Wallpaper.DragCaption"] = "Drop to import into custom wallpapers",
        ["Wallpaper.Status.CustomImported"] = "Imported {0} wallpaper(s) and applied the first to this desktop",
        ["Wallpaper.Status.CustomImportedOnly"] = "Imported {0} wallpaper(s); click a tile to apply it to this desktop",
        ["Wallpaper.Status.CustomImportSkipped"] = " (skipped {0} invalid or oversized file(s))",
        ["Wallpaper.Status.CustomImportFailed"] = "Nothing imported; choose JPG / PNG / BMP / WebP images",
        ["Wallpaper.Status.CustomDeleted"] = "Removed from custom wallpapers",
        ["Wallpaper.Status.CustomDeleteFailed"] = "Failed to remove custom wallpaper; please try again",

        // SettingsTab
        ["Settings.Title"] = "Settings & About",
        ["Settings.Section.Status"] = "Runtime Status",
        ["Settings.VdInterface"] = "Virtual Desktop API",
        ["Settings.VdOkPill"] = "Healthy",
        ["Settings.VdErrorPill"] = "Limited",
        ["Settings.VdProbing"] = "Probing virtual desktop support…",
        ["Settings.VdOkDetail"] = "{0} (Build {1}) · Virtual desktop interface is working normally",
        ["Settings.VdErrorDetail"] = "{0} (Build {1}) · Virtual desktop unavailable: {2}",
        ["Settings.Section.General"] = "General & Appearance",
        ["Settings.AutoStart"] = "Run at Startup",
        ["Settings.AutoStartCaption"] = "Stay silently in the system tray at login and manage icons & wallpapers",
        ["Settings.AutoStartQuerying"] = "Checking Task Scheduler auto-start status…",
        ["Settings.AutoStartQueryFailed"] = "Failed to query auto-start status; toggle manually to retry",
        ["Settings.AutoStartToggleFailed"] = "Failed to update auto-start; please check permissions",
        ["Settings.AutoStartEnabled"] = "Auto-start enabled",
        ["Settings.AutoStartDisabled"] = "Auto-start disabled",
        ["Settings.Theme"] = "App Theme",
        ["Settings.ThemeCaption"] = "Choose window color mode; applies immediately and saves automatically",
        ["Settings.ThemeSystem"] = "System",
        ["Settings.ThemeLight"] = "Light",
        ["Settings.ThemeDark"] = "Dark",
        ["Settings.Language"] = "Language",
        ["Settings.LanguageCaption"] = "Switch display language; applies immediately and saves automatically",
        ["Settings.LanguageSystem"] = "System",
        ["Settings.Section.Hotkeys"] = "Global Hotkeys",
        ["Settings.OpenConfigFolder"] = "Open Config Folder",
        ["Settings.HotkeysHint"] = "Click a shortcut on the right to record a new combination; it takes effect and is saved immediately. Conflicting shortcuts are marked \"In Use\".",
        ["Settings.HotkeyConflicted"] = "In Use",
        ["Settings.HotkeyCustomized"] = "Custom",
        ["Settings.HotkeyEditTooltip"] = "Click to change the shortcut for \"{0}\"",
        ["Settings.HotkeyChanged"] = "Updated \"{0}\" shortcut to {1}",
        ["Settings.HotkeyUnavailable"] = "Shortcuts cannot be changed right now. Try again later.",
        ["Settings.HotkeyRestoreDefault"] = "Restore Default",
        ["Settings.HotkeySave"] = "Save",
        ["Settings.HotkeyDialog.Title"] = "Change Shortcut",
        ["Settings.HotkeyDialog.Header"] = "Record a new shortcut for \"{0}\"",
        ["Settings.HotkeyDialog.Hint"] = "Click the box below and press the new key combination. Global shortcuts are paused while recording. Include Ctrl, Alt, or Win, or use a function key (F1-F24); press Enter to save or Esc to cancel. Press and hold Win before the main key (e.g. Win+K) because the Start menu may intercept a standalone Win press. Some system-reserved combinations (such as Win+L) cannot be registered.",
        ["Settings.HotkeyDialog.PressKeys"] = "Press shortcut keys...",
        ["Settings.HotkeyDialog.NeedModifier"] = "Shortcut must include Ctrl, Alt, or Win, or use a function key (F1-F24).",
        ["Settings.HotkeyDialog.UnsupportedKey"] = "This key cannot be used as a global shortcut. Choose another key.",
        ["Settings.HotkeyDialog.Duplicate"] = "Conflicts with the shortcut for \"{0}\". Choose another combination.",
        ["Settings.HotkeyDialog.RegisterFailed"] = "Failed to register {0}; it may be in use by another program. The previous shortcut was kept.",
        ["Settings.Hotkey.SwitchToDesktop"] = "Switch to desktop {0}",
        ["Settings.Hotkey.Prev"] = "Switch to Previous Desktop",
        ["Settings.Hotkey.Next"] = "Switch to Next Desktop",
        ["Settings.Hotkey.Toggle"] = "Show / Hide Desktop Icons",
        ["Settings.Section.Diagnostics"] = "Diagnostics & Storage",
        ["Settings.Logging"] = "Runtime Log (Diagnostics)",
        ["Settings.LoggingCaption"] = "Record desktop switches, icon sync, and wallpaper state to app.log",
        ["Settings.OpenLogFolder"] = "Open Log Folder",
        ["Settings.LogEnabled"] = "Runtime logging enabled",
        ["Settings.LogDisabled"] = "Runtime logging disabled",
        ["Settings.Backup"] = "Original Desktop Backup",
        ["Settings.BackupDefault"] = "Automatically backs up your original desktop on first run (50 MB/file limit), or back up manually anytime",
        ["Settings.BackupNow"] = "Backup Now",
        ["Settings.BackupRunning"] = "Backing up...",
        ["Settings.NoAutoBackupYet"] = "No operation snapshot available yet",
        ["Settings.OpenBackupFolder"] = "Open Backup Folder",
        ["Settings.BackupKindInitial"] = "Initial Auto Backup",
        ["Settings.BackupKindManual"] = "Manual Backup",
        ["Settings.BackupSkippedSuffix"] = ", skipped {0} large files",
        ["Settings.BackupSummary"] = "Latest: {0} ({1}, {2} files{3} · {4} total)",
        ["Settings.BackupSuccess"] = "Backed up {0} desktop files{1}",
        ["Settings.BackupSuccessSkipped"] = " (skipped {0} files over 50 MB)",
        ["Settings.BackupFailed"] = "Backup failed; please check logs",
        ["Settings.AutoBackupDefault"] = "A recovery snapshot is saved before each icon add, remove, or organize operation",
        ["Settings.AutoBackupSummary"] = "Latest operation snapshot: {0}, {1} files (latest snapshot only)",
        ["Settings.OpenLatestAutoBackup"] = "Open Latest Operation Snapshot",
        ["Settings.EnvExpander"] = "Environment & Storage Paths",
        ["Settings.DisplayProfile"] = "Display Profile",
        ["Settings.IconStorage"] = "Icon Group Storage",
        ["Settings.Section.About"] = "About & Updates",
        ["Settings.AboutCaption"] = "View current version and check for updates",
        ["Settings.CheckUpdate"] = "Check for Updates",
        ["Settings.InstallUpdate"] = "Download & Install",
        ["Settings.DirNotFound"] = "Folder does not exist: {0}",
        ["Settings.OpenDirFailed"] = "Failed to open folder",

        // AppHost / Update
        ["Update.Checking"] = "Checking for updates…",
        ["Update.CheckFailedOrLatest"] = "Check failed or already up to date; please try again later",
        ["Update.Available"] = "New version v{0} available—ready to download and install",
        ["Update.UpToDate"] = "You are on the latest version",
        ["Update.CheckFailed"] = "Update check failed; please try again later",
        ["Update.Downloading"] = "Downloading update package…",
        ["Update.DownloadFailed"] = "Download or verification failed; please try again later",
        ["Update.Installing"] = "Download complete, installing and restarting…",
        ["Update.RestartTitle"] = "Updating PerDesktopIcons",
        ["Update.RestartNotice"] = "The update is ready to start. Select OK to continue. The app will restart automatically, and Windows may show a User Account Control (UAC) prompt. Select Yes to continue.",
        ["Update.InstallFailed"] = "Installation failed; please try again later",
        ["AppHost.PickIconTitle"] = "Select Icon to Add",
        ["AppHost.PickIconFilter"] = "Shortcuts & Programs\0*.lnk;*.exe;*.url\0All Files\0*.*\0\0",
    };
}
