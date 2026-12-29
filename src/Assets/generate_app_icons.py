# -*- coding: utf-8 -*-
"""
EdgeStudio 桌面图标与开始菜单磁贴生成器（纯数学 SDF + 超采样抗锯齿）

视觉主题：深空液态玻璃 + 品牌贴边意象（左侧磁吸轨道 + 磨砂浮窗叠层 + 右上置顶星点）
输出产物：
  - src/app.ico                  10 帧多尺寸图标 (16/20/24/32/40/48/64 DIB, 96/128/256 PNG)
  - src/Assets/Tile150x150.png   300x300 透明底开始菜单中磁贴 PNG (< 200 KB)
  - src/Assets/Tile70x70.png     140x140 透明底开始菜单小磁贴 PNG (< 200 KB)
  - 可选 --preview <path>        生成包含双底色/逐帧/模拟任务栏/模拟磁贴的实景验收图
"""

from __future__ import annotations

import argparse
import io
import math
import os
import struct
import sys
from typing import Tuple

from PIL import Image, ImageDraw, ImageFilter, ImageFont


# ---------------------------------------------------------------------------
# 基础数学与颜色工具
# ---------------------------------------------------------------------------

def clamp01(v: float) -> float:
    return 0.0 if v <= 0.0 else (1.0 if v >= 1.0 else v)


def lerp(a: float, b: float, t: float) -> float:
    return a + (b - a) * t


def smoothstep(edge0: float, edge1: float, x: float) -> float:
    t = clamp01((x - edge0) / (edge1 - edge0))
    return t * t * (3.0 - 2.0 * t)


def lerp_rgb(c0: Tuple[float, float, float], c1: Tuple[float, float, float], t: float) -> Tuple[float, float, float]:
    t = clamp01(t)
    return (
        c0[0] + (c1[0] - c0[0]) * t,
        c0[1] + (c1[1] - c0[1]) * t,
        c0[2] + (c1[2] - c0[2]) * t,
    )


def blend_over(dst: Tuple[float, float, float, float], src: Tuple[float, float, float, float]) -> Tuple[float, float, float, float]:
    """Straight RGBA src over dst."""
    sa = src[3]
    if sa <= 0.0:
        return dst
    da = dst[3]
    oa = sa + da * (1.0 - sa)
    if oa <= 0.0:
        return (0.0, 0.0, 0.0, 0.0)
    or_ = (src[0] * sa + dst[0] * da * (1.0 - sa)) / oa
    og_ = (src[1] * sa + dst[1] * da * (1.0 - sa)) / oa
    ob_ = (src[2] * sa + dst[2] * da * (1.0 - sa)) / oa
    return (or_, og_, ob_, oa)


def rounded_rect_sdf(px: float, py: float, cx: float, cy: float, hw: float, hh: float, r: float) -> float:
    dx = abs(px - cx) - (hw - r)
    dy = abs(py - cy) - (hh - r)
    ox = dx if dx > 0.0 else 0.0
    oy = dy if dy > 0.0 else 0.0
    outside = math.hypot(ox, oy)
    inside = min(max(dx, dy), 0.0)
    return outside + inside - r


def squircle_sdf(px: float, py: float, cx: float, cy: float, half: float, p: float = 4.6) -> float:
    """连续曲率超椭圆 SDF（近似距离，足够精确用于平滑抗锯齿边沿）。"""
    nx = abs(px - cx) / half
    ny = abs(py - cy) / half
    if nx == 0.0 and ny == 0.0:
        return -half
    s = (nx ** p + ny ** p) ** (1.0 / p)
    return (s - 1.0) * half


def coverage_from_sdf(d: float, aa: float) -> float:
    """SDF -> [0, 1] 平滑覆盖率。"""
    return clamp01(0.5 - d / max(aa, 1e-6))


# ---------------------------------------------------------------------------
# 核心图标渲染管线（在归一化 [0, 1] 坐标空间中渲染，再按目标分辨率超采样）
# ---------------------------------------------------------------------------

