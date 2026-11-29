# PerDesktopIcons

一个 Windows 桌面增强工具：**让每个虚拟桌面拥有自己的一套软件图标**，像原生桌面一样自由拖动、双击启动。

- 主体：C# + WinUI 3（Windows App SDK 1.8.x），未打包（unpackaged）部署。
- 图标层：Win32 分层窗口（layered window）+ GDI 绘制，空白处鼠标穿透。
- 虚拟桌面：基于 MIT 许可的 [Slions/VirtualDesktop](https://github.com/Slion/VirtualDesktop) 封装，带系统版本探测与降级链。
- 只参考 Dexpot 的**功能行为**；Dexpot 为闭源软件，本项目不包含也不复制其任何代码。

## 功能（首版）

- [x] 托盘常驻、全局热键切换虚拟桌面（Ctrl+Alt+1~4 / ← / →）
- [x] 每个桌面独立图标配置，切换桌面自动同步
- [x] 图标自由拖动，位置按「桌面 + 虚拟屏幕坐标」持久化
- [x] 双击/单击启动程序，右键菜单（打开、打开文件位置、删除、网格吸附、显示/隐藏、设置）
- [x] 从资源管理器拖入 `.lnk` / `.exe` 创建图标；也可在设置窗口用文件选择器添加
- [x] 多显示器支持（虚拟屏幕坐标，副屏可在主屏左侧）
- [x] 设置窗口：图标大小、网格吸附、显示/隐藏、桌面切换
- [ ] 每桌面壁纸、开机自启开关的 UI（计划中）
- [ ] MSIX 打包与签名（计划中）

## 目录结构

```
src/PerDesktopIcons/
  App.xaml(.cs)         WinUI 应用入口
  MainWindow.xaml(.cs)  设置窗口
  Program.cs            未打包应用入口
  Models/               配置模型
  Services/
    AppHost.cs          总装配
    ConfigService.cs    %LOCALAPPDATA%\PerDesktopIcons\config.json
    DesktopService.cs   虚拟桌面封装 + 官方 IVirtualDesktopManager
    DesktopOverlay.cs   分层窗口图标层
    TrayHost.cs         托盘 + 全局热键
  Native/NativeMethods.cs  Win32 P/Invoke
```

## 环境与构建

需要：

- Visual Studio 2026（已验证 18.12.1）或 .NET SDK 8+/11+
- Windows 11 SDK（10.0.26100 或更高）——本机已安装 10.0.26100.9457 到 `D:\Windows Kits\10\`；项目同时保留 NuGet 包 `Microsoft.Windows.SDK.BuildTools 10.0.26100.9457` 兜底编译依赖
- Windows 10/11 64 位（目标系统建议 Win11 24H2+）

```bash
dotnet restore src/PerDesktopIcons/PerDesktopIcons.csproj
dotnet build src/PerDesktopIcons/PerDesktopIcons.csproj -c Debug
dotnet run --project src/PerDesktopIcons/PerDesktopIcons.csproj
```

若手动安装完整 Windows SDK：官方下载页 <https://learn.microsoft.com/windows/apps/windows-sdk/downloads>，选择 **Windows SDK for Windows 11 (10.0.26100.9457)**。安装包 SHA-256：`B0BDBAD38AE74C40CCAE8CDBCF229807627FBA2BC3100BE28301C4BA884F755E`。

## 已知限制

- Windows 没有公开的虚拟桌面管理 API；枚举/切换依赖未公开 COM 接口，系统大版本更新后可能需要升级 `Slions.VirtualDesktop`。
- 本工具**不会自动创建或删除**系统虚拟桌面；只接管已存在的桌面。
- 图标层只拦截图标区域鼠标消息；拖入文件时请把文件放到图标或左上角「＋ 添加」磁贴上。
- 未打包应用不会自动开机自启；开机自启 UI 会在后续版本提供。

## 第三方依赖与许可证

| 依赖 | 许可证 | 用途 |
| --- | --- | --- |
| Microsoft.WindowsAppSDK | MIT | WinUI 3 运行时与控件 |
| Microsoft.Windows.SDK.BuildTools | MIT | Windows SDK 编译工具 |
| Slions.VirtualDesktop | MIT | 虚拟桌面枚举/切换/事件 |
| Dexpot | 专有软件（仅功能参考） | 未使用其代码 |

本项目源码采用 MIT 许可证。
