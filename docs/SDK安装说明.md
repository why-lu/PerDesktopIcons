# Windows SDK 安装说明

## 当前状态（2026-11-29）

**已安装完成**：Windows SDK **10.0.26100.9457**，安装路径 `D:\Windows Kits\10\`（未占用 C 盘）。

验证结果：

- `D:\Windows Kits\10\Include\10.0.26100.0\um\windows.h` 存在
- `D:\Windows Kits\10\Lib\10.0.26100.0` 存在
- 注册表 `HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots\KitsRoot10` = `D:\Windows Kits\10\`
- 项目 Release 编译通过（0 警告 0 错误）

安装包 SHA-256 校验通过：`B0BDBAD38AE74C40CCAE8CDBCF229807627FBA2BC3100BE28301C4BA884F755E`；安装验证后已删除安装包与日志。

## 手动安装步骤（换机/重装时参考）

项目也可通过 NuGet 包 `Microsoft.Windows.SDK.BuildTools 10.0.26100.9457` 编译，不装完整 SDK 也能开发。但如果你希望 VS 里也能选到 10.0.26100 SDK、并用完整的 SDK 工具（signtool、性能工具等），可以手动安装：

1. 打开官方下载页：<https://learn.microsoft.com/windows/apps/windows-sdk/downloads>
2. 在「Windows 11 — 26100 versions」 section 找到 **Windows SDK for Windows 11 (10.0.26100.9457)**（2026 年 9 月）。
3. 点击「安装程序 / Installer」下载 `winsdksetup.exe`。
4. 校验哈希（PowerShell）：

   ```powershell
   Get-FileHash "D:\downloads\winsdksetup.exe" -Algorithm SHA256
   ```

   期望值：`B0BDBAD38AE74C40CCAE8CDBCF229807627FBA2BC3100BE28301C4BA884F755E`

5. 右键以管理员身份运行；安装路径建议选 D 盘（例如 `D:\Windows Kits`），避免占用 C 盘。
6. 若安装器要求重启，先保存工作再重启；本工具本身不需要重启。

> 本机最初通过代理无法访问 `go.microsoft.com`（502/超时），安装包由用户手动下载后完成安装。新版 `winsdksetup.exe` 不识别 `/installpath` 参数，指定 D 盘路径可通过注册表 `KitsRoot10` 实现（见上方当前状态中的键值）。
