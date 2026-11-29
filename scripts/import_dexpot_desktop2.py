# -*- coding: utf-8 -*-
r"""
从 Dexpot 桌面二（CTF 桌面）配置重建 CTF 图标到当前桌面。
只新增快捷方式，不删除/覆盖任何现有文件；同名自动加序号。

来源：D:\Tools\dexpot\icons.dxi 的 [Icons2] 段
计划：docs/Dexpot桌面二导入计划.md

注意：本机 pylnk3 对"中文路径的文件"直接生成 .lnk 有 bug（会截断到父目录），
file:// 格式的 .url 实测也打不开。最终方案：这类目标用 explorer.exe 作快捷方式目标
（纯英文路径，避开 bug），把中文文件路径放在 arguments 参数里，由 Explorer 打开。
图标仍用 icon_file 指向真实文件。
"""
import os
import sys

sys.path.insert(0, r'D:\Tools\pylnk3')
import pylnk3

DESKTOP = r'C:\Users\LENOVO\Desktop'

# .lnk 快捷方式：目标路径为英文/数字（pylnk3 可靠）
LINKS = {
    'BurpSuite': r'D:\CTF\tools\BurpSuite',
    'CTF 资料': r'D:\CTF',
    'CyberChef': r'D:\CTF\tools\CyberChef.bat',
    'Ghidra 12.2': r'D:\CTF\tools\Ghidra 12.2.vbs',
    'WebSocketReflectorX': r'D:\CTF\tools\WebSocketReflectorX\wsrx-desktop.exe',
    'x64dbg': r'D:\CTF\tools\x64dbg.vbs',
    'Yakit': r'D:\CTF\tools\Yakit.bat',
}

# explorer.exe 参数方式：目标路径含中文（.lnk 直接指向中文路径有 bug）
EXPLORER_LINKS = {
    'ffuf 爆破助手': r'D:\CTF\tools\ffuf 爆破助手.bat',
    'Writeup模版.md': r'D:\CTF\资料\Writeup模版.md',
    '图片隐写工具清单.html': r'D:\CTF\stego\图片隐写工具清单.html',
}

# 网址快捷方式
WEB_URLS = {
    'ctfhub': 'https://www.ctfhub.com/',
    'L@pis CTF 终端': 'http://192.168.9.37:9527/',
}
# github / GitHub 已在桌面（Dexpot 桌面一遗留），不重复创建


def unique_path(name, ext):
    path = os.path.join(DESKTOP, name + ext)
    if not os.path.exists(path):
        return path
    i = 2
    while True:
        candidate = os.path.join(DESKTOP, f'{name} ({i}){ext}')
        if not os.path.exists(candidate):
            return candidate
        i += 1


def make_lnk(name, target):
    if not os.path.exists(target):
        print(f'SKIP {name}: 目标不存在')
        return
    path = unique_path(name, '.lnk')
    try:
        work_dir = os.path.dirname(target) if os.path.isfile(target) else target
        pylnk3.for_file(target, path, description=name,
                        icon_file=target, work_dir=work_dir)
        print(f'OK   {os.path.basename(path)} -> {target}')
    except Exception as ex:
        print(f'FAIL {name}: {ex}')


def make_explorer_lnk(name, target):
    """中文路径目标：用 explorer.exe 打开，路径放参数里（避开 pylnk3 中文 bug）。"""
    if not os.path.exists(target):
        print(f'SKIP {name}: 目标不存在')
        return
    path = unique_path(name, '.lnk')
    try:
        pylnk3.for_file(r'C://Windows//explorer.exe', path,
                        arguments=f'"{target}"', description=name,
                        icon_file=target)
        # 验证：目标应是 explorer.exe，参数里的文件应存在
        lnk = pylnk3.parse(path)
        arg_path = lnk.arguments.strip('"')
        ok = lnk.path.lower().endswith('explorer.exe') and os.path.exists(arg_path)
        print(('OK  ' if ok else 'BAD '), os.path.basename(path), '->', arg_path)
    except Exception as ex:
        print(f'FAIL {name}: {ex}')


def make_url(name, url):
    path = unique_path(name, '.url')
    content = f'[InternetShortcut]\r\nURL={url}\r\nIconIndex=0\r\n'
    with open(path, 'w', encoding='utf-8') as f:
        f.write(content)
    print(f'OK   {os.path.basename(path)} -> {url}')


def main():
    print('=== 从 Dexpot 桌面二重建 CTF 图标 ===')
    for name, target in LINKS.items():
        make_lnk(name, target)
    for name, target in EXPLORER_LINKS.items():
        make_explorer_lnk(name, target)
    for name, url in WEB_URLS.items():
        make_url(name, url)
    print('=== 完成 ===')


if __name__ == '__main__':
    main()
