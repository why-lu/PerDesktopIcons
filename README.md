# PerDesktopIcons

让每个 Windows 虚拟桌面拥有**自己的一套原生桌面图标**，切换桌面时图标自动更换，位置与顺序保持不变。

- 主体：C# + WinUI 3（Windows App SDK 1.8.x），未打包（unpackaged）部署。
- 图标模式：**A2 原生桌面图标**（Dexpot 思路）——图标文件按桌面分组存放，切换时在真实桌面与分组文件夹之间移动。
- 位置还原：通过 Shell 官方 `IFolderView::SelectAndPositionItems` 保存/还原每个图标坐标；失败时退化为固定网格顺序。
- 虚拟桌面：基于 MIT 许可的 [Slions/VirtualDesktop](https://github.com/Slion/VirtualDesktop) 封装，带系统版本探测。
- 只参考 Dexpot 的**功能行为**；Dexpot 为闭源软件，本项目不包含也不复制其任何代码。

## 重要：备份与回滚

启用 A2 前已完整备份桌面（逐文件 SHA-256 校验通过）：

- 备份位置：`D:\PerDesktopIcons_Backup\Desktop_20261129_1112\`
- 内容：用户桌面 24 项 + 公共桌面 6 项，共 297 MB
- 恢复方法：把备份里的 `UserDesktop\*` 复制回 `C:\Users\LENOVO\Desktop\`，`PublicDesktop\*` 复制回 `C:\Users\Public\Desktop\`

最新备份：`D:\PerDesktopIcons_Backup\Desktop_20261129_1147\`（纳入公共桌面管理前）。

程序同时管理**用户桌面**和**公共桌面** `C:\Users\Public\Desktop`；“此电脑 / 回收站 / 网络”等 Shell 虚拟项不是文件，永不改动。退出程序时会把最初的桌面图标恢复回去。

**注意**：公共桌面 `C:\Users\Public\Desktop` 只有管理员可写，因此程序在 `app.manifest` 中声明了 `requireAdministrator`，启动时会弹 UAC。请点“是”，否则公共桌面图标无法随桌面切换移入/移回。

## 功能

- [x] 托盘常驻、全局热键切换虚拟桌面（Ctrl+Alt+1~4 / ← / →）
- [x] 每个桌面独立图标集合，切换桌面自动换图标
- [x] 保存并还原每个桌面图标的坐标/顺序（Explorer 原生图标）
- [x] 设置窗口添加 `.lnk` / `.exe`（`.exe` 自动生成快捷方式）、删除、上下调整顺序
- [x] Ctrl+Alt+S 显示/隐藏当前桌面图标
- [x] 误删图标可撤销：设置窗口“撤销删除 (Ctrl+Z)”按钮或 Ctrl+Z（删除时自动备份到 `D:\PerDesktopIcons\Undo`，撤销记录持久化，重启后仍可撤销；超过 7 天的备份自动清理）
- [x] 开机自启开关：设置窗口“桌面管理”页（写 HKCU Run 项，不影响系统配置）
- [x] 托盘右键“切换桌面”子菜单，直接切换到桌面 1/2/3（当前桌面带勾选标记）
- [x] 实时自动同步：往桌面拖入/新建文件，约 1 秒内自动归入当前桌面（5 秒定时兜底）
- [x] 图标库：独立分页，汇总所有被管理的图标，用 `SHGetFileInfo` 显示**文件的真实图标**（含 .lnk/.url/.exe 及快捷方式箭头）；支持多选，选中后点“加入当前桌面”批量复制过去
- [x] 公共桌面图标纳入管理（需管理员权限）
- [x] 关闭设置窗口只隐藏窗口，程序继续在托盘运行；仅托盘菜单“退出”结束进程
- [x] 运行日志（可选开关，写 `%LOCALAPPDATA%\PerDesktopIcons\app.log`，超过 1MB 自动轮转）
- [x] 核心布局逻辑单元测试（16 个用例，`dotnet test tests/PerDesktopIcons.Tests`）
- [ ] 每桌面壁纸（计划中）
- [x] ~~MSIX 打包与签名~~ —— **决定不做**：MSIX 应用不能以管理员权限运行，而本项目必须提权才能管理公共桌面 `C:\Users\Public\Desktop`。为保留公共桌面功能，继续采用未打包部署（启动弹 UAC 是预期行为）。

## 目录结构

```
src/PerDesktopIcons/
  App.xaml(.cs)         WinUI 应用入口
  MainWindow.xaml(.cs)  设置窗口
  Models/               配置模型（含 IconPosition）
  Services/
    AppHost.cs                 总装配
    ConfigService.cs           %LOCALAPPDATA%\PerDesktopIcons\config.json
    DesktopService.cs          虚拟桌面封装 + 官方 IVirtualDesktopManager
    DesktopIconSyncService.cs  A2：按桌面移动图标文件
    DesktopIconLayout.cs       IFolderView 读写桌面图标位置
    TrayHost.cs                托盘 + 全局热键
    DesktopOverlay.cs          旧版 A1 覆盖层实现（保留备用，当前不启用）
  Native/NativeMethods.cs      Win32 P/Invoke
```

图标分组文件夹：`D:\PerDesktopIcons\DesktopIcons\<桌面GUID>\User\` 与 `\Public\`（按来源分开，避免同名冲突）

## 环境与构建

- Visual Studio 2026（已验证 18.12.1）或 .NET SDK 8+/11+
- Windows 11 SDK 10.0.26100.9457（已安装到 `D:\Windows Kits\10\`）
- Windows 11 64 位

```bash
dotnet restore src/PerDesktopIcons/PerDesktopIcons.csproj
dotnet build src/PerDesktopIcons/PerDesktopIcons.csproj -c Debug
dotnet run --project src/PerDesktopIcons/PerDesktopIcons.csproj
```

## 已知限制

- Windows 没有公开的虚拟桌面管理 API；枚举/切换依赖未公开 COM 接口，系统大版本更新后可能需要升级 `Slions.VirtualDesktop`。
- 本工具不会自动创建或删除系统虚拟桌面；只接管已存在的桌面。
- 切换桌面时图标文件会移动，Explorer 可能有短暂刷新；图标位置用 Shell 接口还原，若系统不支持则退化为固定网格。
- 未打包应用不会自动开机自启；开机自启 UI 会在后续版本提供。

## 第三方依赖与许可证

| 依赖 | 许可证 | 用途 |
| --- | --- | --- |
| Microsoft.WindowsAppSDK | MIT | WinUI 3 运行时与控件 |
| Microsoft.Windows.SDK.BuildTools | MIT | Windows SDK 编译工具 |
| Slions.VirtualDesktop | MIT | 虚拟桌面枚举/切换/事件 |
| Dexpot | 专有软件（仅功能参考） | 未使用其代码 |

本项目源码采用 MIT 许可证。
