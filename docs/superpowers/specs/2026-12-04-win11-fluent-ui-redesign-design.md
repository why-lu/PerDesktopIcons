# PerDesktopIcons Windows 11 Fluent UI 重构设计文档

日期：2026-12-04  
项目：`D:\Projects\PerDesktopIcons`（WinUI 3 / .NET 8 / `Microsoft.WindowsAppSDK 1.8.260921001`）  
版本基线：`v2.1.1` → 目标 UI 升级版（`v2.2.0` 方向）

---

## 1. 意图与背景（Why）

PerDesktopIcons 的底层能力在 `v2.1.0` / `v2.1.1` 中已完成大幅加固（原生分桌面图标同步、多分辨率坐标档位、同盘零拷贝存储、四源壁纸协同、SHA-256 自动更新、OneDrive 与热键冲突检测），但设置窗口 UI 仍停留在早期原型形态：

- 窗口无 Win11 Mica 云母材质与一体化标题栏，顶部状态/版本区占用过多纵向空间，未设置窗口图标。
- 采用浏览器式 `TabView` 导航，且「开机自启 / 日志 / 更新 / 快捷键」散落在主工作区与顶部，信息架构混乱。
- 「桌面管理」单行 `StackPanel` 工具栏塞入 9 个控件，在 960px 窗口宽度下容易裁切；缺少按钮图标、主次色、选中态上下文控制与来源徽章。
- 「桌面壁纸」缺少当前壁纸预览图，仅显示原始文件路径；系统壁纸用竖排列表而 WE/Lively/Bing 用尺寸不一的网格，视觉割裂。

本次重构旨在将设置窗口升级为**原生 Windows 11 Fluent Design（对标系统设置 / PowerToys）**，提升日常操作效率、视觉层次感与后续扩展性，同时保持底层桌面同步服务零风险。

---

## 2. 目标、非目标与反目标

### 目标（Goals）
1. **原生 Win11 窗口体验**：启用 `MicaBackdrop`、自定义延伸标题栏（显示应用图标、标题与精简状态胶囊）、设置窗口图标与合理默认/最小尺寸。
2. **清晰的信息架构**：改用左侧 `NavigationView`（桌面管理 / 图标库 / 桌面壁纸 + 底部独立「设置与关于」），把全局系统设置从主工作区剥离。
3. **无裁切、高效率的图标管理**：拆分「常驻主工具栏」与「上下文批量操作条」，为图标行和虚拟桌面切换卡片补齐来源徽章、桌面图标计数、拖拽高亮与空状态引导。
4. **可视化的壁纸管理体验**：顶部提供 16:9 当前桌面壁纸预览卡，下方用统一圆角缩略图卡片 + 分段导航管理 4 类壁纸源（系统壁纸、Wallpaper Engine、Lively、Bing 每日壁纸），异步加载配 `ProgressRing`。
5. **独立且规整的「设置与关于」页**：以 Win11 卡片列表形式收纳开机自启、主题模式（跟随系统/浅色/深色）、全局快捷键速查与冲突提示、运行日志、版本信息与一键更新（含进度条）。
6. **统一反馈机制**：用带图标的轻量状态提示条替代原本易被忽略的底部纯灰文本。

### 非目标（Non-Goals）
- 不修改 `DesktopIconSyncService`、`IconFileMover`、`WallpaperCoordinator`、`UpdateService`、`TrayHost` 等核心后台文件搬移与同步逻辑（仅允许补充只读查询方法如单桌面图标数量统计，及 `AppConfig.AppTheme` 持久化字段）。
- 不引入额外第三方 UI NuGet 依赖（如 CommunityToolkit.WinUI），全部使用 Windows App SDK 1.8 原生控件与项目内 `ResourceDictionary` 样式，保持自包含发布包体精简且可离线构建。
- 本次不做可视化快捷键录制器（仅在设置页清晰展示当前热键映射、冲突状态与打开配置文件快捷入口，为后续版本预留卡片位）。
- 不改动 Win32 系统托盘右键菜单架构。

