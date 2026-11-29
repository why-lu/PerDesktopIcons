# Windows SDK 安装说明

项目通过 NuGet 包 `Microsoft.Windows.SDK.BuildTools 10.0.26100.9457` 获取编译依赖，**大多数情况下无需手动安装完整 Windows SDK**——直接 `dotnet build` 即可。

## 何时需要完整 SDK

如果你希望 Visual Studio 里能选到 10.0.26100 SDK，或需要 `signtool.exe`、性能工具等完整工具链，才需要手动安装。

## 安装步骤

1. 打开官方下载页：<https://learn.microsoft.com/windows/apps/windows-sdk/downloads>
2. 在「Windows 11 — 26100 versions」区找到 **Windows SDK for Windows 11 (10.0.26100)**，下载 `winsdksetup.exe`
3. 校验哈希（可选，官方页面有对应版本的 SHA-256）：

   ```powershell
   Get-FileHash .\winsdksetup.exe -Algorithm SHA256
   ```

4. 右键以管理员身份运行。安装路径建议选非系统盘（例如 `D:\Windows Kits`），避免占用 C 盘。
5. 若安装器要求重启，先保存工作再重启。

> 新版 `winsdksetup.exe` 不识别 `/installpath` 参数；想装到非默认盘，可先设置注册表
> `HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots\KitsRoot10`
> 指向目标路径再安装。

## 版本不匹配怎么办

如果本机没有 10.0.26100，可修改 `src/PerDesktopIcons/PerDesktopIcons.csproj` 的 `TargetFramework` 到本机已有版本（例如 `net8.0-windows10.0.22621.0`），然后重新 `dotnet restore`。部分 API 可能需要适配。
