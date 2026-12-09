# PerDesktopIcons

![PerDesktopIcons](assets/app-icon.png)

让每个 Windows 虚拟桌面拥有**自己的一套原生桌面图标**——切换桌面时图标自动更换，位置与顺序保持不变。类似 Dexpot 的"每桌面不同图标"功能。

- 主体：C# + WinUI 3（Windows App SDK 1.8.x），未打包（unpackaged，即不用 MSIX 安装），**v2.0.0 起为完全自包含版**（运行时随程序携带，两者不冲突）
- 图标模式：**原生桌面图标**——图标文件按桌面分组存放，切换时在真实桌面与分组文件夹之间移动
- 位置还原：Shell 官方 `IFolderView::SelectAndPositionItems` 保存/还原坐标，批量提交 + 回读校验
- 虚拟桌面：基于 MIT 许可的 [Slions/VirtualDesktop](https://github.com/Slion/VirtualDesktop) 封装，带系统版本探测

> **风险提示**：项目依赖 Windows 未公开的虚拟桌面 COM 接口。系统大版本更新后可能失效，届时需升级依赖库。使用前请阅读下方"备份与回滚"。

## 功能

**桌面图标**
- [x] 托盘常驻，全局热键切换桌面（Ctrl+Alt+1~4 / ← / →），Ctrl+Alt+S 显示/隐藏图标；支持在 `config.json` 自定义键码，并在设置窗顶部提示热键占用冲突（v2.1.1）
- [x] 每个虚拟桌面独立图标集合，切换自动换图标并还原位置/顺序；支持按多显示器/分辨率档位独立保存与还原坐标（v2.1.1）
- [x] 用户桌面 + 公共桌面图标都纳入管理（"此电脑/回收站"等虚拟项保留原位，切换桌面不会被图标挤走）
- [x] 拖入/新建文件到桌面自动归入当前桌面（文件系统监听 + 定时兜底），自动过滤 `.crdownload`/`.part`/`.tmp` 等未完成临时下载文件；检测到 OneDrive 同步桌面时自动提醒（v2.1.1）
- [x] 图标库：按"物理文件是否还在"汇总所有桌面的图标（真实桌面 + 各桌面分组文件夹），显示真实文件图标，多选批量加入当前桌面
- [x] 跨桌面搬移：在"桌面管理"列表或"图标库"里选中图标，选目标桌面即可移过去（从其它桌面移除，只保留在目标桌面）
- [x] 搜索框：两个图标列表都支持输入即过滤（名称/文件名/来源/所属桌面），不影响删除、移动等批量操作
- [x] 误删撤销："撤销删除"按钮或 Ctrl+Z，一次批量删除整批还原（备份在程序所在盘的 `PerDesktopIcons\Undo`，重启后仍可撤销，7 天自动清理）
- [x] 更新检测：优先通过免限流的 `github.com/.../releases/latest` 302 重定向探测新版本（彻底规避共享代理/出口 IP 触发 `api.github.com` 每小时 60 次 HTTP 403 限流，失败时自动回退 REST API，v2.2.2）；标题栏发现新版本时显示可点击更新徽章，并在「设置与关于」页提供“检查更新/下载并安装”按钮与进度条；支持 10 分钟大包下载超时与自动重试、SHA-256 完整性校验、安装前自动备份、失败自动回滚，更新成功后自动清理备份与临时目录（暂存于程序所在盘的 `PerDesktopIcons\Update`）
- [x] Win11 Fluent UI 设置窗口（v2.2.0）：采用 Mica 云母材质与自定义延伸标题栏（随 DPI 动态换算窗口与标题栏边距）、左侧 `NavigationView` 四页分区（桌面管理 / 图标库 / 桌面壁纸 / 设置与关于）
- [x] 桌面管理与图标库交互升级（v2.2.0 / v2.2.1）：拆分常驻主工具栏与上下文批量操作条、支持拖入高亮遮罩与空状态引导、图标来源胶囊徽章、右侧带序号与图标计数的虚拟桌面快切卡片；支持跨用户/公共边界持久排序、搜索过滤精准上下移与搜索框原生 `Ctrl+Z` 隔离
- [x] 独立「设置与关于」页（v2.2.0）：集中收纳开机自启（后台异步查询不卡 UI）、应用外观主题切换（跟随系统 / 浅色 / 深色）、7 组全局快捷键速查与占用冲突标记、配置/日志目录直达、屏幕档位与存储路径展示

**每桌面壁纸**
- [x] 每个虚拟桌面可设不同壁纸（自选图片或系统自带壁纸，带缩略图），切换时自动换
- [x] 16:9 当前壁纸英雄预览卡（v2.2.0）：按真实桌面层级展示当前生效壁纸与来源徽章（Wallpaper Engine / Lively / Bing / 静态壁纸），支持真圆角缩略图预览与分层清除回落
- [x] Wallpaper Engine 集成：检测安装状态、WE 壁纸库带缩略图、按桌面绑定 WE 壁纸、切换时通过官方 CLI 同步
- [x] Lively Wallpaper 集成：检测安装状态、壁纸库带缩略图、按桌面绑定、切换时通过官方 CLI 同步
- [x] Bing 每日壁纸：并发原子下载并缓存到本地（上限 40 张自动清理旧图），切入即自动加载本地缓存并配加载指示器，点选设为当前桌面壁纸（无需 API key）；文件图标与壁纸缩略图均带内存缓存，切换刷新更流畅（v2.1.1 / v2.2.0）
- [x] 四源 `SelectorBar` 分段切换与统一 16:9 圆角缩略图网格（v2.2.0）：系统壁纸 / WE / Lively / Bing 自适应多列排版，目录扫描卸载至后台线程不阻塞界面
- [x] 程序退出时自动恢复原壁纸，不留痕迹

**其他**
- [x] 单实例保护：重复启动自动唤醒已有实例设置窗口，杜绝双开争抢桌面文件（v2.1.0）
- [x] 托盘自愈与关机归位：监听 `TaskbarCreated` 在 Explorer 重启后自动重建托盘图标；监听 `WM_ENDSESSION` 在关机/注销时有序归位图标与壁纸（v2.1.0）
- [x] 快速连切防丢目标 & 同盘零拷贝：串行切换队列取消旧定位等待并追赶最新目标；图标分组目录自动放在与桌面同盘符实现 NTFS 零拷贝移动，升级时自动平滑迁移旧跨盘目录（v2.1.0）
- [x] 首次运行自动备份原始桌面与手动快照（v2.3.0）：第一次接管桌面图标前自动将用户桌面与公共桌面原样冷备份到 `PerDesktopIcons\Backups\Initial`（单文件限 50 MB，自动记录 `manifest.json`）；在「设置与关于 → 诊断与存储」支持一键手动备份当前桌面与直达备份目录
- [x] 图标预览防闪退（v2.3.1 修复）：修正图标库/壁纸缩略图提前释放底层位图，导致打开设置窗口后 WinUI 原生层崩溃（`0xc000027b` / `RO_E_CLOSED`）的问题
- [x] 深度可靠性与状态机加固（v2.3.2 修复）：修复图标库跨后台桌面移动必失败、当前桌面图标留存分组副本导致无法彻底删除、Explorer 异常返回 `unknown` 误触发全量搬移、被占用同名文件跨桌面覆盖、最小化 `-32000` 哨兵坐标污染、壁纸开关未开时点选不立即生效、配置字典重启后大小写敏感、Bing 缓存误删已分配壁纸、窗口打开重入/跨线程与退出并发竞态等 21 处问题
- [x] 桌面图标防丢失加固（v2.3.3 修复）：修复开机自启时虚拟桌面 COM 未就绪返回 `unknown` 会把整个桌面图标搬进 `unknown` 目录且退出时无法恢复（读取侧有守卫但写入侧漏守，现已在纳管/建目录/搬移/退出恢复全链路加守卫，并在首次取得有效桌面时补记基准桌面）；修复图标移到当前桌面后残留占用登记导致被搬回原归属桌面并从清单误删；修复退出恢复与在途定时器回调并发争抢文件；修复切换后 3 秒冷却期内再次切换或退出会丢失该桌面布局（改为登记待补抓）；修复 ≥10 个虚拟桌面时「桌面 1」被「桌面 11」子串误判而漏标；修复手动备份同一秒内重复创建会静默覆盖前一次快照
- [x] 更新无黑框（v2.3.4 修复）：更新完成重启程序时不再弹出 cmd 控制台窗口（原用 `cmd /c start` 启动更新脚本，`start` 会另起一个可见控制台窗口，`CreateNoWindow` 管不到它；改为直接 `/c` 执行脚本）
- [x] 无效桌面 key 写入防护（v2.3.5 修复）：开机自启虚拟桌面 COM 未就绪时，坐标自动保存路径不再向配置写入 `unknown` 空条目污染清单；公共桌面清单初始化改用「存在合法 key」判定并自动清理历史污染条目；跨桌面移动图标校验目标 key 合法性（新增 3 个单元测试）
- [x] 开机自启与全面可靠性加固（v2.3.6 修复）：改用任务计划程序 XML 导入开启自启（关闭默认“仅交流电启动 / 切电池中止 / 72 小时强杀”限制，支持笔记本电池开机自启），并在启动时自动巡检修复旧版计划任务及路径漂移；为高权限托盘窗口放行 UIPI `TaskbarCreated` 与 `ShowSettings` 消息；隔离崩溃恢复防止跨桌面吞并图标；补全添加/删除/重排/隐藏/壁纸写入的 `unknown` key 守卫；更新脚本加入 `chcp 65001` 支持中文安装路径
- [x] 崩溃自愈 & 原子持久化：配置、会话日志与撤销栈采用临时文件原子替换并在损坏时自动留 `.corrupt` 备份；异常退出后自动把图标归位
- [x] 核心布局/同步/并发/备份/UI 状态推导逻辑单元测试（183 个用例）与 GitHub Actions 自动 CI / 发版流水线；v2.2.1/v2.2.2 全面加固多线程锁安全、免限流更新探测、跨窗口更新状态机、多屏 DPI 最小尺寸联动、等比缩略图防拉伸与窗口关闭生命周期清理
- [x] 被占用文件保护：WPS 等程序打开桌面文件时切桌面，文件不会被错误登记到其它桌面（v2.0.1 修复）

## 下载（推荐）

从 [GitHub Releases](https://github.com/why-lu/PerDesktopIcons/releases/latest) 下载 `PerDesktopIcons-Win11-x64.zip`，解压后运行 `PerDesktopIcons.exe` 即可。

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

程序退出时会把初始桌面图标恢复回去；误删可通过 Ctrl+Z 撤销（一次批量删除一次全还原）。若程序被强制结束，下次启动会根据会话日志自动归位图标。

**数据目录**：
- **桌面图标分组缓存**：默认放在与用户桌面**同盘符**的 `%LOCALAPPDATA%\PerDesktopIcons\DesktopIcons`（若用户把桌面移到了其它盘，则落在该盘 `PerDesktopIcons\DesktopIcons`），确保切换桌面时始终走同卷 NTFS 原子重命名（零拷贝）；从旧版升级时会自动平滑迁移原 `exe 所在盘\PerDesktopIcons\DesktopIcons` 中的文件。
- **原始桌面备份 / 撤销备份 / 更新暂存 / Bing 壁纸缓存**：放在 **exe 所在盘**的 `PerDesktopIcons` 文件夹下（`Backups`、`Undo`、`Update`、`Wallpapers\Bing`），大体积文件不挤占系统盘。

设置窗口的「设置与关于」页可检查并安装更新（发现新版本时标题栏也会显示快捷更新徽章）：点击"下载并安装"后，新版下载到上述数据目录的 `Update` 子目录，程序退出后由外部脚本**先备份整个程序目录**再替换；任何一步失败都会自动从备份回滚并重启旧版，更新日志在 `<数据目录>\Update\update.log`。检测依赖 GitHub API，网络不通时静默跳过，不影响主程序。

## 工作原理

1. **图标分组**：每个虚拟桌面的图标文件名存入配置（按 GUID 区分），文件本体移到与桌面同盘的 `DesktopIcons\<桌面GUID>\User|Public\`（同卷原子移动）
2. **切换检测**：`IVirtualDesktopManager` + `VirtualDesktop.CurrentChanged` 事件 + 串行防丢切换队列；管理员进程收不到通知时用 5 秒轮询兜底
3. **位置保存/还原**：`IFolderView::GetItemPosition` 读取坐标，`SelectAndPositionItems` 批量设置并释放全部 PIDL；虚拟项通过 `SIGDN_DESKTOPABSOLUTEPARSING` CLSID 跨语言识别；设置后回读校验并重试到连续两轮无差异
4. **壁纸切换**：`SystemParametersInfo(SPI_SETDESKWALLPAPER)` 只改当前会话；WE 用官方 CLI `-control openWallpaper`，Lively 用其 CLI
5. **配置**：`%LOCALAPPDATA%\PerDesktopIcons\config.json`；运行日志 `app.log`（可关闭）

## 已知限制

- Windows 未公开虚拟桌面管理 API；枚举/切换依赖内部 COM，系统大版本更新后可能需要升级 `Slions.VirtualDesktop`
- 不自动创建/删除系统虚拟桌面，只接管已存在的桌面
- 切换桌面时图标文件会移动，Explorer 可能有短暂刷新；系统壁纸切换时立即生效，WE/Lively 壁纸经外部 CLI 同步可能有短暂延迟
- 公共桌面需要管理员权限，因此 MSIX 打包不可行（MSIX 应用不能提权）
- 在设置窗口里点选桌面切换后，界面会分两次刷新（约 0.9 秒和 5 秒）以等待图标搬移完成，期间列表可能短暂滞后于实际桌面
- 自包含版体积较大（约 121 MB），每次更新都会携带完整运行时

## 第三方依赖与许可证

| 依赖 | 许可证 | 用途 |
| --- | --- | --- |
| Microsoft.WindowsAppSDK | MIT | WinUI 3 运行时与控件（已随程序打包） |
| Microsoft.Windows.SDK.BuildTools | MIT | Windows SDK 编译工具 |
| Slions.VirtualDesktop | MIT | 虚拟桌面枚举/切换/事件 |

本项目源码采用 [MIT 许可证](LICENSE)。
