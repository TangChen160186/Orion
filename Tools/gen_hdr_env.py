"""Generates Assets/Textures/Studio.hdr: a procedural studio HDRI environment (equirectangular Radiance RGBE).

Contents (linear HDR):
  - soft blue-grey ceiling and warm neutral walls with a bright horizon line
  - large warm key softbox (azimuth +35 deg, elevation +34 deg)
  - cool fill softbox (azimuth -115 deg, elevation +22 deg)
  - narrow cool rim strip (azimuth +165 deg, elevation +18 deg)
  - dark studio floor with a subtle bounce gradient

Run from the project root:  python Tools/gen_hdr_env.py
"""
import math
import os
import numpy as np

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
W, H = 512, 256


def dir_from_uv(u, v):
    theta = v * math.pi
    phi = (u - 0.5) * 2.0 * math.pi
    st, ct = math.sin(theta), math.cos(theta)
    return np.array([st * math.sin(phi), ct, -st * math.cos(phi)])


def basis(center):
    c = np.array(center, dtype=np.float64)
    c = c / np.linalg.norm(c)
    up = np.array([0.0, 1.0, 0.0])
    if abs(c[1]) > 0.98:
        up = np.array([0.0, 0.0, -1.0])
    side = np.cross(up, c)
    side /= np.linalg.norm(side)
    upv = np.cross(c, side)
    return c, side, upv


def softbox(d, center, half_w, half_h, softness=0.18):
    """Smooth rectangular emitter in angular coordinates around center (radians)."""
    c, side, up = basis(center)
    f = float(np.dot(d, c))
    if f <= 0.02:
        return 0.0
    x = math.atan2(float(np.dot(d, side)), f)
    y = math.atan2(float(np.dot(d, up)), f)
    ax = max(0.0, (abs(x) - half_w * (1.0 - softness)) / (half_w * softness))
    ay = max(0.0, (abs(y) - half_h * (1.0 - softness)) / (half_h * softness))
    edge = max(0.0, 1.0 - max(ax, ay))
    edge = edge * edge * (3.0 - 2.0 * edge)  # smoothstep falloff
    core = math.exp(-1.8 * (x * x / (half_w * half_w) + y * y / (half_h * half_h)))
    return 0.35 * core + 0.65 * edge


def softbox_dir(az_deg, el_deg):
    az, el = math.radians(az_deg), math.radians(el_deg)
    # azimuth convention matches shader u = atan2(x, -z)/(2pi)+0.5: az=0 -> -Z
    return [math.cos(el) * math.sin(az), math.sin(el), -math.cos(el) * math.cos(az)]


def main():
    img = np.zeros((H, W, 3), dtype=np.float64)
    key_c = softbox_dir(35, 34)
    fill_c = softbox_dir(-115, 22)
    rim_c = softbox_dir(165, 18)
    top_c = softbox_dir(0, 88)
    for y in range(H):
        v = (y + 0.5) / H
        theta = v * math.pi
        st, ct = math.sin(theta), math.cos(theta)
        for x in range(W):
            u = (x + 0.5) / W
            phi = (u - 0.5) * 2.0 * math.pi
            d = np.array([st * math.sin(phi), ct, -st * math.cos(phi)])
            # ---- base dome
            if d[1] >= 0.0:
                # cool ceiling blending to warm-grey walls near the horizon
                t = d[1] ** 0.65
                col = np.array([0.46, 0.50, 0.55]) * (1 - t) + np.array([0.16, 0.19, 0.25]) * t
                # horizon glow band
                horizon = math.exp(-(d[1] / 0.075) ** 2)
                col += np.array([0.55, 0.47, 0.38]) * horizon * 0.8
                # soft wall gradient (bottom warmer)
                col *= 0.85 + 0.3 * (1 - t)
            else:
                # studio floor: soft warm-grey with a brighter bounce near the horizon so diffuse GI is not pitch black
                h = -d[1]
                col = np.array([0.115, 0.102, 0.090]) * (1.0 - h ** 0.6) + np.array([0.040, 0.040, 0.046]) * (h ** 0.6)
                bounce = math.exp(-(h / 0.22) ** 2)
                col += np.array([0.34, 0.27, 0.21]) * bounce
            # ---- large soft ceiling panel (diffuse top light)
            col += np.array([0.55, 0.62, 0.75]) * softbox(d, top_c, 1.15, 0.55, 0.35) * 1.15
            # ---- key softbox (warm)
            col += np.array([1.00, 0.88, 0.72]) * softbox(d, key_c, 0.46, 0.34, 0.15) * 8.5
            # ---- fill softbox (cool, dimmer)
            col += np.array([0.55, 0.72, 1.00]) * softbox(d, fill_c, 0.52, 0.40, 0.22) * 3.0
            # ---- rim strip (bright cool)
            col += np.array([0.72, 0.85, 1.00]) * softbox(d, rim_c, 0.16, 0.62, 0.20) * 6.0
            img[y, x] = np.maximum(col, 0.0)

    # ---- encode to Radiance RGBE (new-style RLE per channel)
    rgbe = np.zeros((H, W, 4), dtype=np.uint8)
    mx = np.max(img, axis=2)
    nz = mx > 1e-32
    e = np.zeros((H, W), dtype=np.int32)
    e[nz] = np.floor(np.log2(mx[nz])) + 1
    scale = np.zeros((H, W), dtype=np.float64)
    scale[nz] = 256.0 / (2.0 ** e[nz])
    rgbe[..., 0] = np.clip(np.floor(img[..., 0] * scale), 0, 255).astype(np.uint8)
    rgbe[..., 1] = np.clip(np.floor(img[..., 1] * scale), 0, 255).astype(np.uint8)
    rgbe[..., 2] = np.clip(np.floor(img[..., 2] * scale), 0, 255).astype(np.uint8)
    rgbe[..., 3] = np.where(nz, e + 128, 0).astype(np.uint8)

    out = bytearray()
    out += b"#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n"
    out += f"-Y {H} +X {W}\n".encode("ascii")
    for y in range(H):
        out += bytes([2, 2, (W >> 8) & 0xFF, W & 0xFF])
        for c in range(4):
            row = rgbe[y, :, c]
            x = 0
            while x < W:
                # find run length
                run = 1
                while x + run < W and row[x + run] == row[x] and run < 127:
                    run += 1
                if run >= 4:
                    out.append(128 + run)
                    out.append(int(row[x]))
                    x += run
                else:
                    start = x
                    x += 1
                    while x < W and (x - start) < 128:
                        r = 1
                        while x + r < W and row[x + r] == row[x] and r < 4:
                            r += 1
                        if r >= 4:
                            break
                        x += 1
                    out.append(x - start)
                    out += row[start:x].tobytes()
    tex_dir = os.path.join(ROOT, "Assets", "Textures")
    os.makedirs(tex_dir, exist_ok=True)
    path = os.path.join(tex_dir, "Studio.hdr")
    with open(path, "wb") as f:
        f.write(out)
    import json
    with open(path + ".meta", "w", encoding="utf-8") as f:
        json.dump({"guid": "d3a1b2c3d4e5f60718293a4b5c6d7e01", "importer": ".hdrImporter"}, f, indent=2)
    print(f"Studio.hdr written: {len(out)} bytes, max luminance {mx.max():.1f}")


if __name__ == "__main__":
    main()