### 反目标（Anti-Goals）
- **不允许破坏现有功能**：Ctrl+Z 撤销、拖入文件添加图标、管理员权限下使用 Win32 原生文件选择器（`NativeMethods.ShowOpenFileDialog`）、多选跨桌面移动、四源壁纸切换与自动更新流程必须 100% 保持可用。
- **不允许视觉过度花哨**：禁止高饱和霓虹配色、冗长动效或自定义非原生控件导致与 Windows 11 浅/深色主题冲突；所有色彩必须优先使用 WinUI 3 `ThemeResource` 语义画刷。
- **不允许出现水平裁切或死区**：在最小尺寸（`860×620`）及默认尺寸（`1040×720`）下，所有工具栏和卡片均不得被裁切遮挡。

---

## 3. 架构方案对比（Approaches）

在沟通阶段共评估了 2 种方案：

| 方案 | 概述 | 权衡与结论 |
| :--- | :--- | :--- |
| **方案 A（已选定）**：原生 Win11 Fluent「左侧导航 + Mica + 卡片分层」 | 改用 `NavigationView` 左侧导航 + `MicaBackdrop` + 延伸标题栏，拆出独立「设置与关于」页，重构 4 个页面的工具栏、卡片与壁纸预览体验。 | 改动覆盖壳层与 4 个视图，工作量中等，但一步到位达成 Win11 原生体验，信息架构干净且易于未来扩展。 |
| **方案 B**：保留顶部 `TabView` 轻量精修 | 保持现有 3 页签结构，仅补充 Mica、替换工具栏为 `CommandBar`、微调卡片和壁纸预览。 | 改动小但设置项仍被迫挤在顶部和工作区侧栏，结构天花板低。 |

**决策**：用户明确选择 **方案 A**。

---

## 4. 具体界面与交互设计

### 4.1 公共设计令牌与样式（`App.xaml` / `Styles/FluentStyles.xaml`）
- 新建 `Styles/FluentStyles.xaml` 并在 `App.xaml` 中通过 `ResourceDictionary.MergedDictionaries` 合并（放在 `XamlControlsResources` 之后）。
- 定义可复用样式与令牌：
  - **Surface Card (`FluentCardStyle`)**：`Border` 使用 `CardBackgroundFillColorDefaultBrush` 背景、`CardStrokeColorDefaultBrush` 1px 边框、`CornerRadius="8"`、`Padding="16"`。
  - **Badge Pill (`TagPillStyle`)**：圆角 `CornerRadius="4"`、微淡背景 `SubtleFillColorSecondaryBrush` / `AccentFillColorTertiaryBrush`，`FontSize="11"`，用于展示「用户桌面」「公共桌面」「当前」「桌面 1」等标签。
  - **Section Header (`SectionTitleStyle`)**：`FontSize="14"`、`FontWeight="SemiBold"`。
  - **Settings Card Row**：左图标（`FontIcon` 20px）+ 中标题/副标题 + 右侧控件（`ToggleSwitch` / `ComboBox` / `Button`），统一 `MinHeight="64"`。
- 严格遵循 WinUI 3 浅色/深色语义资源（`TextFillColorPrimaryBrush`、`TextFillColorSecondaryBrush`、`LayerFillColorDefaultBrush`、`ControlElevationBorderBrush` 等），确保主题切换零硬编码瑕疵（仅危险删除按钮使用 WinUI 语义警示色 `SystemFillColorCriticalBrush`）。

### 4.2 窗口壳层与导航（`MainWindow.xaml` / `MainWindow.xaml.cs`）
- **背景与窗口属性**：
  - `Window.SystemBackdrop` 设为 `<MicaBackdrop Kind="Base" />`（由 WinAppSDK 1.8 原生提供，不支持 Mica 的环境会自动回退）。
  - 启用 `ExtendsContentIntoTitleBar = true`，设置自定义标题栏容器 `AppTitleBar`（高度 `48px`）并通过 `SetTitleBar(AppTitleBar)` 绑定拖动区；同时调用 `appWindow.SetIcon(...)` 加载 `app-icon.ico`。
  - 默认窗口尺寸：`1040 × 720`；利用 `OverlappedPresenter` 或 `AppWindow` 事件确保舒适的最小工作面积（在 WinAppSDK 1.8 中通过 `OverlappedPresenter.PreferredMinimumWidth = 860`、`PreferredMinimumHeight = 620` 设定最小尺寸）。
  - 支持应用主题持久化：在 `AppConfig` 增加 `string AppTheme { get; set; } = "System";`（`"System"` / `"Light"` / `"Dark"`），`MainWindow` 启动及设置页切换时同步设置 `RootGrid.RequestedTheme` 并刷新标题栏按钮前景色（`AppWindow.TitleBar.ButtonForegroundColor` 等，确保深浅主题下最小化/最大化/关闭按钮清晰可见）。
