#!/usr/bin/env python3
"""
Generates a clean 2026 minimalist app icon (1024x1024 PNG) and macOS .icns + Windows .ico
using pure Python + macOS iconutil/sips (zero external Python dependencies).
"""
import math, os, struct, subprocess, zlib

BUILD_DIR = os.path.dirname(os.path.abspath(__file__))

def write_png(path, width, height, rgba_bytes):
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xffffffff)
    raw = bytearray()
    stride = width * 4
    for y in range(height):
        raw.append(0)
        raw.extend(rgba_bytes[y * stride : (y + 1) * stride])
    ihdr = struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)
    png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(bytes(raw), 9)) + chunk(b"IEND", b"")
    with open(path, "wb") as f:
        f.write(png)

def clamp(v, lo=0.0, hi=1.0):
    return lo if v < lo else (hi if v > hi else v)

def smoothstep(edge0, edge1, x):
    t = clamp((x - edge0) / (edge1 - edge0))
    return t * t * (3.0 - 2.0 * t)

def dist_rounded_rect(x, y, cx, cy, hw, hh, r):
    dx = abs(x - cx) - (hw - r)
    dy = abs(y - cy) - (hh - r)
    return math.hypot(max(dx, 0.0), max(dy, 0.0)) + min(max(dx, dy), 0.0) - r

def dist_segment(px, py, ax, ay, bx, by):
    vx, vy = bx - ax, by - ay
    wx, wy = px - ax, py - ay
    c1 = vx * wx + vy * wy
    if c1 <= 0:
        return math.hypot(px - ax, py - ay)
    c2 = vx * vx + vy * vy
    if c2 <= c1:
        return math.hypot(px - bx, py - by)
    t = c1 / c2
    return math.hypot(px - (ax + t * vx), py - (ay + t * vy))

def render_icon(size=512):
    buf = bytearray(size * size * 4)
    # Pulse telemetry waveform points normalized [0..1]
    pts = [
        (0.20, 0.56),
        (0.34, 0.56),
        (0.41, 0.34),
        (0.49, 0.68),
        (0.58, 0.42),
        (0.65, 0.56),
        (0.80, 0.56),
    ]
    for y in range(size):
        ny = y / size
        for x in range(size):
            nx = x / size
            # Squircle outer shape
            d_outer = dist_rounded_rect(nx, ny, 0.5, 0.5, 0.43, 0.43, 0.12)
            alpha_outer = 1.0 - smoothstep(-0.004, 0.004, d_outer)
            if alpha_outer <= 0.001:
                continue

            # Calm 2026 indigo-cobalt to deep slate gradient
            g = clamp((nx * 0.45 + ny * 0.75))
            r = 52 * (1 - g) + 27 * g
            gr = 93 * (1 - g) + 46 * g
            b = 242 * (1 - g) + 128 * g

            # Subtle glass highlight at top
            hi = math.exp(-((ny - 0.16) ** 2) / 0.035) * 0.18
            r = min(255, r + 255 * hi)
            gr = min(255, gr + 255 * hi)
            b = min(255, b + 255 * hi)

            # Inner rounded blackbox frame
            d_box = abs(dist_rounded_rect(nx, ny, 0.5, 0.5, 0.28, 0.24, 0.055))
            box_stroke = 1.0 - smoothstep(0.011, 0.017, d_box)

            # Telemetry pulse polyline
            d_wave = 999.0
            for i in range(len(pts) - 1):
                d = dist_segment(nx, ny, pts[i][0], pts[i][1], pts[i + 1][0], pts[i + 1][1])
                if d < d_wave:
                    d_wave = d
            wave_alpha = 1.0 - smoothstep(0.016, 0.023, d_wave)

            # Live emerald recording dot top-right inside frame
            d_dot = math.hypot(nx - 0.69, ny - 0.34)
            dot_alpha = 1.0 - smoothstep(0.026, 0.033, d_dot)

            # Composite white frame
            r = r * (1 - box_stroke * 0.32) + 255 * (box_stroke * 0.32)
            gr = gr * (1 - box_stroke * 0.32) + 255 * (box_stroke * 0.32)
            b = b * (1 - box_stroke * 0.32) + 255 * (box_stroke * 0.32)

            # Composite crisp white waveform
            r = r * (1 - wave_alpha) + 255 * wave_alpha
            gr = gr * (1 - wave_alpha) + 255 * wave_alpha
            b = b * (1 - wave_alpha) + 255 * wave_alpha

            # Composite emerald live dot
            r = r * (1 - dot_alpha) + 74 * dot_alpha
            gr = gr * (1 - dot_alpha) + 222 * dot_alpha
            b = b * (1 - dot_alpha) + 128 * dot_alpha

            idx = (y * size + x) * 4
            buf[idx] = int(clamp(r / 255.0) * 255)
            buf[idx + 1] = int(clamp(gr / 255.0) * 255)
            buf[idx + 2] = int(clamp(b / 255.0) * 255)
            buf[idx + 3] = int(alpha_outer * 255)
    return bytes(buf)

def main():
    png_path = os.path.join(BUILD_DIR, "icon.png")
    print("Rendering 512x512 app icon...")
    rgba = render_icon(512)
    write_png(png_path, 512, 512, rgba)

    iconset = os.path.join(BUILD_DIR, "icon.iconset")
    if os.path.exists(iconset):
        import shutil
        shutil.rmtree(iconset)
    os.makedirs(iconset, exist_ok=True)

    # Generate multi-resolution PNGs via sips
    icns_entries = [
        (b"ic07", 128),
        (b"ic08", 256),
        (b"ic09", 512),
        (b"ic10", 1024),
    ]
    icns_body = bytearray()
    ico_png_bytes = b""
    for tag, px in icns_entries:
        out_p = os.path.join(iconset, f"icon_{px}.png")
        subprocess.run(["sips", "-z", str(px), str(px), png_path, "--out", out_p], check=True, stdout=subprocess.DEVNULL)
        with open(out_p, "rb") as f:
            data = f.read()
        if px == 256:
            ico_png_bytes = data
        icns_body.extend(tag + struct.pack(">I", len(data) + 8) + data)

    # Write Apple .icns container directly
    icns_path = os.path.join(BUILD_DIR, "icon.icns")
    with open(icns_path, "wb") as f:
        f.write(b"icns" + struct.pack(">I", len(icns_body) + 8) + bytes(icns_body))

    # Write standard Windows 256x256 PNG-embedded .ico
    ico_header = struct.pack("<HHH", 0, 1, 1)
    ico_entry = struct.pack("<BBBBHHII", 0, 0, 0, 0, 1, 32, len(ico_png_bytes), 22)
    ico_path = os.path.join(BUILD_DIR, "icon.ico")
    with open(ico_path, "wb") as f:
        f.write(ico_header + ico_entry + ico_png_bytes)

    import shutil
    shutil.rmtree(iconset)
    print("Generated:", png_path, icns_path, ico_path)

if __name__ == "__main__":
    main()