def render_icon_master(canvas_px: int, optical_tier: str = "large") -> Image.Image:
    """
    渲染单一高清 RGBA 图标母版。
    optical_tier:
      - "large":  >= 64px 全细节
      - "medium": 32 / 40 / 48px 增强描边与轨道对比度
      - "small":  16 / 20 / 24px 专用清晰布局，去掉细碎暗卡与顶栏线
    """
    # 根据尺寸档位微调光学占比（小尺寸略饱满，与 Win11 任务栏其他图标齐平）
    if optical_tier == "large":
        half = 0.4375   # 占画布 87.5%
    elif optical_tier == "medium":
        half = 0.445    # 占画布 89%
    else:
        half = 0.460    # 占画布 92%

    aa = 1.15 / canvas_px
    cx_icon = 0.5
    cy_icon = 0.5

    # 1. 生成超椭圆底座（深空曜石渐变 + 冰蓝/靛紫环境弥散光 + 顶部内侧镜面高光）
    base = Image.new("RGBA", (canvas_px, canvas_px), (0, 0, 0, 0))
    px_base = base.load()

    # 预定义色板（0..1）
    c_top_left = (0x1E / 255.0, 0x29 / 255.0, 0x42 / 255.0)   # #1E2942
    c_mid      = (0x10 / 255.0, 0x17 / 255.0, 0x2A / 255.0)   # #10172A
    c_bot_rgt  = (0x08 / 255.0, 0x0C / 255.0, 0x17 / 255.0)   # #080C17
    c_glow_cyan = (0x38 / 255.0, 0xBD / 255.0, 0xF8 / 255.0)  # #38BDF8
    c_glow_ind  = (0x63 / 255.0, 0x66 / 255.0, 0xF1 / 255.0)  # #6366F1
    c_glow_top  = (0xBA / 255.0, 0xE6 / 255.0, 0xFD / 255.0)  # #BAE6FD

    # 仅在超椭圆内计算的快速坐标
    inv_n = 1.0 / canvas_px
    for y in range(canvas_px):
        ny = (y + 0.5) * inv_n
        dy_top = ny - (cy_icon - half)
        for x in range(canvas_px):
            nx = (x + 0.5) * inv_n
            d = squircle_sdf(nx, ny, cx_icon, cy_icon, half, p=4.6)
            if d > aa:
                continue
            cov = coverage_from_sdf(d, aa)

            # 对角底色渐变
            gt = clamp01(((nx - (cx_icon - half)) + (ny - (cy_icon - half))) / (4.0 * half))
            if gt < 0.52:
                rgb = lerp_rgb(c_top_left, c_mid, gt / 0.52)
            else:
                rgb = lerp_rgb(c_mid, c_bot_rgt, (gt - 0.52) / 0.48)

            r, g, b = rgb

            # 左侧磁吸轨道背后柔和冰蓝环境光
            g1x = (nx - 0.30) / 0.34
            g1y = (ny - 0.50) / 0.42
            g1 = math.exp(-(g1x * g1x + g1y * g1y) * 1.9) * (0.28 if optical_tier != "small" else 0.34)
            r = r + (c_glow_cyan[0] - r) * g1
            g = g + (c_glow_cyan[1] - g) * g1
            b = b + (c_glow_cyan[2] - b) * g1

            # 右下方克制靛紫环境反光
            g2x = (nx - 0.72) / 0.38
            g2y = (ny - 0.72) / 0.36
            g2 = math.exp(-(g2x * g2x + g2y * g2y) * 2.1) * 0.24
            r = r + (c_glow_ind[0] - r) * g2
            g = g + (c_glow_ind[1] - g) * g2
            b = b + (c_glow_ind[2] - b) * g2

            # 右上方极其克制的冷白穹顶漫反射
            g3x = (nx - 0.46) / 0.45
            g3y = (ny - 0.14) / 0.22
            g3 = math.exp(-(g3x * g3x + g3y * g3y) * 2.2) * 0.11
            r = r + (c_glow_top[0] - r) * g3
            g = g + (c_glow_top[1] - g) * g3
            b = b + (c_glow_top[2] - b) * g3

            # 内部顶部柔和镜面微高光带（严禁在最外缘画硬边，向底部完全衰减透明）
            inner_edge = -d  # > 0 表示在超椭圆内部
            rim_band_w = 0.011 if optical_tier == "large" else (0.016 if optical_tier == "medium" else 0.020)
            if 0.0 < inner_edge < rim_band_w * 2.6:
                vert_fade = clamp01(1.0 - dy_top / (half * 1.12))
                vert_fade = vert_fade ** 2.2
                # 从内缘 1px 处轻微衰减，避免最外像素发亮造成锯齿错觉
                outer_tuck = smoothstep(0.0, rim_band_w * 0.45, inner_edge)
                inner_fall = 1.0 - smoothstep(rim_band_w * 0.45, rim_band_w * 2.3, inner_edge)
                rim_a = vert_fade * outer_tuck * inner_fall * 0.28
                if rim_a > 0.0:
                    r = r + (0.88 - r) * rim_a
                    g = g + (0.95 - g) * rim_a
                    b = b + (1.00 - b) * rim_a

            px_base[x, y] = (
                int(clamp01(r) * 255.0 + 0.5),
                int(clamp01(g) * 255.0 + 0.5),
                int(clamp01(b) * 255.0 + 0.5),
                int(clamp01(cov) * 255.0 + 0.5),
            )

    # 2. 准备内部图形几何参数（归一化坐标）
    if optical_tier == "large":
        rail_cx, rail_cy, rail_hw, rail_hh = 0.268, 0.500, 0.039, 0.228
        back_cx, back_cy, back_hw, back_hh, back_r = 0.605, 0.440, 0.165, 0.168, 0.068
        card_cx, card_cy, card_hw, card_hh, card_r = 0.578, 0.526, 0.194, 0.184, 0.074
        card_stroke = 0.017
        pin_cx, pin_cy, pin_r = 0.722, 0.340, 0.041
        draw_back_card = True
        draw_topbar_line = True
    elif optical_tier == "medium":
        rail_cx, rail_cy, rail_hw, rail_hh = 0.258, 0.500, 0.047, 0.240
        back_cx, back_cy, back_hw, back_hh, back_r = 0.612, 0.436, 0.168, 0.166, 0.066
        card_cx, card_cy, card_hw, card_hh, card_r = 0.580, 0.526, 0.205, 0.192, 0.074
        card_stroke = 0.025
        pin_cx, pin_cy, pin_r = 0.736, 0.330, 0.049
        draw_back_card = True
        draw_topbar_line = False
    else:
        # 小尺寸 16/20/24 专用清晰几何：更粗的轨道与主窗框，突出置顶星点
        rail_cx, rail_cy, rail_hw, rail_hh = 0.248, 0.500, 0.058, 0.258
        card_cx, card_cy, card_hw, card_hh, card_r = 0.594, 0.518, 0.218, 0.210, 0.078
        card_stroke = 0.040
        pin_cx, pin_cy, pin_r = 0.754, 0.298, 0.066
        draw_back_card = False
        draw_topbar_line = False

    # 3. 磁吸轨道与置顶光点的柔和外发光层（只在超椭圆 alpha 裁剪内显示）
    glow_layer = Image.new("RGBA", (canvas_px, canvas_px), (0, 0, 0, 0))
    gd = ImageDraw.Draw(glow_layer)
    rx0, ry0 = (rail_cx - rail_hw) * canvas_px, (rail_cy - rail_hh) * canvas_px
    rx1, ry1 = (rail_cx + rail_hw) * canvas_px, (rail_cy + rail_hh) * canvas_px
    gd.rounded_rectangle(
        [rx0, ry0, rx1, ry1],
        radius=rail_hw * canvas_px,
        fill=(56, 189, 248, 125 if optical_tier != "small" else 145),
    )
    # 星点光晕底
    px0, py0 = (pin_cx - pin_r * 1.45) * canvas_px, (pin_cy - pin_r * 1.45) * canvas_px
    px1, py1 = (pin_cx + pin_r * 1.45) * canvas_px, (pin_cy + pin_r * 1.45) * canvas_px
    gd.ellipse([px0, py0, px1, py1], fill=(186, 230, 253, 110))
    glow_layer = glow_layer.filter(ImageFilter.GaussianBlur(radius=canvas_px * (0.042 if optical_tier != "small" else 0.036)))

    # 裁剪光晕到超椭圆 alpha 内
    base_alpha = base.split()[3]
    glow_r, glow_g, glow_b, glow_a = glow_layer.split()
    clipped_glow_a = Image.eval(glow_a, lambda a: a)
    # 用乘法合并 alpha
    clipped_glow_a = Image.composite(clipped_glow_a, Image.new("L", (canvas_px, canvas_px), 0), base_alpha)
    glow_layer = Image.merge("RGBA", (glow_r, glow_g, glow_b, clipped_glow_a))
    base = Image.alpha_composite(base, glow_layer)

    # 4. 前景玻璃层（后层暗卡 + 前层液态玻璃主卡 + 磁吸轨道 + 置顶星点）使用逐像素 SDF 精确抗锯齿绘制
    fg = Image.new("RGBA", (canvas_px, canvas_px), (0, 0, 0, 0))
    px_fg = fg.load()

    c_rail_top = (0xBA / 255.0, 0xE6 / 255.0, 0xFD / 255.0)
    c_rail_mid = (0x38 / 255.0, 0xBD / 255.0, 0xF8 / 255.0)
    c_rail_bot = (0x63 / 255.0, 0x66 / 255.0, 0xF1 / 255.0)

    c_bdr_tl = (0xF0 / 255.0, 0xF9 / 255.0, 0xFF / 255.0)   # 亮冰白
    c_bdr_md = (0x7D / 255.0, 0xD3 / 255.0, 0xFC / 255.0)   # 冰蓝
    c_bdr_br = (0x81 / 255.0, 0x8C / 255.0, 0xF8 / 255.0)   # 冷靛

    for y in range(canvas_px):
        ny = (y + 0.5) * inv_n
        for x in range(canvas_px):
            nx = (x + 0.5) * inv_n
            acc = (0.0, 0.0, 0.0, 0.0)

            # (a) 后层半透明磨砂暗卡（拉出层次景深）
            if draw_back_card:
                db = rounded_rect_sdf(nx, ny, back_cx, back_cy, back_hw, back_hh, back_r)
                if db < aa:
                    cb = coverage_from_sdf(db, aa)
                    bt = clamp01(((nx - (back_cx - back_hw)) + (ny - (back_cy - back_hh))) / (2.0 * (back_hw + back_hh)))
                    fill_rgb = lerp_rgb((0.48, 0.64, 0.96), (0.39, 0.40, 0.95), bt)
                    acc = blend_over(acc, (fill_rgb[0], fill_rgb[1], fill_rgb[2], 0.14 * cb))
                    # 淡细边
                    b_in = -db
                    if b_in <= 0.011:
                        eb = coverage_from_sdf(b_in - 0.010, aa)
                        acc = blend_over(acc, (0.72, 0.84, 1.0, 0.30 * cb * (1.0 - eb)))

            # (b) 前层主液态玻璃卡片
            dc = rounded_rect_sdf(nx, ny, card_cx, card_cy, card_hw, card_hh, card_r)
            if dc < aa:
                cc = coverage_from_sdf(dc, aa)
                ct = clamp01(((nx - (card_cx - card_hw)) + (ny - (card_cy - card_hh))) / (2.0 * (card_hw + card_hh)))
                # 内部磨砂半透填充（左上亮霜白 -> 中段浅冰蓝 -> 右下淡冷靛）
                if ct < 0.52:
                    fr = lerp_rgb((0.92, 0.96, 1.00), (0.58, 0.78, 0.99), ct / 0.52)
                    fa = lerp(0.30 if optical_tier != "small" else 0.24, 0.13, ct / 0.52)
                else:
                    fr = lerp_rgb((0.58, 0.78, 0.99), (0.39, 0.40, 0.95), (ct - 0.52) / 0.48)
                    fa = lerp(0.13, 0.19, (ct - 0.52) / 0.48)

                # 左上玻璃斜向高光折射带
                sheen_pos = (nx - (card_cx - card_hw)) * 0.78 + (ny - (card_cy - card_hh)) * 1.15
                sheen = math.exp(-((sheen_pos - 0.09) / 0.085) ** 2) * (0.14 if optical_tier == "large" else 0.10)
                acc = blend_over(acc, (fr[0], fr[1], fr[2], fa * cc))
                if sheen > 0.002:
                    acc = blend_over(acc, (1.0, 1.0, 1.0, sheen * cc))

                # 顶部微细窗口栏装饰线（仅大尺寸）
                if draw_topbar_line:
                    bar_y = card_cy - card_hh + 0.068
                    bar_hw = card_hw * 0.42
                    bar_cx = card_cx - card_hw * 0.22
                    bar_d = rounded_rect_sdf(nx, ny, bar_cx, bar_y, bar_hw, 0.011, 0.011)
                    if bar_d < aa:
                        bc = coverage_from_sdf(bar_d, aa)
                        acc = blend_over(acc, (0.94, 0.98, 1.0, 0.48 * bc))

                # 135° 定向折射高光边框（内描边，绝不溢出外缘）
                d_inner = dc + card_stroke
                ring_cov = coverage_from_sdf(max(dc, -d_inner), aa)
                if ring_cov > 0.001:
                    if ct < 0.50:
                        brgb = lerp_rgb(c_bdr_tl, c_bdr_md, ct / 0.50)
                        ba = lerp(0.95 if optical_tier != "large" else 0.90, 0.68, ct / 0.50)
                    else:
                        brgb = lerp_rgb(c_bdr_md, c_bdr_br, (ct - 0.50) / 0.50)
                        ba = lerp(0.68, 0.52 if optical_tier == "large" else 0.68, (ct - 0.50) / 0.50)
                    acc = blend_over(acc, (brgb[0], brgb[1], brgb[2], ba * ring_cov))

            # (c) 左侧磁吸轨道（圆角胶囊，冰青 -> 天蓝 -> 微靛紫）
            dr = rounded_rect_sdf(nx, ny, rail_cx, rail_cy, rail_hw, rail_hh, rail_hw)
            if dr < aa:
                rc = coverage_from_sdf(dr, aa)
                rt = clamp01((ny - (rail_cy - rail_hh)) / (2.0 * rail_hh))
                if rt < 0.48:
                    rrgb = lerp_rgb(c_rail_top, c_rail_mid, rt / 0.48)
                else:
                    rrgb = lerp_rgb(c_rail_mid, c_rail_bot, (rt - 0.48) / 0.52)
                # 轨道左侧微弱镜面高光
                lx = clamp01(1.0 - (nx - (rail_cx - rail_hw)) / (2.0 * rail_hw))
                hi = (lx ** 2.4) * 0.24 * (1.0 - rt * 0.45)
                rrgb = lerp_rgb(rrgb, (1.0, 1.0, 1.0), hi)
                acc = blend_over(acc, (rrgb[0], rrgb[1], rrgb[2], rc))

            # (d) 右上角置顶星点（冰白发光圆点 + 轻微深色隔离环增强辨识度）
            dp = math.hypot(nx - pin_cx, ny - pin_cy) - pin_r
            halo_outer = pin_r * (0.42 if optical_tier == "small" else 0.32)
            if dp < halo_outer + aa:
                # 微淡冷光外环
                if dp >= 0.0:
                    hc = (1.0 - smoothstep(0.0, halo_outer, dp)) * 0.38
                    acc = blend_over(acc, (0.73, 0.90, 0.99, hc))
                # 实体高光圆核
                pc = coverage_from_sdf(dp, aa)
                if pc > 0.0:
                    pt = clamp01(math.hypot(nx - (pin_cx - pin_r * 0.25), ny - (pin_cy - pin_r * 0.25)) / (pin_r * 1.45))
                    prgb = lerp_rgb((1.0, 1.0, 1.0), (0.80, 0.93, 1.0), pt)
                    acc = blend_over(acc, (prgb[0], prgb[1], prgb[2], pc))

            if acc[3] > 0.0:
                px_fg[x, y] = (
                    int(clamp01(acc[0]) * 255.0 + 0.5),
                    int(clamp01(acc[1]) * 255.0 + 0.5),
                    int(clamp01(acc[2]) * 255.0 + 0.5),
                    int(clamp01(acc[3]) * 255.0 + 0.5),
                )

    return Image.alpha_composite(base, fg)