- **自定义标题栏布局（48px）**：
  - 左侧：应用图标（18×18）+ `PerDesktopIcons` 标题。
  - 右侧（系统窗口按钮左侧留足安全边距）：精简状态胶囊，显示 `● 桌面 N · 屏幕档位`（以及当有可用更新时显示一个小巧的「发现新版本 vX.Y.Z」可点击徽章，点击直接跳转到「设置与关于」页）。
- **左侧 `NavigationView`**：
  - `PaneDisplayMode="Auto"`（宽屏左栏展开 200px，窄窗自动收起为 Compact），`IsBackButtonVisible="Collapsed"`，`IsSettingsVisible="False"`（使用显式中文底部菜单项，避免英文/本地化不一致）。
  - 主菜单项（`MenuItems`）：
    1. `桌面管理`（图标 `ViewAll` / `\uE8A9`）
    2. `图标库`（图标 `Library` / `\uE8F1`）
    3. `桌面壁纸`（图标 `Pictures` / `\uEB9F`）
  - 底部菜单项（`FooterMenuItems`）：
    4. `设置与关于`（图标 `Setting` / `\uE713`，当检测到新版本时在右侧挂载 `InfoBadge` 提示圆点）
- **全局提醒与状态反馈**：
  - 内容区顶部保留可折叠的全局 `InfoBar` 堆叠区：虚拟桌面不可用错误条（`Severity="Error"`）、OneDrive 同步风险提示条（`Severity="Warning"`）、热键冲突提示条（`Severity="Informational"`，带「查看热键」按钮跳转到设置页）。
  - 内容区底部放置统一的轻量反馈条（带图标的 `InfoBar` 浮层或紧凑胶囊条），3.5 秒后自动隐藏，不再占用永久高度或被忽视。
- **页面切换策略**：
  - 四个 `UserControl`（`DesktopIconsTab`、`IconLibraryTab`、`WallpaperTab`、`SettingsTab`）作为壳层子视图挂载在内容容器中按选中项切换 `Visibility`（保持已有状态与搜索词不丢失，避免切页反复重解码与闪烁）。

### 4.3 页面 1：桌面管理（`Views/DesktopIconsTab.xaml`）
- **顶部主工具栏**（左右分布，永不溢出）：
  - 左侧：主 CTA `<Button Style="{StaticResource AccentButtonStyle}">`「+ 添加图标」、搜索框 `AutoSuggestBox`（`MinWidth="200"`，支持实时过滤）。
  - 右侧：次级图标按钮「刷新」「撤销删除 (Ctrl+Z)」（带 `ToolTip` 提示，`IsEnabled` 绑定 `CanUndo`）。
- **上下文批量操作条**（卡片式轻栏，位于列表上方）：
  - 未选中任何图标时：展示简洁提示「当前桌面共 N 个图标 · 支持拖入文件添加 · 按 Ctrl/Shift 多选」。
  - 选中 ≥1 个图标时：高亮切换为批量操作条，显示 `已选 M 项`，以及「移到 [目标桌面 ComboBox] [移动]」「上移」「下移」（仅单选时启用）、「删除」（警示色图标+文字）与「取消选择」。
