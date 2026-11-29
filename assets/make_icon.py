# -*- coding: utf-8 -*-
"""
用 Python 标准库生成 PerDesktopIcons 应用图标（纯几何绘制，无第三方依赖）。
输出 app-icon.png (256x256) 和 app-icon.ico (多尺寸)。

关键：小尺寸（16/24/32）用简化图形——大尺寸的三层卡片缩到 16px 会糊成色块，
托盘图标必须单独设计：一个大窗口轮廓 + 内部彩色条，保证小尺寸清晰。
"""
import os
import struct
import zlib

OUT = os.path.dirname(os.path.abspath(__file__))


def render(size):
    """生成 RGBA 像素 bytes。"""
    S = 256
    scale = size / S
    ss = 3  # 3x 超采样抗锯齿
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

    def rr(x0, y0, x1, y1, radius, color):
        # 坐标按 256 基准，转换到超采样像素
        X0, Y0, X1, Y1 = x0*scale*ss, y0*scale*ss, x1*scale*ss, y1*scale*ss
        R = radius*scale*ss
        for yy in range(int(Y0), int(Y1)):
            for xx in range(int(X0), int(X1)):
                nx = min(max(xx, X0+R), X1-R)
                ny = min(max(yy, Y0+R), Y1-R)
                if (xx-nx)**2 + (yy-ny)**2 <= R*R:
                    blend(xx, yy, color)

    if size <= 32:
        # ===== 小尺寸简化版：大窗口 + 三条彩色，保证 16px 清晰 =====
        rr(24, 24, 232, 232, 40, (79, 70, 180, 255))       # 深蓝紫背景
        rr(56, 72, 200, 192, 12, (255, 255, 255, 255))     # 白色窗口
        rr(70, 86, 186, 106, 6, (190, 186, 246, 255))      # 标题条
        # 三个彩色块，间距大
        rr(70, 132, 94, 156, 5, (29, 158, 117, 255))       # 绿
        rr(104, 132, 128, 156, 5, (55, 138, 221, 255))     # 蓝
        rr(138, 132, 162, 156, 5, (218, 90, 48, 255))      # 橙
    else:
        # ===== 大尺寸完整版：三层错开窗口 =====
        rr(16, 16, 240, 240, 48, (79, 70, 180, 255))
        rr(20, 20, 236, 60, 40, (127, 119, 221, 120))
        cards = [
            (52, 52, 196, 150, (162, 158, 240, 255)),
            (68, 78, 212, 176, (190, 186, 246, 255)),
            (84, 104, 228, 202, (255, 255, 255, 255)),
        ]
        for x0, y0, x1, y1, color in cards:
            rr(x0, y0, x1, y1, 12, color)
            rr(x0+8, y0+8, x1-8, y0+20, 4,
               (207, 203, 246, 255) if color == (255, 255, 255, 255) else (127, 119, 221, 220))
            for i, c in enumerate([(29,158,117,255), (55,138,221,255), (218,90,48,255)]):
                dx = x0+14+i*26
                dy = y1-28
                rr(dx, dy, dx+18, dy+18, 4, c)

    # 下采样
    out = bytearray()
    for y in range(size):
        for x in range(size):
            r=g=b=a=0
            for sy in range(ss):
                for sx in range(ss):
                    pr,pg,pb,pa = px[y*ss+sy][x*ss+sx]
                    r+=pr; g+=pg; b+=pb; a+=pa
            n = ss*ss
            out += bytes((r//n, g//n, b//n, a//n))
    return bytes(out)


def png_chunk(tag, data):
    return struct.pack('>I', len(data)) + tag + data + struct.pack('>I', zlib.crc32(tag+data) & 0xffffffff)


def to_png(rgba, w, h):
    raw = b''.join(b'\x00' + rgba[y*w*4:(y+1)*w*4] for y in range(h))
    return (b'\x89PNG\r\n\x1a\n' +
            png_chunk(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 6, 0, 0, 0)) +
            png_chunk(b'IDAT', zlib.compress(raw, 9)) +
            png_chunk(b'IEND', b''))


def main():
    with open(os.path.join(OUT, 'app-icon.png'), 'wb') as f:
        f.write(to_png(render(256), 256, 256))

    sizes = [16, 24, 32, 48, 64, 128, 256]
    pngs = {s: to_png(render(s), s, s) for s in sizes}
    header = struct.pack('<HHH', 0, 1, len(sizes))
    offset = 6 + 16*len(sizes)
    entries = b''
    for s in sizes:
        entries += struct.pack('<BBBBHHII', s if s<256 else 0, s if s<256 else 0, 0, 0, 1, 32, len(pngs[s]), offset)
        offset += len(pngs[s])
    with open(os.path.join(OUT, 'app-icon.ico'), 'wb') as f:
        f.write(header + entries + b''.join(pngs[s] for s in sizes))
    print('生成完成：app-icon.png + app-icon.ico (16/24/32/48/64/128/256)')


if __name__ == '__main__':
    main()
