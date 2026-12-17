# PerDesktopIcons

[English](README.md) | 简体中文

![PerDesktopIcons](assets/app-icon.png)

让每个 Windows 虚拟桌面拥有**自己的一套原生桌面图标**——切换桌面时图标自动更换，位置与顺序保持不变。类似 Dexpot 的"每桌面不同图标"功能。

- 主体：C# + WinUI 3（Windows App SDK 1.8.x），未打包（unpackaged，即不用 MSIX 安装），**v2.0.0 起为完全自包含版**（运行时随程序携带，两者不冲突）
- 图标模式：**原生桌面图标**——图标文件按桌面分组存放，切换时在真实桌面与分组文件夹之间移动
- 位置还原：Shell 官方 `IFolderView::SelectAndPositionItems` 保存/还原坐标，批量提交 + 回读校验
- 虚拟桌面：基于 MIT 许可的 [Slions/VirtualDesktop](https://github.com/Slion/VirtualDesktop) 封装，带系统版本探测

> **风险提示**：项目依赖 Windows 未公开的虚拟桌面 COM 接口。系统大版本更新后可能失效，届时需升级依赖库。使用前请阅读下方"备份与回滚"。

## 功能

**桌面图标**
- **每桌面独立图标与布局**：每个虚拟桌面拥有独立的图标集合与坐标顺序，支持按多显示器/分辨率档位分别保存与还原位置；同时管理用户桌面与公共桌面，保留「此电脑/回收站」等系统图标原位。
- **实时纳管与智能过滤**：拖入或新建桌面文件自动归入当前桌面（过滤未完成下载临时文件，OneDrive 同步目录自动提醒）；支持关键词搜索、来源筛选（全部/用户/公共）与「列表/网格」双视图无闪烁切换。
- **图标库与批量整理（v2.5.0）** 在「图标库」查看所在桌面、用户或公共来源及当前桌面状态。按图标名或桌面搜索，单击「添加」加入当前桌面。多选后可指定目标桌面，已有项自动跳过。无法识别的桌面显示为「其他桌面」，悬停可查看编号。
- **安全与可靠性修复（v2.4.6）**：拒绝异常桌面 key 和越界文件名，切换失败时保留正确状态，退出与动态壁纸恢复避免并发文件和 CLI 操作。
- **四页布局与动效（v2.5.0）** 「桌面管理」固定批量操作栏，右侧可切换桌面和控制图标显隐。标题栏保留桌面快切。「桌面壁纸」放大预览并集中展示四种来源。「设置与关于」优先显示运行状态，环境与存储路径可展开查看。切页轻滑，支持关闭系统动画。
- **安装后启动修复（v2.4.7）**：安装完成后以提升权限启动程序，避免出现 Windows 错误 740。
- **误删撤销**：支持 `Ctrl+Z` 或「撤销」按钮整批还原误删图标（备份于同盘 `PerDesktopIcons\Undo`，7 天自动清理）。
- **全局热键**：支持 `Ctrl+Alt+1~4 / ← / →` 切换桌面、`Ctrl+Alt+S` 显隐图标；可在 `config.json` 自定义键码，冲突时顶部提示。

**每桌面壁纸**
- **多源独立壁纸与智能退让（v2.4.4）**：每个虚拟桌面可绑定不同壁纸，支持本地图片、系统壁纸、**Bing 每日壁纸**（自动缓存至多 40 张，免 Key）、**Wallpaper Engine** 与 **Lively Wallpaper**（官方 CLI 同步）；支持跨桌面混用，切换时自动让非当前动态壁纸引擎退让桌面，互不遮挡抢层。
- **直观预览与安全还原**：顶部 16:9 英雄预览卡实时展示当前生效壁纸与来源，程序退出自动恢复原壁纸。

**界面、可靠性与更新**
- **Win11 原生极简界面与中英双语（v2.6.0）**：基于 Mica 与 Acrylic 材质，支持「跟随系统 / 浅色 / 深色」三段式主题即时切换，并在「设置与关于 → 常规与外观」支持「跟随系统 / 简体中文 / English」即时切换语言，安装向导亦支持选择安装语言；开机自启采用无电源限制的任务计划程序，登录静默驻留托盘。
- **空桌面刷新修复（v2.6.1）**：图标变更后显式通知 Explorer 刷新用户桌面和公共桌面目录，减少切换到空桌面时视图未及时更新或显示空白的问题。
- **跨桌面图标选择（v2.6.2）**：桌面管理页新增直达图标库的入口，可从其他虚拟桌面已纳管的图标中选择并加入当前桌面，无需在原生文件对话框中查找内部存储目录。
- **图标变更恢复快照与托盘文件夹入口（v2.7.0）**：添加、删除、撤销或整理图标前保存恢复快照。通过资源管理器添加或删除时，由文件监听和定时扫描发现变化。应用保留最新恢复快照和一份当前基线，托盘菜单可打开各虚拟桌面的文件夹。
- **更新器与撤销冲突保护（v2.7.1）**：避免安装路径中的 shell 特殊字符进入更新日志命令。撤销时遇到同名文件冲突或备份缺失，会保留现有文件和撤销记录，避免覆盖或丢失恢复入口。
- **自动冷备份与容灾**：首次接管前自动备份原始桌面（单文件限 50 MB）并支持在「设置与关于」手动快照；配置与撤销栈采用原子写入，Explorer 重启、异常退出或文件被占用时自动防护与自愈归位。
- **非基准桌面启动交接与跨桌面防护（v2.5.2）**：重启或切换桌面后在非基准桌面启动时，先将基准桌面图标归位再切入当前桌面，避免当前桌面误吞基准桌面图标并清空原桌面；基准桌面被用户删除时退出自动升级存活桌面为新基准，部分图标移入失败时不再引发跨桌面串位，崩溃恢复亦正确归位同名共享图标。
- **更新目录隔离（v2.5.1）** 安装目录与默认更新目录重叠时，改用同盘的 `PerDesktopIcons.Update` 目录。备份自动跳过旧更新目录、桌面图标数据和壁纸缓存。
- **免限流在线更新**：在「设置与关于 → 检查更新」（或标题栏更新徽章）一键升级，内置 SHA-256 校验、自动备份与失败回滚，全链路无控制台黑框。
- **自动化验证**：内置 **271 个单元测试**与 GitHub Actions CI / Release 流水线。

## 下载（推荐）

从 [GitHub Releases](https://github.com/why-lu/PerDesktopIcons/releases/latest) 下载 `PerDesktopIcons-Setup.exe` 安装，或下载 `PerDesktopIcons-Win11-x64.zip` 解压后运行 `PerDesktopIcons.exe`。

**v2.0.0 起为完全自包含版**：包内已包含 .NET 运行时和 WinUI 3 运行时（`Microsoft.UI.Xaml.dll` 等），**无需安装 .NET、无需安装 Windows App Runtime、无需任何开发工具**，可解压到任意盘的任意目录直接运行，也能整个目录拷到别的电脑用。

启动时会弹 UAC，请点是（需管理员权限管理公共桌面图标）。

## 系统支持矩阵

| 系统 | Build | 状态 |
| --- | --- | --- |
| Windows 11 25H2 | 26200 | ✅ 已实测全部功能（动态探测适配） |
| Windows 11 24H2 | 26100 | ✅ 库有精确配置（`v_26100`） |
| Windows 11 23H2 | 22631 | ✅ 库有精确配置（2428/3155 两档） |
| Windows 11 22H2 | 22621 | ✅ 库有精确配置（2215/3155 两档） |
| Windows 11 21H2 | 22000 | ⚠️ 库有精确配置，未实机验证 |
| Windows 10 22H2 | 19045 | ⚠️ 库有精确配置，未实机验证 |
| Windows 10 20H1~21H2 | 19041~19044 | ⚠️ 库声明支持，无精确配置 |

"库有精确配置"指依赖库源码中为该系统 build 准备了现成的 COM 接口 ID；"动态探测适配"指库在运行时检测实际接口并生成匹配程序集。详见[虚拟桌面接口支持矩阵](docs/虚拟桌面接口支持矩阵.md)。

**一份二进制覆盖全部 Win11 版本**：项目用 `net8.0-windows10.0.19041.0` 基线编译，`Slions.VirtualDesktop` 在运行时按系统 build 探测虚拟桌面 COM 接口。

> ℹ️ 图标位置的保存/还原走的是**微软公开文档接口** `IFolderView`（WinXP 起所有版本都有，IID 固定），与下面说的未公开虚拟桌面接口是两回事，不受 build 变化影响。

> ⚠️ **重要**：虚拟桌面管理依赖 Windows **未公开** COM 接口，其 IID/vtable 随 build 变化。历史上多次出现系统小更新后接口变动导致第三方工具失效的情况。程序启动时会自动探测，若当前 build 不受支持，设置页顶部会明确提示"虚拟桌面不可用"——此时图标/壁纸切换功能无法工作。遇到这种情况请更新 `Slions.VirtualDesktop` 依赖或提 issue。

## 安装与运行

**运行要求**
- Windows 11 64 位（全版本，见上表）；Win10 20H1+ 理论上可用但未验证
- 管理员权限（UAC 弹窗请点"是"）
- **无需安装任何依赖**（v2.0.0 起）

**构建要求（仅开发时需要）**
- .NET SDK 8 或更高（项目 TFM 为 net8.0-windows10.0.19041.0）
- Windows 11 SDK 10.0.19041+（或调整 csproj 的 TargetFramework）
- Visual Studio 2026/2022（可选，命令行也行）

**构建**

发布自包含版本（与 Release 包一致）：
```bash
dotnet publish src/PerDesktopIcons/PerDesktopIcons.csproj -c Release -r win-x64 --self-contained true -o <输出目录>
```
> csproj 已设置 `WindowsAppSDKSelfContained=true`，发布时会自动把 WinUI 原生运行时一起打进输出目录。

开发调试构建（因开启 `WindowsAppSDKSelfContained=true`，需指定 `-r win-x64`）：
```bash
dotnet restore src/PerDesktopIcons/PerDesktopIcons.csproj
dotnet build  src/PerDesktopIcons/PerDesktopIcons.csproj -c Debug -r win-x64
dotnet run    --project src/PerDesktopIcons/PerDesktopIcons.csproj -r win-x64
```

**运行**
- 程序以管理员身份启动（公共桌面 `C:\Users\Public\Desktop` 只有管理员可写），UAC 弹窗请点"是"
- 启动后无主窗口，托盘出现图标；双击托盘或右键 → "设置…" 打开设置窗口
- 关闭设置窗口程序仍在托盘运行；"退出"请用托盘菜单

**测试**
```bash
dotnet test tests/PerDesktopIcons.Tests/PerDesktopIcons.Tests.csproj
```

## 备份与回滚

从 **v2.3.0** 起，程序在**首次接管桌面图标前**会自动把当前用户桌面（`%USERPROFILE%\Desktop\`）和公共桌面（`C:\Users\Public\Desktop\`）的文件原样冷备份一份到 `<exe所在盘>\PerDesktopIcons\Backups\Initial`（为防超大影音文件拖慢启动，单文件超过 50 MB 会自动跳过并在 `manifest.json` 中记录明细）。你也可以随时在「**设置与关于 → 诊断与存储 → 桌面原始备份**」中点击「立即备份」生成带时间戳的手动快照，或一键打开备份目录。

从 **v2.7.0** 起，应用内添加、删除、撤销或整理图标前会保存完整恢复快照，包含受管理的桌面文件和 `config.json`。在资源管理器中直接添加或删除时，由文件监听与定时扫描发现，并在退出时进行最后一次检查。自动快照位于 `<exe所在盘>\PerDesktopIcons\Backups\IconChanges`。应用保留最新恢复快照和一份用于恢复资源管理器删除操作的当前基线，可在「设置与关于」打开最新快照。此类快照没有单文件大小上限，可能占用较多磁盘空间。备份范围包括文件，不包含文件夹内容或 Windows 虚拟桌面图标。无法写入自动快照时，对应的应用内变更会取消。资源管理器变更由异步监听发现，立即退出或快速连续添加/删除可能早于监听记录。恢复需手动从快照目录复制文件。

程序退出时会把初始桌面图标恢复回去；误删可通过 Ctrl+Z 撤销（一次批量删除一次全还原）。若程序被强制结束，下次启动会根据会话日志自动归位图标。

**数据目录**：
- **桌面图标分组缓存**：默认放在与用户桌面**同盘符**的 `%LOCALAPPDATA%\PerDesktopIcons\DesktopIcons`（若用户把桌面移到了其它盘，则落在该盘 `PerDesktopIcons\DesktopIcons`），确保切换桌面时始终走同卷 NTFS 原子重命名（零拷贝）；从旧版升级时会自动平滑迁移原 `exe 所在盘\PerDesktopIcons\DesktopIcons` 中的文件。
- **原始桌面备份 / 图标变更快照 / 撤销备份 / 更新暂存 / Bing 壁纸缓存**：放在 **exe 所在盘**的 `PerDesktopIcons` 文件夹下（`Backups`、`Backups\IconChanges`、`Undo`、`Update`、`Wallpapers\Bing`），大体积文件不挤占系统盘。

打开「设置与关于 → 检查更新」，点击「下载并安装」。程序退出后先备份程序文件，再用新版覆盖，覆盖失败时尝试回滚。日志默认在 `<数据目录>\Update\update.log`，如安装在 `D:\PerDesktopIcons`，则改用 `D:\PerDesktopIcons.Update\update.log`。

## 工作原理

1. **图标分组**：每个虚拟桌面的图标文件名存入配置（按 GUID 区分），文件本体移到与桌面同盘的 `DesktopIcons\<桌面GUID>\User|Public\`（同卷原子移动）
2. **切换检测**：`IVirtualDesktopManager` + `VirtualDesktop.CurrentChanged` 事件 + 串行防丢切换队列；管理员进程收不到通知时用 5 秒轮询兜底
3. **位置保存/还原**：`IFolderView::GetItemPosition` 读取坐标，`SelectAndPositionItems` 批量设置并释放全部 PIDL；虚拟项通过 `SIGDN_DESKTOPABSOLUTEPARSING` CLSID 跨语言识别；设置后回读校验并重试到连续两轮无差异
4. **壁纸切换**：`SystemParametersInfo(SPI_SETDESKWALLPAPER)` 只改当前会话；WE 用官方 CLI `-control openWallpaper / closeWallpaper`，Lively 用官方 CLI `setwp / closewp`，串行队列防竞态且跨源自动退让与退出恢复
5. **配置**：`%LOCALAPPDATA%\PerDesktopIcons\config.json`；运行日志 `app.log`（可关闭）

## 已知限制

- 切换桌面会在真实桌面与各桌面分组目录之间移动图标，因此切换前复制到剪贴板的文件路径可能失效。原生文件对话框只显示当前桌面露出的图标，可通过程序内的图标库进行跨桌面管理。程序暂不自动改写剪贴板，以免丢失其他格式或改变剪切/复制语义。
- **旧版升级提示** 如果 v2.5.0 或更早版本直接装在盘符根目录下的 `PerDesktopIcons` 文件夹，请先退出程序，用 v2.5.1 安装包覆盖原目录，避免旧更新器循环备份。程序直接放在盘符根目录、路径含目录链接或百分号时请手动更新。

- 「添加到该桌面」会复制文件或快捷方式，各副本独立。「仅保留在该桌面」确认后会移除其他桌面的对应副本，无法通过 Ctrl+Z 撤销。同名内容冲突或文件被占用时请检查文件后再试。

- Windows 未公开虚拟桌面管理 API；枚举/切换依赖内部 COM，系统大版本更新后可能需要升级 `Slions.VirtualDesktop`
- 不自动创建/删除系统虚拟桌面，只接管已存在的桌面
- 切换桌面时图标文件会移动，Explorer 可能有短暂刷新；系统壁纸切换时立即生效，WE/Lively 壁纸经外部 CLI 同步可能有短暂延迟
- 公共桌面需要管理员权限，因此 MSIX 打包不可行（MSIX 应用不能提权）
- 在设置窗口里点选桌面切换后，界面会分两次刷新（约 0.9 秒和 5 秒）以等待图标搬移完成，期间列表可能短暂滞后于实际桌面
- 自包含版体积较大（约 121 MB），每次更新都会携带完整运行时
- 自动图标快照只覆盖文件，桌面文件较大时可能占用较多磁盘空间，恢复需手动复制文件。资源管理器变更由异步监听发现，强制结束应用或极快的连续变更可能导致中间状态未被记录。

## 第三方依赖与许可证

| 依赖 | 许可证 | 用途 |
| --- | --- | --- |
| Microsoft.WindowsAppSDK | MIT | WinUI 3 运行时与控件（已随程序打包） |
| Microsoft.Windows.SDK.BuildTools | MIT | Windows SDK 编译工具 |
| Slions.VirtualDesktop | MIT | 虚拟桌面枚举/切换/事件 |

本项目源码采用 [MIT 许可证](LICENSE)。
