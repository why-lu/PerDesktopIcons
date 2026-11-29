# Windows SDK 手动安装说明（可选）

项目已经通过 NuGet 包 `Microsoft.Windows.SDK.BuildTools 10.0.26100.9457` 成功编译，不装完整 SDK 也能开发。但如果你希望 VS 里也能选到 10.0.26100 SDK、并用完整的 SDK 工具（signtool、性能工具等），可以手动安装：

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

> 本机当前环境通过代理无法访问 `download.microsoft.com` / `go.microsoft.com`（502/超时），所以由我下载安装包的步骤被网络策略阻断，需要你手动执行以上第 1–5 步。