- **主工作区两栏布局（`ColumnDefinitions: *, 260`）**：
  - **左栏（图标列表卡片）**：
    - 圆角卡片包裹 `ListView`（`SelectionMode="Multiple"`，`AllowDrop="True"`），拖入文件经过时高亮边框（Accent 色）并显示拖拽提示覆盖层。
    - 每行模板：32×32 圆角图标容器 + 名称（`FontWeight="SemiBold"`，自动省略）+ 右侧对齐的来源胶囊徽章（`用户桌面` 浅中性色 / `公共桌面` 浅强调色）。
    - 空状态：居中展示图标 + 引导文案 + 「添加图标」快捷按钮（搜索无结果时切换为「没有匹配的图标」+「清除搜索」按钮）。
  - **右栏（虚拟桌面与快捷控制）**：
    - **虚拟桌面卡片**：标题 `虚拟桌面（N 个）`，使用定制 `ListView` 展示 `DesktopItem`（序号圆徽章 `1/2/3` + 桌面名 + 右侧图标数量徽章如 `12 项`，当前桌面带左侧 Accent 指示条与「当前」徽章）。点击其他桌面即切换。
    - **桌面显示快捷卡片**：仅保留与当前桌面直接强相关的「显示桌面图标」开关（`OverlayToggle`）+ 一行快捷键微提示（`Ctrl+Alt+S`）。原本的开机自启和运行日志移入「设置与关于」页。

### 4.4 页面 2：图标库（`Views/IconLibraryTab.xaml`）
- **顶部工具栏**：
  - 左侧：搜索框 `AutoSuggestBox` + 全选/取消全选按钮 + 计数文本（`共 N 项` / `找到 X / 共 N 项`）。
  - 右侧：批量操作组——「添加到当前桌面」（Accent 按钮，选中项 > 0 时启用）+ 目标桌面 `ComboBox` + 「移到该桌面」（选中项 > 0 时启用）。
- **图标列表卡片**：
  - 每行模板：32×32 图标 + 名称 + 下方副行展示来源标签与所属桌面标签胶囊（如 `用户桌面` · `桌面 1、桌面 2`），清晰直观，去除页面顶部大段重复文字说明。
  - 空状态与搜索无结果状态配清晰图标与引导。

### 4.5 页面 3：桌面壁纸（`Views/WallpaperTab.xaml`）
- **顶部「当前桌面壁纸」英雄预览卡片**：
  - **多源展示优先级（设计决策）**：与 Windows 桌面实际渲染层级保持一致，按 **已启用的 Wallpaper Engine > 已启用的 Lively Wallpaper > 静态/Bing 壁纸** 决定英雄卡展示哪一项；若动态壁纸未开启或未配置，则展示静态/Bing 壁纸；均未配置时展示柔和占位图标与「使用系统默认壁纸」文案。
  - 左侧：16:9 圆角缩略图框（`Width="208" Height="117" CornerRadius="6"`），实时显示当前生效源的预览图（WE/Lively 复用已加载列表的 `PreviewPath` 缩略图，避免重复解码）。
  - 右侧：
    - 顶行：当前桌面标识 + **来源徽章胶囊**（明确标出 `静态壁纸` / `Bing 壁纸` / `Wallpaper Engine` / `Lively Wallpaper` / `系统默认`）
    - 主副标题：当前壁纸名称（大字）与完整路径（次级小字，支持悬停查看全路径）
    - **作用范围明确的控件（设计决策）**：
      - 「静态/Bing 壁纸随桌面切换」`ToggleSwitch`（严格绑定 `AppConfig.EnableDesktopWallpaper`，文案直白不混淆动态引擎；WE 与 Lively 的同步开关各自保留在对应分段顶部）
      - 「选择本地图片…」主按钮（Accent，设置并启用静态壁纸）
      - 「清除当前壁纸」按钮（清除英雄卡当前正在展示的那一层槽位——静态清 `DesktopWallpapers`、WE 清 `DesktopWeWallpapers`、Lively 清 `DesktopLivelyWallpapers`，清除后英雄卡自动回落显示下一层或「未设置」，与所见保持一致）
- **壁纸来源分段切换（`SelectorBar`）**：
  - 使用 WinUI 3 原生 `SelectorBar` 提供 4 个清晰标签，替代原先 5 个冗长堆叠的 `Expander`：
    1. `系统壁纸`
    2. `Wallpaper Engine`
    3. `Lively Wallpaper`
    4. `Bing 每日壁纸`
