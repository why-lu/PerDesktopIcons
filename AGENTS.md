# PerDesktopIcons 项目开发与发布约定

## 发布与文档同步（必做）

- **每次发布新版本或合入面向用户的改动时，必须同时同步更新 `README.md`（英文默认主页）与 `README.zh-CN.md`（简体中文版）**：
  - 两者顶部保留语言互切链接，内容保持同步：核对并更新功能清单（新能力标注版本号）、界面入口描述（如「设置与关于」页）、单元测试总数、系统要求与已知限制。
  - 同步升级 `src/PerDesktopIcons/PerDesktopIcons.csproj` 中的 `Version`、`AssemblyVersion` 与 `FileVersion`。
- 发布前必须先运行全量单元测试与自包含编译核验：
  - `dotnet test tests/PerDesktopIcons.Tests/PerDesktopIcons.Tests.csproj -c Release --nologo`
  - `dotnet build src/PerDesktopIcons/PerDesktopIcons.csproj -c Release -r win-x64 --nologo`
- 推送 `main` 并打 `vX.Y.Z` Tag 后，跟踪 GitHub Actions 的 `CI` 与 `Release` 两条流水线确认绿灯通过，并核验 `PerDesktopIcons-Win11-x64.zip`、`PerDesktopIcons-Setup.exe` 与 `SHA256SUMS.txt` 资产上线。
- **每次发布同步完善 GitHub Release 双语更新日志（英文在上、中文在下）**：流水线自动创建 Release 后，通过 `gh release edit` 补充英文主标题（`PerDesktopIcons vX.Y.Z - <Key Highlights>`）与**英文在上、中文在下（`---` 分隔）**的完整双语分节更新说明（核心改动/现象与修复、下载与升级、系统要求、注意事项与单元测试总数及对比链接），中英文需同时发布，不要只保留默认的 `Full Changelog` 单行链接。

## 工程约束

- 本项目以管理员权限运行（管理公共桌面图标），文件选择统一走 Win32 `NativeMethods.ShowOpenFileDialog`，不要替换为 UWP `FileOpenPicker`。
- UI 层全部采用 Windows App SDK 1.8 原生 WinUI 3 控件与 `Styles/FluentStyles.xaml`，避免引入额外第三方 UI NuGet 包；配色优先使用 `{ThemeResource ...}` 语义画刷以兼容浅色/深色主题。
- 涉及 WinUI 3 `AppWindow` 尺寸、最小窗口限制与自定义标题栏留白时，需按 `NativeMethods.GetDpiForWindow(hwnd)` 换算物理像素与逻辑 DIP。