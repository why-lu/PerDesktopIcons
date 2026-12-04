# PerDesktopIcons Win11 Fluent UI 重构实现计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 将 PerDesktopIcons 设置窗口重构为原生 Windows 11 Fluent Design（Mica 材质 + 延伸标题栏 + 左侧 NavigationView + 四页卡片化布局 + 独立「设置与关于」页），保持所有现有功能与底层同步逻辑零回归。

**Architecture:** 在 `Models/UiStateMath.cs` 抽离可纯单测的 UI 状态推导逻辑（主题归一化、多源壁纸英雄卡优先级解析、虚拟桌面摘要构建、快捷键冲突表生成），用 `Styles/FluentStyles.xaml` 统一 Win11 语义卡片与徽章令牌，再重构 `DesktopIconsTab`、`IconLibraryTab`、`WallpaperTab`、新增 `SettingsTab`，最后装配到支持 Mica、主题联动与左侧 `NavigationView` 的 `MainWindow` 壳层。

**Tech Stack:** C# (.NET 8), WinUI 3 (`Microsoft.WindowsAppSDK 1.8.260921001`), xUnit (`PerDesktopIcons.Tests`)

**Spec:** [2026-12-04-win11-fluent-ui-redesign-design.md](file:///D:/Projects/PerDesktopIcons/docs/superpowers/specs/2026-12-04-win11-fluent-ui-redesign-design.md)

## Global Constraints

- 目标框架固定为 `net8.0-windows10.0.19041.0`，仅使用已安装的 `Microsoft.WindowsAppSDK 1.8.260921001` 原生控件，**禁止新增任何第三方 UI NuGet 依赖**。
- 不改动 `DesktopIconSyncService`、`IconFileMover`、`WallpaperCoordinator`、`UpdateService`、`TrayHost` 的核心同步与文件搬移逻辑（仅允许在 `DesktopIconSyncService` 新增只读 `GetIconCount(string desktopKey)`，在 `AppConfig` 新增 `AppTheme` 字段）。
- 管理员权限下继续使用 `NativeMethods.ShowOpenFileDialog`，不得替换为 `FileOpenPicker`。
- 颜色全部基于 WinUI 3 `ThemeResource` 语义画刷（`CardBackgroundFillColorDefaultBrush`、`TextFillColorPrimaryBrush`、`SystemFillColorCriticalBrush` 等），确保浅色/深色模式无硬编码冲突。
- 窗口默认尺寸 `1040×720`，最小尺寸 `860×620`；在此区间内工具栏、卡片与列表均不得出现水平裁切。
- 保留 Ctrl+Z 撤销、拖入文件添加、多选跨桌面移动、四源壁纸切换与 SHA-256 自动更新全部能力。

## Review Focus

1. **旧版 `config.json` 缺少 `AppTheme` 或写入非法值（空串/未知大小写）**：`NormalizeAppTheme` 必须安全回退为 `"System"`，启动时不抛异常。
2. **多源壁纸并存或开关关闭**：当 WE 路径已配置但 `EnableWallpaperEngineSync=false` 时，英雄卡必须跳过 WE 回落到已启用的 Lively 或静态/Bing 壁纸；当静态路径位于 Bing 缓存目录时来源徽章应识别为 `Bing 壁纸` 而非普通 `静态壁纸`。
3. **快速切换桌面或无预览文件时英雄卡防错乱**：`PreviewPath` 缺失时安全回退 `FilePath` 或占位态，并支持取消过期异步缩略图加载，防止慢任务把旧桌面壁纸覆盖到新桌面。
4. **当前桌面图标搜索过滤后执行上移/下移或空选操作**：未选中时上下文批量操作条自动隐藏，多选时仅单选允许上/下移，搜索无结果时给出「清除搜索」引导而非假空态。
5. **自定义热键冲突匹配与未知虚拟键码**：`BuildHotkeyDisplayItems` 对默认热键与自定义 `Hotkeys` 字典均能准确匹配 `TrayHost.FailedHotkeys` 标记冲突，且忽略 `<= 0` 的无效键码。

---

## File Structure

- **Create**:
  - `src/PerDesktopIcons/Models/UiStateMath.cs` — 纯 C# UI 状态推导（主题归一化、多源壁纸英雄卡解析、虚拟桌面摘要、快捷键展示项），无 WinUI 依赖，接入 xUnit 测试。
  - `src/PerDesktopIcons/Styles/FluentStyles.xaml` — Win11 卡片、胶囊徽章、区块标题、设置行统一样式字典。
  - `src/PerDesktopIcons/Views/SettingsTab.xaml` & `SettingsTab.xaml.cs` — 独立「设置与关于」页（自启、主题、快捷键与冲突、日志与路径、版本与自动更新）。
  - `tests/PerDesktopIcons.Tests/UiStateMathTests.cs` — 针对 `UiStateMath` 与 5 条 Review Focus 的单元测试。
- **Modify**:
  - `src/PerDesktopIcons/Models/AppConfig.cs` — 新增 `AppTheme` 属性（默认 `"System"`）。
  - `src/PerDesktopIcons/Services/DesktopIconSyncService.cs` — 新增只读 `GetIconCount(string desktopKey)`。
  - `tests/PerDesktopIcons.Tests/PerDesktopIcons.Tests.csproj` — 链接 `UiStateMath.cs`。
  - `src/PerDesktopIcons/App.xaml` — 合并 `Styles/FluentStyles.xaml`。
  - `src/PerDesktopIcons/Views/DesktopIconsTab.xaml` & `.xaml.cs` — 重构工具栏、上下文批量条、图标卡片、虚拟桌面摘要卡与精简右侧栏。
  - `src/PerDesktopIcons/Views/IconLibraryTab.xaml` & `.xaml.cs` — 重构工具栏与带来源/桌面标签的图标库列表。
  - `src/PerDesktopIcons/Views/WallpaperTab.xaml` & `.xaml.cs` — 16:9 英雄预览卡 + `SelectorBar` 4 源切换 + 统一 16:9 缩略图网格 + Bing 自动加载缓存与 `ProgressRing`。
  - `src/PerDesktopIcons/MainWindow.xaml` & `.xaml.cs` — `MicaBackdrop` + 48px 自定义标题栏 + 窗口图标 + `NavigationView`（4 页）+ 更新 `InfoBadge` + 全局 `InfoBar` 与主题/标题栏同步。

---

### Task 1: 纯 UI 状态逻辑模块、配置字段与单元测试

**Files:**
- Create: `src/PerDesktopIcons/Models/UiStateMath.cs`
- Modify: `src/PerDesktopIcons/Models/AppConfig.cs:13-20`
- Modify: `src/PerDesktopIcons/Services/DesktopIconSyncService.cs:820-852`
- Modify: `tests/PerDesktopIcons.Tests/PerDesktopIcons.Tests.csproj:14-22`
- Create: `tests/PerDesktopIcons.Tests/UiStateMathTests.cs`

**Interfaces:**
- Produces:
  - `AppConfig.AppTheme` (`string`, default `"System"`)
  - `DesktopIconSyncService.GetIconCount(string desktopKey) : int`
  - `UiStateMath.NormalizeAppTheme(string? raw) : string` (`"System"` | `"Light"` | `"Dark"`)
  - `WallpaperHeroSource` enum (`None`, `StaticImage`, `BingDaily`, `WallpaperEngine`, `LivelyWallpaper`)
  - `ActiveWallpaperHero` record (`WallpaperHeroSource Source`, `string SourceBadge`, `string DisplayName`, `string FilePath`, `string PreviewPath`)
  - `UiStateMath.ResolveActiveWallpaperHero(bool enableWe, string? wePath, string? weName, string? wePreviewPath, bool enableLively, string? livelyPath, string? livelyName, string? livelyPreviewPath, bool enableStatic, string? staticPath, string? bingCacheDir) : ActiveWallpaperHero`
  - `DesktopSummaryItem` record (`int Index`, `string Key`, `string Name`, `int IconCount`, `bool IsCurrent`, `string CountLabel`)
  - `UiStateMath.BuildDesktopSummaries(IReadOnlyList<Guid> desktopIds, string currentKey, Func<string, int> countResolver) : IReadOnlyList<DesktopSummaryItem>`
  - `HotkeyDisplayItem` record (`string ActionKey`, `string Description`, `string ShortcutLabel`, `bool IsConflicted`)
  - `UiStateMath.BuildHotkeyDisplayItems(IReadOnlyDictionary<string, int>? customHotkeys, IReadOnlyList<string>? failedHotkeys) : IReadOnlyList<HotkeyDisplayItem>`

- [ ] **Step 1: 在 `tests/PerDesktopIcons.Tests/PerDesktopIcons.Tests.csproj` 链接 `UiStateMath.cs` 并编写失败测试 `UiStateMathTests.cs`**

编写覆盖以下用例的 `UiStateMathTests.cs`：
- `NormalizeAppTheme_HandlesNullEmptyCaseAndUnknown()`：断言 `null`/空/`"unknown"` → `"System"`，`"dark"` → `"Dark"`，`"LIGHT"` → `"Light"`。
- `ResolveActiveWallpaperHero_FollowsDesktopZOrderAndRespectsEnableFlags()`：断言 WE+Lively+Static 全开时返回 `WallpaperEngine`；WE 关时回落 `LivelyWallpaper`；动态全关时返回 `StaticImage`；静态路径位于 `bingCacheDir` 时返回 `BingDaily`（徽章 `"Bing 壁纸"`）；静态开关关但有路径时仍按已配置静态路径展示或标注；全空返回 `None`（徽章 `"系统默认"`）。
- `ResolveActiveWallpaperHero_FallsBackPreviewPathWhenMissing()`：断言 WE/Lively 未传 `previewPath` 时 `PreviewPath` 安全回退为空或 `FilePath` 不抛异常。
- `BuildDesktopSummaries_ProducesOneBasedIndexCurrentFlagAndCounts()`：断言 3 个桌面时 `Index` 为 1..3，当前桌面 `IsCurrent=true`，`CountLabel` 为 `"{count} 项"`。
- `BuildHotkeyDisplayItems_MatchesDefaultAndCustomConflicts()`：断言共 7 项，自定义 `desktop1 = 0x70` 渲染为 `"Ctrl+Alt+VK(0x70)"` 并正确匹配 `failedHotkeys` 里的冲突项，无效键码 `0`/`-1` 回退默认标签。

- [ ] **Step 2: 运行单测确认编译失败（Red）**

Run: `dotnet test D:\Projects\PerDesktopIcons\tests\PerDesktopIcons.Tests\PerDesktopIcons.Tests.csproj -c Release --nologo`  
Expected: FAIL（`UiStateMath` 尚未定义）

- [ ] **Step 3: 实现 `UiStateMath.cs`、`AppConfig.AppTheme` 与 `DesktopIconSyncService.GetIconCount`**

- 在 `src/PerDesktopIcons/Models/UiStateMath.cs` 实现上述 4 个纯静态方法及对应 `enum`/`record`，不引入 `Microsoft.UI.*` 命名空间。
- 在 `src/PerDesktopIcons/Models/AppConfig.cs` 添加 `public string AppTheme { get; set; } = "System";`。
- 在 `src/PerDesktopIcons/Services/DesktopIconSyncService.cs` 添加只读方法 `public int GetIconCount(string desktopKey)`，汇总 `DesktopIconSets` 与 `PublicDesktopIconSets` 中该桌面的计数（对 `null`/空 key 返回 `0`）。

- [ ] **Step 4: 运行全量单测验证通过（Green）**

Run: `dotnet test D:\Projects\PerDesktopIcons\tests\PerDesktopIcons.Tests\PerDesktopIcons.Tests.csproj -c Release --nologo`  
Expected: PASS（104 + 新增测试全绿，0 失败）

---

### Task 2: Win11 Fluent 公共样式字典

**Files:**
- Create: `src/PerDesktopIcons/Styles/FluentStyles.xaml`
- Modify: `src/PerDesktopIcons/App.xaml`

**Interfaces:**
- Produces XAML `StaticResource` styles for all views:
  - `FluentCardStyle` (`Border`: `CardBackgroundFillColorDefaultBrush`, `CardStrokeColorDefaultBrush`, `BorderThickness="1"`, `CornerRadius="8"`, `Padding="16"`)
  - `FluentSubtleCardStyle` (`Border`: `LayerFillColorDefaultBrush`, `CardStrokeColorDefaultBrush`, `BorderThickness="1"`, `CornerRadius="8"`, `Padding="12"`)
  - `TagPillBorderStyle` (`Border`: `SubtleFillColorSecondaryBrush`, `CornerRadius="4"`, `Padding="8,2"`)
  - `AccentTagPillBorderStyle` (`Border`: `AccentFillColorTertiaryBrush`, `CornerRadius="4"`, `Padding="8,2"`)
  - `PageTitleTextStyle` (`TextBlock`: `FontSize="24"`, `FontWeight="SemiBold"`)
  - `SectionTitleTextStyle` (`TextBlock`: `FontSize="14"`, `FontWeight="SemiBold"`)
  - `CaptionMutedTextStyle` (`TextBlock`: `FontSize="12"`, `Foreground="{ThemeResource TextFillColorSecondaryBrush}"`)

- [ ] **Step 1: 创建 `src/PerDesktopIcons/Styles/FluentStyles.xaml`**

定义上述统一 Fluent 样式令牌，确保所有颜色均引用 WinUI 3 `ThemeResource`，无硬编码浅色/深色背景。

- [ ] **Step 2: 在 `src/PerDesktopIcons/App.xaml` 合并资源字典**

在 `Application.Resources` 的 `ResourceDictionary.MergedDictionaries` 中位于 `XamlControlsResources` 之后引入 `<ResourceDictionary Source="ms-appx:///Styles/FluentStyles.xaml" />`。

- [ ] **Step 3: 增量编译校验 XAML 语法与资源解析**

Run: `dotnet build D:\Projects\PerDesktopIcons\src\PerDesktopIcons\PerDesktopIcons.csproj -c Release -r win-x64 --nologo`  
Expected: PASS（0 Error）

---

### Task 3: 重构 `DesktopIconsTab` 与 `IconLibraryTab`

**Files:**
- Modify: `src/PerDesktopIcons/Views/DesktopIconsTab.xaml`
- Modify: `src/PerDesktopIcons/Views/DesktopIconsTab.xaml.cs`
- Modify: `src/PerDesktopIcons/Views/IconLibraryTab.xaml`
- Modify: `src/PerDesktopIcons/Views/IconLibraryTab.xaml.cs`

**Interfaces:**
- Consumes: `DesktopSummaryItem`, `UiStateMath.BuildDesktopSummaries`, `FluentStyles.xaml` 样式
- Produces:
  - `DesktopIconsTab.RefreshState(IReadOnlyList<DesktopSummaryItem> desktops, string currentKey)`
  - `DesktopIconsTab.UpdateUndoEnabled(bool canUndo)`
  - `DesktopIconsTab` events: `StateRefreshRequested`, `StatusMessage`, `UndoRequested`
  - `IconLibraryTab.RefreshState(IReadOnlyList<DesktopSummaryItem> desktops, string currentKey)`
  - `IconLibraryTab` events: `StateRefreshRequested`, `StatusMessage`

- [ ] **Step 1: 重构 `DesktopIconsTab.xaml` 与 `DesktopIconsTab.xaml.cs`**

- 顶部主栏：左为 Accent 主按钮「添加图标」（带 `+` 图标）+ `AutoSuggestBox` 搜索框；右为「刷新」和「撤销删除」图标按钮。
- 上下文批量操作条：未选中时展示「当前桌面共 N 个图标 · 支持拖入文件 · 按 Ctrl/Shift 多选」；选中 ≥1 项时切换为高亮操作条，展示 `已选 M 项` + 目标桌面 `ComboBox` + 「移到该桌面」 + 「上移」「下移」（仅单选启用） + 警示色「删除」 + 「取消选择」。
- 左侧图标列表卡片：支持 `DragOver`/`DragLeave`/`Drop` 边框高亮提示；每行显示 32×32 图标、名称、右侧来源胶囊（`用户桌面`/`公共桌面`）；空状态与搜索无结果态含图标和快捷按钮（「添加图标」/「清除搜索」）。
- 右侧栏（`Width="256"`）：上方「虚拟桌面」卡片绑定 `DesktopSummaryItem`（序号圆标 + 桌面名 + 图标数量胶囊 + 当前桌面高亮标识），点击切桌面；下方「本桌面显示」快捷卡片仅放「显示桌面图标」`ToggleSwitch` + `Ctrl+Alt+S` 提示（开机自启与日志移至 `SettingsTab`）。

- [ ] **Step 2: 重构 `IconLibraryTab.xaml` 与 `IconLibraryTab.xaml.cs`**

- 去除大段说明文字与冗余标题；顶部两段式工具栏：左侧搜索框 + 全选/取消全选 + 项数统计；右侧「添加到当前桌面」（Accent，选中后启用）+ 目标桌面 `ComboBox` + 「移到该桌面」（选中后启用）。
- 卡片化 `ListView`：每行显示 32×32 图标、名称，下方以清晰胶囊/分隔副行展示来源标签与所属桌面；补齐空状态与「清除搜索」引导。

- [ ] **Step 3: 编译检查（注意暂保留旧 `MainWindow` 同步或先完成全部视图后再联调；若此时签名前置更新需避免破坏构建，可在 Task 6 前确认接口一致）**

注：为保证每一步都能独立编译通过，Task 3 的 `RefreshState` 若更改签名，先保留兼容或在同一波次内同步 `MainWindow` 调用点；最清晰做法是先在 Task 3 保留 `RefreshState(IReadOnlyList<DesktopSummaryItem> desktops, string currentKey)` 并在 Task 6 统一接入 `MainWindow`（或在 Task 3 同步更新 `MainWindow` 的两行传参确保立刻能编译验证）。执行时同步更新 `MainWindow` 的该传参并跑 `dotnet build` 验证 0 Error！

---

### Task 4: 重构 `WallpaperTab`（16:9 英雄预览卡 + 4 源 `SelectorBar` + 统一缩略图网格）

**Files:**
- Modify: `src/PerDesktopIcons/Views/WallpaperTab.xaml`
- Modify: `src/PerDesktopIcons/Views/WallpaperTab.xaml.cs`

**Interfaces:**
- Consumes: `UiStateMath.ResolveActiveWallpaperHero`, `ActiveWallpaperHero`, `WallpaperHeroSource`, `FluentStyles.xaml`
- Produces:
  - `WallpaperTab.Initialize(IntPtr ownerHwnd)`
  - `WallpaperTab.RefreshState(string currentKey, string desktopDisplayName)`
  - `WallpaperTab.StatusMessage` event

- [ ] **Step 1: 重构 `WallpaperTab.xaml`**

- 顶部「当前桌面壁纸」英雄预览卡片：左 16:9 圆角缩略图（`208×117`）+ 未设置时的柔和占位图标层；右顶行显示桌面名 + 来源胶囊徽章，中间显示壁纸名与悬停可见完整路径，底部放置「静态/Bing 壁纸随桌面切换」`ToggleSwitch`、「选择本地图片…」Accent 按钮与「清除当前壁纸」按钮。
- 中部原生 `<SelectorBar x:Name="SourceSelectorBar">` 提供 4 个分段：`系统壁纸`、`Wallpaper Engine`、`Lively Wallpaper`、`Bing 每日壁纸`。
- 下方 4 个分段内容面板按选中项切换可见性，统一使用 16:9 圆角缩略图卡片网格（`Width="168"`，缩略图 `Height="94"`，底部 2 行标题）：
  - 系统壁纸：网格视图，点击即应用。
  - WE / Lively：顶部紧凑状态卡（安装路径/未安装引导 + 同步开关 + 清除按钮）+ 网格视图。
  - Bing：顶部紧凑工具条（「拉取最新壁纸」按钮 + `ProgressRing` + 缓存数量与提示）+ 网格视图，切换到 Bing 分段时自动加载本地缓存。

- [ ] **Step 2: 重构 `WallpaperTab.xaml.cs`**

- 用递增代次计数（`int _heroVersion`）保护英雄卡异步缩略图加载，避免快速切桌面时旧图覆盖新图。
- 用 `UiStateMath.ResolveActiveWallpaperHero(...)` 统一计算英雄卡展示项，并在 WE/Lively 列表加载完成后复用对应项的 `PreviewPath` 刷新英雄卡。
- 「清除当前壁纸」严格按 `_currentHero.Source` 清除对应槽位（`WallpaperEngine` → `SetWeWallpaper(key, null)`；`LivelyWallpaper` → `SetLivelyWallpaper(key, null)`；`StaticImage`/`BingDaily` → `SetWallpaper(key, null)` 并恢复原壁纸），随后刷新英雄卡回落展示。

- [ ] **Step 3: 编译验证**

Run: `dotnet build D:\Projects\PerDesktopIcons\src\PerDesktopIcons\PerDesktopIcons.csproj -c Release -r win-x64 --nologo`  
Expected: PASS（0 Error）

---

### Task 5: 新增独立「设置与关于」页面（`SettingsTab`）

**Files:**
- Create: `src/PerDesktopIcons/Views/SettingsTab.xaml`
- Create: `src/PerDesktopIcons/Views/SettingsTab.xaml.cs`

**Interfaces:**
- Consumes: `UiStateMath.BuildHotkeyDisplayItems`, `UiStateMath.NormalizeAppTheme`, `AppConfig.AppTheme`, `AutostartService`, `UpdateService`, `AppPaths`, `FluentStyles.xaml`
- Produces:
  - `SettingsTab.RefreshState(string displaySignature, bool virtualDesktopAvailable, string osVersionLabel, int osBuild, string? probeError)`
  - `SettingsTab.ApplyUpdateState(UpdateInfo? availableUpdate, string statusText, bool checking, bool installing, int progressPercent)`
  - `SettingsTab` events: `ThemeChanged(string theme)`, `CheckUpdateRequested`, `InstallUpdateRequested`, `StatusMessage(string msg)`

- [ ] **Step 1: 创建 `SettingsTab.xaml`**

使用 `ScrollViewer` + 4 组 Win11 卡片列表：
1. **常规与外观**：开机自动启动 `ToggleSwitch`；应用主题 `ComboBox`（跟随系统 / 浅色 / 深色）。
2. **全局快捷键**：卡片内展示 7 组快捷键列表（动作说明 + 键帽样式胶囊 + 冲突时标警示徽章）+「打开配置目录」按钮。
3. **诊断与存储**：运行日志 `ToggleSwitch` +「打开日志目录」按钮；只读展示当前屏幕分辨率档位与图标存储目录路径。
4. **关于与更新**：应用图标 + 版本号 + 系统虚拟桌面支持状态 + 「检查更新」「下载并安装」按钮 + 下载 `ProgressBar` 与状态文本。

- [ ] **Step 2: 创建 `SettingsTab.xaml.cs`**

- 接线自启开关（含失败自动回滚）、主题下拉框（持久化 `Config.Current.AppTheme` 并触发 `ThemeChanged`）、日志开关、「打开配置/日志目录」（`Process.Start("explorer.exe", ...)`）、以及更新按钮事件转发。
- 通过 `UiStateMath.BuildHotkeyDisplayItems(_host.Config.Current.Hotkeys, _host.Tray?.FailedHotkeys)` 渲染快捷键与冲突状态。

- [ ] **Step 3: 编译验证**

Run: `dotnet build D:\Projects\PerDesktopIcons\src\PerDesktopIcons\PerDesktopIcons.csproj -c Release -r win-x64 --nologo`  
Expected: PASS（0 Error）

---

### Task 6: 重构 `MainWindow` 壳层、主题联动与全量验证

**Files:**
- Modify: `src/PerDesktopIcons/MainWindow.xaml`
- Modify: `src/PerDesktopIcons/MainWindow.xaml.cs`

**Interfaces:**
- Consumes: `DesktopIconsTab`, `IconLibraryTab`, `WallpaperTab`, `SettingsTab`, `UiStateMath.BuildDesktopSummaries`, `UiStateMath.NormalizeAppTheme`
- Produces: 完整的 Win11 Mica 延伸标题栏 + 左侧 `NavigationView` 窗口壳层（保留 `RefreshFromHost()` 公共方法供 `AppHost` 调用）。

- [ ] **Step 1: 重构 `MainWindow.xaml`**

- 配置 `<Window.SystemBackdrop><MicaBackdrop Kind="Base" /></Window.SystemBackdrop>`。
- 顶部 48px `AppTitleBar`：左为 `app-icon.ico` + `PerDesktopIcons`；右为当前桌面状态胶囊（`● 桌面 N · 屏幕档位`）+ 发现新版本时可见的可点击更新徽章按钮（为右侧系统按钮留出 `Margin="0,0,148,0"` 或基于 `AppWindow.TitleBar.RightInset` 动态更新边距）。
- 主体 `<NavigationView x:Name="NavView" PaneDisplayMode="Auto" OpenPaneLength="200" IsBackButtonVisible="Collapsed" IsSettingsVisible="False">`：
  - `MenuItems`：`桌面管理`、`图标库`、`桌面壁纸`
  - `FooterMenuItems`：`设置与关于`（附带 `x:Name="SettingsUpdateBadge"`，发现更新时显示）
- 内容区内顶部挂载全局 `InfoBar` 堆叠区（虚拟桌面不可用 Error、OneDrive Warning、热键冲突 Info + 跳转设置页按钮），中部为 4 个视图容器（切换 `Visibility` 保活），底部浮动轻量状态反馈胶囊条（带图标，3.5 秒后收起）。

- [ ] **Step 2: 重构 `MainWindow.xaml.cs`**

- 启动初始化：`ExtendsContentIntoTitleBar = true`、`SetTitleBar(AppTitleBar)`、加载 `app-icon.ico` 到 `appWindow.SetIcon(...)`、窗口默认尺寸 `1040×720`、通过 `OverlappedPresenter` 设置 `PreferredMinimumWidth = 860` / `PreferredMinimumHeight = 620`。
- 主题同步：`ApplyTheme(string theme)` 设置 `RootGrid.RequestedTheme` 并同步 `AppWindow.TitleBar` 按钮前景色与悬停背景（响应 `ActualThemeChanged`）。
- 完整接线 4 个页面的数据刷新、撤销快捷键（`Ctrl+Z`）、状态反馈、以及自动更新流程（含顶部徽章与侧栏 `InfoBadge` 同步）。

- [ ] **Step 3: 运行全量单元测试与 Release win-x64 构建验证**

Run:
1. `dotnet test D:\Projects\PerDesktopIcons\tests\PerDesktopIcons.Tests\PerDesktopIcons.Tests.csproj -c Release --nologo`
2. `dotnet build D:\Projects\PerDesktopIcons\src\PerDesktopIcons\PerDesktopIcons.csproj -c Release -r win-x64 --nologo`

Expected: 全部测试 0 失败；WinUI 3 Release 构建 0 Error。

- [ ] **Step 4: 真实发布并实机验证（如用户需要同步到本机运行目录）**

验证编译出的可执行文件可正常启动打开设置窗口、四个页面均无 XAML 绑定或布局异常，并视情况发布覆盖本机 `D:\PerDesktopIcons\App`。