- **统一圆角缩略图网格视图**：
  - 4 个来源统一采用一致的 16:9 卡片规格（`Width="168"`，缩略图 `Height="94"`，圆角 `CornerRadius="6"`，底部 2 行标题，选中项带明显 Accent 边框与角标）。
  - **WE / Lively 分段**：顶部紧凑状态卡显示安装状态与「切换桌面时同步」开关及「清除」按钮；未安装时显示干净的引导空状态卡片。
  - **Bing 分段**：顶部紧凑操作条含「拉取最新壁纸」按钮、加载中 `ProgressRing`、缓存路径简短提示与数量统计；首次切到 Bing 分段时自动展示本地已缓存壁纸，无需每次手动点拉取才看到旧图。

### 4.6 页面 4：设置与关于（`Views/SettingsTab.xaml`，新增）
全部采用 Win11 风格 `SettingsCard` 卡片分组排版，包含 4 个区块：
1. **常规与外观**
   - **开机自动启动**：`ToggleSwitch`（保持 `AutostartService.SetEnabled` 与失败回滚逻辑）。
   - **应用主题**：`ComboBox`（跟随系统 / 浅色 / 深色），立即生效并持久化至 `AppConfig.AppTheme`。
2. **快捷键**
   - 紧凑键值表卡片展示全部 7 组全局热键（`Ctrl+Alt+1~4` 切换桌面 1~4、`Ctrl+Alt+Left/Right` 前/后桌面、`Ctrl+Alt+S` 显示/隐藏图标），若有注册冲突则对应行标红/橙色冲突徽章，并提供「打开配置文件目录」按钮方便高级用户编辑 `config.json` 的 `Hotkeys` 字段。
3. **诊断与数据**
   - **运行日志（排障用）**：`ToggleSwitch` +「打开日志目录」按钮（直接打开 `Config.ConfigDirectory`）。
   - **当前屏幕档位与存储路径**：只读展示当前多屏分辨率签名（如 `1920x1080@1`）及同盘图标库路径，方便排查问题。
4. **关于与更新**
   - 应用图标 + `PerDesktopIcons vX.Y.Z` + 当前系统版本探测状态（`Windows 11 ... / 虚拟桌面支持正常`）
   - 「检查更新」按钮 +「下载并安装」按钮（发现新版本时高亮为 Accent）+ 内嵌下载 `ProgressBar` 与状态说明。

---

## 5. 数据与模型小幅补充（由实现者完成）

- **`Models/AppConfig.cs`**：新增 `public string AppTheme { get; set; } = "System";`（默认 `"System"`，向后兼容旧 `config.json`）。
- **`Models/DesktopSummaryItem.cs`**（新增纯展示模型）：封装 `Index`（1 起）、`Key`、`Name`（如 `桌面 1`）、`IconCount`、`IsCurrent`，供「桌面管理」右侧虚拟桌面卡片绑定，避免只绑定纯 `string`。
- **`Services/DesktopIconSyncService.cs`**：新增只读方法 `public int GetIconCount(string desktopKey)`，返回指定桌面（用户+公共）的图标总数，不改动任何文件同步或布局逻辑。
- **`Services/AppHost.cs`**：保持原有启动/唤醒/退出链路不变。
- **构建与验证要求**：
  - 全量 `dotnet test` 通过（保持 104+ 单元测试全绿，并为新增主题配置默认值或 `DesktopSummaryItem`/辅助逻辑补齐测试）。
  - `dotnet build -c Release -r win-x64` 零错误零新增警告。
  - 启动真实自包含或 Release 构建的程序核验各页面渲染、浅/深色切换、窗口缩放无裁切、功能回归正常。

---

## 6. 留给实现阶段的细节决策（Builder Calls）

- 具体的 `Segoe Fluent Icons` 字形码位选用与微调间距（遵循 4/8px 网格体系）。
- `AppWindowTitleBar` 深/浅色按钮颜色在 `ActualThemeChanged` 时的同步封装方式。
- `WallpaperTab` 英雄预览卡缩略图的异步防竞态取消（快速切桌面时避免旧图覆盖新图）。
- `DesktopIconsTab` 在拖拽进入/离开时的视觉高亮边框切换细节。
