# -*- coding: utf-8 -*-
"""
用 Python 标准库生成 PerDesktopIcons 应用图标（SVG 风格的简洁几何图形）。
输出：
  assets/app-icon.png  256x256 透明 PNG（README / GitHub 用）
  assets/app-icon.ico  多尺寸 ICO（16/24/32/48/64/128/256，托盘 / 窗口用）

设计：深蓝紫圆角方块背景 + 三层错开的窗口卡片（象征多个虚拟桌面），
每张卡片上有小色块（象征不同桌面的图标）。纯几何绘制，小尺寸下依然清晰。
"""
import os
import struct
import zlib

OUT = os.path.dirname(os.path.abspath(__file__))


def make_png(size):
    """生成 RGBA 像素并返回 PNG 字节。坐标按 256 基准等比缩放。"""
    S = 256
    scale = size / S
    # 抗锯齿：用 2x 超采样
    ss = 2
    W = size * ss
    px = [[(0, 0, 0, 0)] * W for _ in range(W)]

    def blend(x, y, color):
        if 0 <= x < W and 0 <= y < W:
            r, g, b, a = color
            sr, sg, sb, sa = px[y][x]
            if a == 255:
                px[y][x] = (r, g, b, 255)
            elif a > 0:
                na = a + sa * (255 - a) // 255
                px[y][x] = (
                    (r * a + sr * sa * (255 - a) // 255) // na,
                    (g * a + sg * sa * (255 - a) // 255) // na,
                    (b * a + sb * sa * (255 - a) // 255) // na,
                    na,
                )

    def rounded_rect(x0, y0, x1, y1, radius, color):
        # 圆角矩形填充（带超采样抗锯齿）
        for yy in range(int(y0 * ss), int(y1 * ss)):
            for xx in range(int(x0 * ss), int(x1 * ss)):
                cx = xx / ss
                cy = yy / ss
                # 圆角判定
                near_x = min(max(cx, x0 + radius), x1 - radius)
                near_y = min(max(cy, y0 + radius), y1 - radius)
                dx = cx - near_x
                dy = cy - near_y
                if dx * dx + dy * dy <= radius * radius:
                    blend(xx, yy, color)

    # 背景圆角方块（深蓝紫渐变简化为纯色 + 高光边）
    rounded_rect(16, 16, 240, 240, 48, (79, 70, 180, 255))      # c-purple 600
    rounded_rect(20, 20, 236, 60, 40, (127, 119, 221, 120))     # 顶部高光

    # 三层错开的窗口卡片（象征多虚拟桌面），从后到前
    cards = [
        (52, 52, 196, 150, (162, 158, 240, 255)),   # 最后层：浅紫
        (68, 78, 212, 176, (190, 186, 246, 255)),   # 中层：更浅
        (84, 104, 228, 202, (255, 255, 255, 255)),  # 最前层：白
    ]
    for x0, y0, x1, y1, color in cards:
        rounded_rect(x0, y0, x1, y1, 12, color)
        # 卡片顶部标题条
        rounded_rect(x0 + 8, y0 + 8, x1 - 8, y0 + 20, 4,
                     (127, 119, 221, 220) if color != (255, 255, 255, 255) else (207, 203, 246, 255))
        # 卡片内的小图标色块（象征不同桌面的快捷方式）
        for i, dot_color in enumerate([(29, 158, 117, 255), (55, 138, 221, 255), (218, 90, 48, 255)]):
            dx = x0 + 14 + i * 26
            dy = y1 - 28
            rounded_rect(dx, dy, dx + 18, dy + 18, 4, dot_color)

    # 下采样（2x 超采样 → 目标尺寸）
    out = bytearray()
    for y in range(size):
        for x in range(size):
            r = g = b = a = 0
            for sy in range(ss):
                for sx in range(ss):
                    pr, pg, pb, pa = px[y * ss + sy][x * ss + sx]
                    r += pr; g += pg; b += pb; a += pa
            n = ss * ss
            out += bytes((r // n, g // n, b // n, a // n))
    return bytes(out)


def png_chunk(tag, data):
    return (struct.pack('>I', len(data)) + tag + data +
            struct.pack('>I', zlib.crc32(tag + data) & 0xffffffff))


def to_png(rgba, w, h):
    raw = b''.join(b'\x00' + rgba[y * w * 4:(y + 1) * w * 4] for y in range(h))
    return (b'\x89PNG\r\n\x1a\n' +
            png_chunk(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 6, 0, 0, 0)) +
            png_chunk(b'IDAT', zlib.compress(raw, 9)) +
            png_chunk(b'IEND', b''))


def main():
    # 256 PNG
    rgba256 = make_png(256)
    with open(os.path.join(OUT, 'app-icon.png'), 'wb') as f:
        f.write(to_png(rgba256, 256, 256))

    # 多尺寸 ICO（内存中的 PNG 直接打包）
    sizes = [16, 24, 32, 48, 64, 128, 256]
    pngs = {}
    for s in sizes:
        pngs[s] = to_png(make_png(s), s, s)

    header = struct.pack('<HHH', 0, 1, len(sizes))
    offset = 6 + 16 * len(sizes)
    entries = b''
    for s in sizes:
        entries += struct.pack('<BBBBHHII',
                               s if s < 256 else 0, s if s < 256 else 0,
                               0, 0, 1, 32, len(pngs[s]), offset)
        offset += len(pngs[s])
    with open(os.path.join(OUT, 'app-icon.ico'), 'wb') as f:
        f.write(header + entries + b''.join(pngs[s] for s in sizes))

    print('生成完成：app-icon.png (256x256), app-icon.ico (16/24/32/48/64/128/256)')


if __name__ == '__main__':
    main()