# ---------------------------------------------------------------------------
# ICO 二进制封装（16~64 帧写入标准 32-bit BGRA DIB，96/128/256 帧写入无损 PNG）
# ---------------------------------------------------------------------------

def encode_dib_ico_frame(img: Image.Image) -> bytes:
    """编码为 Windows 标准 32-bit BGRA DIB（BITMAPINFOHEADER + bottom-up XOR + 1bpp AND mask）。"""
    w, h = img.size
    rgba = img.convert("RGBA")
    px = rgba.load()

    # BITMAPINFOHEADER (40 bytes)
    header = struct.pack(
        "<IIIHHIIIIII",
        40,          # biSize
        w,           # biWidth
        h * 2,       # biHeight (XOR + AND)
        1,           # biPlanes
        32,          # biBitCount
        0,           # biCompression = BI_RGB
        0,           # biSizeImage
        0, 0, 0, 0,  # XPels, YPels, ClrUsed, ClrImportant
    )

    xor_buf = bytearray(w * h * 4)
    mask_stride = ((w + 31) // 32) * 4
    and_buf = bytearray(mask_stride * h)

    for y in range(h):
        src_y = h - 1 - y  # bottom-up
        row_xor = y * w * 4
        row_and = y * mask_stride
        for x in range(w):
            r, g, b, a = px[x, src_y]
            if a == 0:
                r = g = b = 0
                and_buf[row_and + (x >> 3)] |= (0x80 >> (x & 7))
            idx = row_xor + x * 4
            xor_buf[idx] = b
            xor_buf[idx + 1] = g
            xor_buf[idx + 2] = r
            xor_buf[idx + 3] = a

    return header + bytes(xor_buf) + bytes(and_buf)


def encode_png_ico_frame(img: Image.Image) -> bytes:
    buf = io.BytesIO()
    img.convert("RGBA").save(buf, format="PNG", optimize=True)
    return buf.getvalue()


def write_ico(path: str, frames: list[Tuple[int, Image.Image, bool]]) -> None:
    """
    frames: [(size, image, use_png), ...]
    """
    count = len(frames)
    entries = []
    blobs = []
    offset = 6 + 16 * count

    for size, img, use_png in frames:
        blob = encode_png_ico_frame(img) if use_png else encode_dib_ico_frame(img)
        w_byte = 0 if size >= 256 else size
        h_byte = 0 if size >= 256 else size
        entry = struct.pack(
            "<BBBBHHII",
            w_byte, h_byte,
            0,      # bColorCount
            0,      # bReserved
            1,      # wPlanes
            32,     # wBitCount
            len(blob),
            offset,
        )
        entries.append(entry)
        blobs.append(blob)
        offset += len(blob)

    with open(path, "wb") as f:
        f.write(struct.pack("<HHH", 0, 1, count))
        for e in entries:
            f.write(e)
        for b in blobs:
            f.write(b)


# ---------------------------------------------------------------------------
# 开始菜单磁贴导出（透明底）
# ---------------------------------------------------------------------------

def render_tile_png(master_large: Image.Image, canvas_size: int, icon_size: int, center_y_ratio: float) -> Image.Image:
    icon = master_large.resize((icon_size, icon_size), Image.Resampling.LANCZOS)
    canvas = Image.new("RGBA", (canvas_size, canvas_size), (0, 0, 0, 0))
    # 轻微柔和投影，让透明磁贴在浅色/深色主题下都悬浮立体
    shadow = Image.new("RGBA", (canvas_size, canvas_size), (0, 0, 0, 0))
    alpha = icon.split()[3]
    dark = Image.new("RGBA", (icon_size, icon_size), (3, 7, 18, 95))
    pos_x = (canvas_size - icon_size) // 2
    pos_y = int(round(canvas_size * center_y_ratio - icon_size * 0.5))
    shadow.paste(dark, (pos_x, pos_y + max(2, canvas_size // 55)), alpha)
    shadow = shadow.filter(ImageFilter.GaussianBlur(radius=canvas_size * 0.032))
    canvas = Image.alpha_composite(canvas, shadow)
    canvas.alpha_composite(icon, (pos_x, pos_y))
    return canvas


# ---------------------------------------------------------------------------
# 实景验收拼图生成（双底色 + 逐帧 1:1 + 模拟 Win11 任务栏 & 开始菜单磁贴）
# ---------------------------------------------------------------------------

def _load_font(size: int) -> ImageFont.ImageFont:
    candidates = [
        r"C:\Windows\Fonts\msyh.ttc",
        r"C:\Windows\Fonts\segoeui.ttf",
        r"C:\Windows\Fonts\arial.ttf",
    ]
    for p in candidates:
        if os.path.exists(p):
            try:
                return ImageFont.truetype(p, size)
            except OSError:
                pass
    return ImageFont.load_default()


def build_preview_sheet(
    preview_path: str,
    size_images: dict[int, Image.Image],
    tile150: Image.Image,
    tile70: Image.Image,
) -> None:
    W, H = 1280, 860
    sheet = Image.new("RGBA", (W, H), (18, 22, 32, 255))
    draw = ImageDraw.Draw(sheet)

    f_title = _load_font(22)
    f_sub = _load_font(14)
    f_label = _load_font(13)

    draw.text((36, 26), "EdgeStudio 新桌面图标 & 开始菜单磁贴验收预览", fill=(238, 244, 255, 255), font=f_title)
    draw.text((36, 56), "深空液态玻璃 + 左侧磁吸轨道 + 磨砂浮窗叠层 + 置顶星点 · 10 帧零锯齿超椭圆", fill=(148, 163, 184, 255), font=f_sub)

    # 第一行：256x256 双底色大对比
    # 深色卡片
    draw.rounded_rectangle([36, 98, 356, 418], radius=20, fill=(24, 28, 38, 255), outline=(51, 65, 85, 180), width=1)
    sheet.alpha_composite(size_images[256], (68, 122))
    draw.text((130, 388), "256×256 深色底", fill=(203, 213, 225, 255), font=f_label)

    # 浅色卡片
    draw.rounded_rectangle([380, 98, 700, 418], radius=20, fill=(241, 245, 249, 255), outline=(203, 213, 225, 255), width=1)
    sheet.alpha_composite(size_images[256], (412, 122))
    draw.text((474, 388), "256×256 浅色底", fill=(30, 41, 59, 255), font=f_label)

    # 右上：Win10/11 开始菜单磁贴实景模拟
    draw.rounded_rectangle([724, 98, 1244, 418], radius=20, fill=(28, 32, 42, 255), outline=(51, 65, 85, 180), width=1)
    draw.text((748, 118), "开始菜单磁贴实景模拟 (#0F172A)", fill=(203, 213, 225, 255), font=f_sub)

    # Win10 150x150 中磁贴模拟
    draw.rectangle([752, 158, 902, 308], fill=(15, 23, 42, 255))
    t150_disp = tile150.resize((150, 150), Image.Resampling.LANCZOS)
    sheet.alpha_composite(t150_disp, (752, 158))
    draw.text((762, 286), "EdgeStudio", fill=(241, 245, 249, 255), font=_load_font(12))
    draw.text((772, 320), "Win10 中磁贴 150", fill=(148, 163, 184, 255), font=f_label)

    # Win10 70x70 小磁贴模拟
    draw.rectangle([934, 158, 1004, 228], fill=(15, 23, 42, 255))
    t70_disp = tile70.resize((70, 70), Image.Resampling.LANCZOS)
    sheet.alpha_composite(t70_disp, (934, 158))
    draw.text((926, 240), "小磁贴 70", fill=(148, 163, 184, 255), font=f_label)

    # Win11 开始菜单固定卡片模拟
    draw.rounded_rectangle([1044, 158, 1204, 318], radius=16, fill=(43, 46, 54, 255), outline=(71, 85, 105, 120), width=1)
    sheet.alpha_composite(size_images[64], (1092, 198))
    draw.text((1084, 276), "EdgeStudio", fill=(241, 245, 249, 255), font=_load_font(14))
    draw.text((1068, 330), "Win11 开始菜单卡片", fill=(148, 163, 184, 255), font=f_label)

    # 第二行：逐帧 1:1 实寸检视（128 / 96 / 64 / 48 / 40 / 32 / 24 / 20 / 16）
    draw.rounded_rectangle([36, 444, 1244, 650], radius=20, fill=(24, 28, 38, 255), outline=(51, 65, 85, 180), width=1)
    draw.text((60, 464), "全尺寸 1:1 实寸检视（共 10 帧，16–64 为 32-bit BGRA DIB，96–256 为无损 PNG）", fill=(203, 213, 225, 255), font=f_sub)

    ordered = [128, 96, 64, 48, 40, 32, 24, 20, 16]
    cx = 64
    baseline_y = 602
    for sz in ordered:
        im = size_images[sz]
        sheet.alpha_composite(im, (cx, baseline_y - sz))
        lbl = f"{sz}px"
        draw.text((cx + max(0, (sz - 28) // 2), baseline_y + 12), lbl, fill=(148, 163, 184, 255), font=f_label)
        cx += sz + 44

    # 第三行：模拟 Win11 深色任务栏 & 浅色任务栏（含 24px / 32px 放大对比）
    # 深色任务栏
    draw.rounded_rectangle([36, 676, 628, 760], radius=16, fill=(28, 32, 40, 255), outline=(71, 85, 105, 140), width=1)
    draw.text((58, 688), "Win11 深色任务栏实景（24px / 32px）", fill=(148, 163, 184, 255), font=f_label)
    # 模拟相邻图标占位
    draw.ellipse([80, 718, 104, 742], fill=(234, 179, 8, 220))
    draw.rounded_rectangle([128, 718, 152, 742], radius=6, fill=(34, 197, 94, 230))
    sheet.alpha_composite(size_images[24], (176, 718))
    # 激活指示条
    draw.rounded_rectangle([182, 747, 194, 750], radius=1, fill=(56, 189, 248, 255))
    draw.rounded_rectangle([224, 718, 248, 742], radius=6, fill=(99, 102, 241, 220))
    # 32px 对比
    sheet.alpha_composite(size_images[32], (316, 714))
    draw.rounded_rectangle([326, 750, 338, 753], radius=1, fill=(56, 189, 248, 255))
    # 放大 4x 查看 24px 抗锯齿边缘
    zoom24 = size_images[24].resize((96, 96), Image.Resampling.NEAREST)
    draw.rounded_rectangle([498, 682, 608, 792], radius=12, fill=(18, 22, 30, 255), outline=(71, 85, 105, 180), width=1)
    sheet.alpha_composite(zoom24, (505, 689))
    draw.text((406, 720), "24px 4×→", fill=(148, 163, 184, 255), font=f_label)

    # 浅色任务栏
    draw.rounded_rectangle([652, 676, 1244, 760], radius=16, fill=(238, 242, 247, 255), outline=(203, 213, 225, 255), width=1)
    draw.text((674, 688), "Win11 浅色任务栏实景（24px / 32px）", fill=(71, 85, 105, 255), font=f_label)
    draw.ellipse([696, 718, 720, 742], fill=(234, 179, 8, 230))
    draw.rounded_rectangle([744, 718, 768, 742], radius=6, fill=(34, 197, 94, 235))
    sheet.alpha_composite(size_images[24], (792, 718))
    draw.rounded_rectangle([798, 747, 810, 750], radius=1, fill=(2, 132, 199, 255))
    draw.rounded_rectangle([840, 718, 864, 742], radius=6, fill=(99, 102, 241, 225))
    sheet.alpha_composite(size_images[32], (932, 714))
    draw.rounded_rectangle([942, 750, 954, 753], radius=1, fill=(2, 132, 199, 255))
    # 浅底 4x 放大检视
    draw.rounded_rectangle([1114, 682, 1224, 792], radius=12, fill=(241, 245, 249, 255), outline=(148, 163, 184, 200), width=1)
    sheet.alpha_composite(zoom24, (1121, 689))
    draw.text((1022, 720), "24px 4×→", fill=(71, 85, 105, 255), font=f_label)

    # 底部说明
    draw.text((36, 810), "提示：外轮廓采用连续曲率超椭圆（p=4.6），无外圈硬灰描边；所有尺寸均经 4×~8× 超采样抗锯齿下采样。", fill=(100, 116, 139, 255), font=f_sub)

    os.makedirs(os.path.dirname(os.path.abspath(preview_path)), exist_ok=True)
    sheet.convert("RGB").save(preview_path, format="PNG", optimize=True)


# ---------------------------------------------------------------------------
# 主入口
# ---------------------------------------------------------------------------

def main() -> int:
    parser = argparse.ArgumentParser(description="Generate EdgeStudio multi-size app.ico and Start Menu tile PNGs.")
    parser.add_argument("--preview", default="", help="Optional path to output visual preview contact sheet PNG.")
    args = parser.parse_args()

    assets_dir = os.path.dirname(os.path.abspath(__file__))
    src_dir = os.path.dirname(assets_dir)
    ico_path = os.path.join(src_dir, "app.ico")
    tile150_path = os.path.join(assets_dir, "Tile150x150.png")
    tile70_path = os.path.join(assets_dir, "Tile70x70.png")

    print("Rendering optical master tiers (large / medium / small)...")
    master_large = render_icon_master(1024, optical_tier="large")
    master_medium = render_icon_master(512, optical_tier="medium")
    master_small = render_icon_master(384, optical_tier="small")

    sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
    size_images: dict[int, Image.Image] = {}
    frames: list[Tuple[int, Image.Image, bool]] = []

    for sz in sizes:
        if sz >= 64:
            img = master_large.resize((sz, sz), Image.Resampling.LANCZOS)
        elif sz >= 32:
            img = master_medium.resize((sz, sz), Image.Resampling.LANCZOS)
        else:
            img = master_small.resize((sz, sz), Image.Resampling.LANCZOS)
        size_images[sz] = img
        use_png = sz >= 96
        frames.append((sz, img, use_png))

    write_ico(ico_path, frames)
    print(f"Wrote {ico_path} ({os.path.getsize(ico_path)} bytes, {len(frames)} frames)")

    tile150 = render_tile_png(master_large, canvas_size=300, icon_size=168, center_y_ratio=0.44)
    tile150.save(tile150_path, format="PNG", optimize=True)
    print(f"Wrote {tile150_path} ({os.path.getsize(tile150_path)} bytes)")

    tile70 = render_tile_png(master_large, canvas_size=140, icon_size=96, center_y_ratio=0.50)
    tile70.save(tile70_path, format="PNG", optimize=True)
    print(f"Wrote {tile70_path} ({os.path.getsize(tile70_path)} bytes)")

    if args.preview:
        build_preview_sheet(args.preview, size_images, tile150, tile70)
        print(f"Wrote preview sheet: {args.preview}")

    return 0


if __name__ == "__main__":
    sys.exit(main())
