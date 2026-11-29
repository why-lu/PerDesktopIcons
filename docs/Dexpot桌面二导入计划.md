# Dexpot 桌面二（CTF 桌面）图标导入计划

来源：`D:\Tools\dexpot\icons.dxi` 的 `[Icons2]` 段（28 项，2026-11-29 11:01）。
说明：Dexpot 已停用，其图标快捷方式文件大多不剩；本计划按图标名重新映射到真实文件/网址，
在当前桌面重建快捷方式，并按 Dexpot 原坐标排布。

## 导入清单

坐标是 Dexpot 原值（列宽 115、行高 147，8 行/列）。"此电脑/回收站"是系统虚拟项，跳过。

| # | 图标名 | 原坐标 | 目标 | 处理方式 |
|---|--------|--------|------|----------|
| 1 | BurpSuite | (0,152) | `D:\CTF\tools\BurpSuite` | 建文件夹快捷方式 |
| 2 | CTF 资料 | (0,299) | `D:\CTF` | 建文件夹快捷方式 |
| 3 | ctfhub | (0,446) | `https://www.ctfhub.com/` | 建 .url |
| 4 | CyberChef | (0,593) | `D:\CTF\tools\CyberChef.bat` | 建快捷方式 |
| 5 | Docker Desktop.exe | (0,740) | `C:\Users\LENOVO\Desktop\Docker Desktop.lnk` | 复制现有快捷方式 |
| 6 | ffuf 爆破助手 | (0,887) | `D:\CTF\tools\ffuf 爆破助手.bat` | 建快捷方式 |
| 7 | Ghidra 12.2 | (0,1034) | `D:\CTF\tools\Ghidra 12.2.vbs` | 建快捷方式 |
| 8 | github | (0,1181) | `https://github.com/` | 建 .url |
| 9 | IntelliJ IDEA 2025.2.6.3 | (0,1328) | 未找到 | **跳过** |
| 10 | L@pis CTF 终端 | (115,5) | `http://192.168.9.37:9527/` | 建 .url |
| 11 | WebSocketReflectorX | (115,152) | `D:\CTF\tools\WebSocketReflectorX\wsrx-desktop.exe` | 建快捷方式 |
| 12 | why.WP.pdf | (115,299) | 未找到 | **跳过** |
| 13 | Writeup模版.md | (115,446) | `D:\CTF\资料\Writeup模版.md` | 建快捷方式 |
| 14 | x64dbg | (115,593) | `D:\CTF\tools\x64dbg.vbs` | 建快捷方式 |
| 15 | Yakit | (115,740) | `D:\CTF\tools\Yakit.bat` | 建快捷方式 |
| 16 | 图片隐写工具清单.html | (115,887) | `D:\CTF\stego\图片隐写工具清单.html` | 建快捷方式 |
| 17 | Dev-C++ | (115,1034) | `C:\Users\LENOVO\Desktop\Dev-C++.lnk` | 复制现有快捷方式 |
| 18 | EV录屏 | (115,1181) | 未找到 | **跳过** |
| 19 | GitHub | (115,1328) | `https://github.com/` | 建 .url（与 #8 同名冲突，加序号） |
| 20 | MarkText | (230,5) | `C:\Users\LENOVO\Desktop\MarkText.lnk` | 复制现有快捷方式 |
| 21 | WorkBuddy | (230,152) | `C:\Users\LENOVO\Desktop\WorkBuddy.lnk` | 复制现有快捷方式 |
| 22 | VMware Workstation Pro | (230,299) | `C:\Users\Public\Desktop\VMware Workstation Pro.lnk` | 复制现有快捷方式 |
| 23 | Microsoft Edge | (230,593) | `C:\Users\Public\Desktop\Microsoft Edge.lnk` | 复制现有快捷方式 |
| 24 | 微信 | (230,740) | `C:\Users\Public\Desktop\微信.lnk` | 复制现有快捷方式 |
| 25 | 火绒安全软件 | (230,887) | `C:\Users\Public\Desktop\火绒安全软件.lnk` | 复制现有快捷方式 |
| 26 | 网易有道翻译 | (230,1034) | `C:\Users\Public\Desktop\网易有道翻译.lnk` | 复制现有快捷方式 |

**跳过 4 项**：IntelliJ IDEA、why.WP.pdf、EV录屏（目标不存在）；此电脑/回收站（系统虚拟项）。
**实际导入 24 项**。

## 执行前的安全措施

1. 当前桌面文件已完整备份在 `D:\PerDesktopIcons_Backup\Desktop_20261129_1147\`（297MB）。
2. 导入只**新增**快捷方式，不删除、不覆盖任何现有文件；同名自动加序号。
3. 若当前有程序在运行（PerDesktopIcons），导入的图标会被它当作"新文件"纳入当前桌面——这是期望行为。

## 坐标说明

Dexpot 的 y 坐标最大 1328，远超单屏高度（1080）。原配置可能：
- 用了多显示器（垂直排列），或
- y 单位是 1.5 倍缩放（1328 / 1.5 ≈ 885，接近 1080）

导入时**不强行套用原坐标**：先按 Dexpot 的列/行顺序放置（每列 8 个），
保证排列顺序一致；如需精确坐标，可在桌面上手动调整，PerDesktopIcons 会保存。
