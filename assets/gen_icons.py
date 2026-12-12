#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
YGZip brand asset generator (idempotent, safe to re-run).

Everything in this directory is produced from one geometry source:
  logo.svg, logo-mark.svg, logo-mono.svg, logo-wordmark.svg
  logo-16/24/32/48/64/128/256/512.png
  logo.ico                        multi-size 16/24/32/48/64/128/256
                                  (32-bit DIB frames 16..128 + PNG frame 256)
  logo-16-zoom.png                nearest-neighbour 8x of the 16px render
  preview-dark.png / preview-light.png   legibility sheet on dark / light ground
  palette.json                    machine-readable palette

Geometry: canvas 256, container rx=44, mark inside the 62% safe area.
Raster: 4x supersample then LANCZOS; <=24px uses the simplified mark.

Run:  D:\\pyyyyyy\\python.exe Q:\\YGZip\\assets\\gen_icons.py
"""
from __future__ import annotations

import io
import json
import math
import os
import struct
from PIL import Image, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))

# ---------------------------------------------------------------- palette
PALETTE = {
    "primary": "#2A5FE8",
    "primaryPressed": "#1F4BC4",
    "accent": "#5AC8FA",
    "bg": "#F7F8FA",
    "bgDark": "#0B0F14",
    "surface": "#FFFFFF",
    "surfaceDark": "#141A21",
    "text": "#1B1F24",
    "textDark": "#E9EDF2",
    "muted": "#6B7280",
    "border": "#E5E7EB",
    "danger": "#CE3238",
    "success": "#1F7F55",
    "mutedDark": "#9AA4B2",
    "borderDark": "#232B35",
    "primaryOnDark": "#6E93FF",
}
FONT_STACK = "Segoe UI Semibold, Segoe UI, Segoe, Arial, sans-serif"


def rgb(h: str):
    h = h.lstrip("#")
    return tuple(int(h[i:i + 2], 16) for i in (0, 2, 4))


def lum(h: str) -> float:
    def ch(c: float) -> float:
        c /= 255.0
        return c / 12.92 if c <= 0.03928 else ((c + 0.055) / 1.055) ** 2.4
    r, g, b = rgb(h)
    return 0.2126 * ch(r) + 0.7152 * ch(g) + 0.0722 * ch(b)


def contrast(a: str, b: str) -> float:
    la, lb = lum(a), lum(b)
    hi, lo = max(la, lb), min(la, lb)
    return (hi + 0.05) / (lo + 0.05)


# ---------------------------------------------------------------- geometry
CONTAINER_R = 44.0
# Hero mark box: 132 x 152, centred -> x 62..194, y 52..204.
# 152/256 = 59%  -> inside the 62% safe area (158.7 px).
BAR_X0, BAR_X1 = 62.0, 194.0
BAR_T, BAR_B = 52.0, 204.0
STROKE = 27.0
AIR = 6.0          # air between the diagonal's flat ends and the bars


def _quad(a, b, hw):
    """Thick segment a->b as a 4-point polygon."""
    dx, dy = b[0] - a[0], b[1] - a[1]
    n = math.hypot(dx, dy) or 1.0
    px, py = -dy / n * hw, dx / n * hw
    return [
        (a[0] + px, a[1] + py), (b[0] + px, b[1] + py),
        (b[0] - px, b[1] - py), (a[0] - px, a[1] - py),
    ]


def mark_full():
    """Hero mark: a Z built from three separated strokes (folded sheets).
    Top bar, bottom bar, and a diagonal whose ends are cut flat, parallel to the
    bars, leaving 10 units of air at each fold. Below ~64px the air closes
    optically by itself, so the mark degrades into a solid Z."""
    s = STROKE
    polys = [
        [(BAR_X0, BAR_T), (BAR_X1, BAR_T), (BAR_X1, BAR_T + s), (BAR_X0, BAR_T + s)],
        [(BAR_X0, BAR_B - s), (BAR_X1, BAR_B - s), (BAR_X1, BAR_B), (BAR_X0, BAR_B)],
    ]
    # diagonal as a parallelogram with horizontal caps
    y_top = BAR_T + s + AIR          # 89
    y_bot = BAR_B - s - AIR          # 167
    x_right = BAR_X1
    angle = math.radians(42.0)
    w_h = s / math.sin(angle)        # horizontal thickness to keep 27 perpendicular
    run = (y_bot - y_top) / math.tan(angle)
    polys.append([
        (x_right, y_top),
        (x_right - w_h, y_top),
        (x_right - run - w_h, y_bot),
        (x_right - run, y_bot),
    ])
    return polys


def mark_small():
    """16/24px: no air gaps, +26% stroke weight, tighter box (160x152) so the
    mark still reads at a 1.7px stroke."""
    x0, y0, x1, y1 = 48.0, 52.0, 208.0, 204.0
    s = 34.0
    polys = [
        [(x0, y0), (x1, y0), (x1, y0 + s), (x0, y0 + s)],
        [(x0, y1 - s), (x1, y1 - s), (x1, y1), (x0, y1)],
    ]
    a = (x1 - s / 2, y0 + s)
    b = (x0 + s / 2, y1 - s)
    polys.append(_quad(a, b, s / 2))
    return polys


SMALL_MAX = 48


def mark_for(size: int):
    return mark_small() if size <= SMALL_MAX else mark_full()


def path_d(polys) -> str:
    return " ".join(
        "M " + " L ".join(f"{x:.2f} {y:.2f}" for x, y in p) + " Z" for p in polys
    )


def svg_mark(fill: str) -> str:
    return (f'  <path d="{path_d(mark_full())}" fill="{fill}" '
            f'stroke="{fill}" stroke-width="0" stroke-linejoin="round"/>')


# ---------------------------------------------------------------- raster
SS = 4


def rounded_mask(size: int, r: float) -> Image.Image:
    ss = size * SS
    im = Image.new("L", (ss, ss), 0)
    ImageDraw.Draw(im).rounded_rectangle([0, 0, ss - 1, ss - 1], radius=r * SS, fill=255)
    return im.resize((size, size), Image.LANCZOS)


def draw_mark(size: int, colour=(255, 255, 255, 255)) -> Image.Image:
    ss = size * SS
    im = Image.new("RGBA", (ss, ss), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    k = ss / 256.0
    for poly in mark_for(size):
        d.polygon([(x * k, y * k) for x, y in poly], fill=colour)
    return im.resize((size, size), Image.LANCZOS)


def render_logo(size: int, bg: str | None = None, fg=(255, 255, 255, 255),
                keep_alpha: bool = True) -> Image.Image:
    """Rounded-square container + mark. bg=None -> primary container."""
    if bg is None:
        base = Image.new("RGBA", (size, size), (*rgb(PALETTE["primary"]), 255))
        base.putalpha(rounded_mask(size, CONTAINER_R))
    else:
        base = Image.new("RGBA", (size, size), (0, 0, 0, 0))
        base.paste(Image.new("RGBA", (size, size), (*rgb(bg), 255)), (0, 0),
                   rounded_mask(size, CONTAINER_R))
    base.alpha_composite(draw_mark(size, fg))
    if not keep_alpha:
        base = base.convert("RGB")
    return base


# ---------------------------------------------------------------- SVG output
def write_svgs():
    primary, text_dark = PALETTE["primary"], PALETTE["text"]
    logo = f'''<?xml version="1.0" encoding="UTF-8"?>
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256" width="256" height="256" role="img" aria-label="YGZip">
  <title>YGZip</title>
  <rect x="0" y="0" width="256" height="256" rx="{CONTAINER_R:g}" ry="{CONTAINER_R:g}" fill="{primary}"/>
{svg_mark("#FFFFFF")}
</svg>
'''
    mark = f'''<?xml version="1.0" encoding="UTF-8"?>
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256" width="256" height="256" role="img" aria-label="YGZip mark">
  <title>YGZip mark</title>
{svg_mark(primary)}
</svg>
'''
    mono = f'''<?xml version="1.0" encoding="UTF-8"?>
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256" width="256" height="256" role="img" aria-label="YGZip mark (reversed)">
  <title>YGZip mark (mono reversed)</title>
{svg_mark("#FFFFFF")}
</svg>
'''
    wordmark = f'''<?xml version="1.0" encoding="UTF-8"?>
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 480 256" width="480" height="256" role="img" aria-label="YGZip wordmark">
  <title>YGZip wordmark</title>
  <!-- Lockup: 160x160 container (0.625 scale of the 256 grid) + live text.
       The <text> node needs the system font "Segoe UI Semibold" (Windows 10/11
       ship it). If you must be font-independent, convert this node to outlines
       in Illustrator/Figma and replace it with a <path>. -->
  <rect x="24" y="48" width="160" height="160" rx="27.5" ry="27.5" fill="{primary}"/>
  <g transform="translate(24 48) scale(0.625)">
{svg_mark("#FFFFFF")}
  </g>
  <text x="208" y="156" font-family="{FONT_STACK}" font-size="74" font-weight="600"
        letter-spacing="-1.5" fill="{text_dark}">YGZip</text>
</svg>
'''
    for name, body in (("logo.svg", logo), ("logo-mark.svg", mark),
                       ("logo-mono.svg", mono), ("logo-wordmark.svg", wordmark)):
        with open(os.path.join(HERE, name), "w", encoding="utf-8", newline="\n") as f:
            f.write(body)


# ---------------------------------------------------------------- ICO
def write_ico(path: str, images):
    """Multi-image ICO. 16..128 are 32-bit BGRA DIB frames (needed by
    System.Drawing.Icon and by the shell for sharp small sizes); 256 is stored
    as a PNG frame, which keeps the file ~108KB instead of ~372KB. Explorer
    renders the PNG frame at 4K/256; .NET caps out at the 128 DIB frame."""
    frames = []
    for im in images:
        im = im.convert("RGBA")
        w, h = im.size
        px = im.load()
        if w >= 256:                                  # PNG-compressed frame
            buf = io.BytesIO()
            im.save(buf, "PNG", optimize=True)
            frames.append((w, h, buf.getvalue()))
            continue
        xor = bytearray()
        for y in range(h - 1, -1, -1):
            for x in range(w):
                r, g, b, a = px[x, y]
                xor += bytes((b, g, r, a))
        rowbytes = ((w + 31) // 32) * 4
        mask = bytearray()
        for y in range(h - 1, -1, -1):
            row = bytearray(rowbytes)
            for x in range(w):
                if px[x, y][3] == 0:
                    row[x // 8] |= 0x80 >> (x % 8)
            mask += row
        header = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0,
                             len(xor) + len(mask), 0, 0, 0, 0)
        frames.append((w, h, header + bytes(xor) + bytes(mask)))

    offset = 6 + 16 * len(frames)
    out = bytearray(struct.pack("<HHH", 0, 1, len(frames)))
    for w, h, blob in frames:
        out += struct.pack("<BBBBHHII", 0 if w == 256 else w, 0 if h == 256 else h,
                           0, 0, 1, 32, len(blob), offset)
        offset += len(blob)
    for _, _, blob in frames:
        out += blob
    with open(path, "wb") as f:
        f.write(bytes(out))


# ---------------------------------------------------------------- preview
def preview(path: str, bg: str, caption: str):
    sizes = [16, 32, 64, 128, 256]
    pad, gap = 48, 56
    width = pad * 2 + sum(sizes) + gap * (len(sizes) - 1)
    height = 48 + 256 + 16 + 22 + 40
    im = Image.new("RGB", (width, height), rgb(bg))
    mark_canvas = Image.new("RGBA", (width, height), (0, 0, 0, 0))
    d = ImageDraw.Draw(mark_canvas)
    x = pad
    for s in sizes:
        mark_canvas.alpha_composite(render_logo(s, bg=bg), (x, 48 + (256 - s) // 2))
        d.text((x, 48 + 256 + 14), f"{s}px", fill=caption)
        x += s + gap
    im = Image.alpha_composite(im.convert("RGBA"), mark_canvas).convert("RGB")
    im.save(path)


# ---------------------------------------------------------------- main
def main():
    write_svgs()

    sizes = (16, 24, 32, 48, 64, 128, 256, 512)
    keep = {}
    for s in sizes:
        im = render_logo(s)
        im.save(os.path.join(HERE, f"logo-{s}.png"))
        keep[s] = im

    write_ico(os.path.join(HERE, "logo.ico"), [keep[s] for s in (16, 24, 32, 48, 64, 128, 256)])

    keep[16].resize((128, 128), Image.NEAREST).save(os.path.join(HERE, "logo-16-zoom.png"))

    preview(os.path.join(HERE, "preview-dark.png"), PALETTE["bgDark"], "#E9EDF2")
    preview(os.path.join(HERE, "preview-light.png"), PALETTE["bg"], PALETTE["text"])

    with open(os.path.join(HERE, "palette.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump(PALETTE, f, indent=2, ensure_ascii=False)
        f.write("\n")

    checks = [
        ("body text / bg", PALETTE["text"], PALETTE["bg"]),
        ("body text / surface", PALETTE["text"], PALETTE["surface"]),
        ("muted / bg", PALETTE["muted"], PALETTE["bg"]),
        ("white / primary", "#FFFFFF", PALETTE["primary"]),
        ("white / primaryPressed", "#FFFFFF", PALETTE["primaryPressed"]),
        ("white / danger", "#FFFFFF", PALETTE["danger"]),
        ("white / success", "#FFFFFF", PALETTE["success"]),
        ("textDark / bgDark", PALETTE["textDark"], PALETTE["bgDark"]),
        ("primary / bgDark", PALETTE["primary"], PALETTE["bgDark"]),
        ("accent / bgDark", PALETTE["accent"], PALETTE["bgDark"]),
        ("muted / bgDark  (use mutedDark instead)", PALETTE["muted"], PALETTE["bgDark"]),
        ("mutedDark / surfaceDark", PALETTE["mutedDark"], PALETTE["surfaceDark"]),
        ("primaryOnDark / bgDark", PALETTE["primaryOnDark"], PALETTE["bgDark"]),
    ]
    for label, fg, bg in checks:
        print(f"{contrast(fg, bg):5.2f}  {label}  ({fg} on {bg})")


if __name__ == "__main__":
    main()
