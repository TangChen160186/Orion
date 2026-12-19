"""Generates the Orion PBR reference models (procedural PBR textures + glTF/GLB geometry).

Outputs (deterministic, safe to re-run):
  Assets/Models/OrionPBR/OrionPBR.gltf + OrionPBR.bin + Albedo/Normal/ORM/Emissive.png
      multi-material showcase (external .gltf/.bin + external PNG textures):
        * AnodizedAlloy  sphere  - baseColor + normal + ORM + emissive textures (KHR_materials_emissive_strength)
        * BrushedCopper  cube    - baseColor factor + metallicRoughness/occlusion textures (factors baked into a packed ORM)
        * HoloPanel      quad    - alphaMode BLEND + doubleSided + emissive texture
  Assets/Models/OrionOrb/OrionOrb.glb
      torus knot with embedded PNG textures (GLB bufferView images) + packed ORM + emissive
  Assets/Materials/Studio Floor.mat
      dark glossy studio floor material used by the render-test scenes

Usage: python Tools/gen_pbr_assets.py
"""
import json
import math
import os
import struct

import numpy as np
from PIL import Image

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
MODELS = os.path.join(ROOT, "Assets", "Models")


def smoothstep(t):
    t = np.clip(t, 0.0, 1.0)
    return t * t * (3.0 - 2.0 * t)


def fbm(shape, rng, octaves=4, base=4, persistence=0.5):
    h, w = shape
    out = np.zeros((h, w), np.float32)
    amp, tot = 1.0, 0.0
    for o in range(octaves):
        n = base * (2 ** o)
        g = (rng.random((n + 1, n + 1)) * 255).astype(np.uint8)
        im = Image.fromarray(g, "L").resize((w, h), Image.BICUBIC)
        out += np.asarray(im, np.float32) / 255.0 * amp
        tot += amp
        amp *= persistence
    return out / tot


def uv_grid(n):
    ys, xs = np.mgrid[0:n, 0:n].astype(np.float32)
    return (xs + 0.5) / n, (ys + 0.5) / n


def height_to_normal(h, strength=0.06):
    # h is in arbitrary units; slopes are converted to UV units (dh/duv) and scaled by `strength`
    dx = (np.roll(h, -1, axis=1) - np.roll(h, 1, axis=1)) * 0.5 * h.shape[1]
    dy = (np.roll(h, -1, axis=0) - np.roll(h, 1, axis=0)) * 0.5 * h.shape[0]
    nx = -dx * strength
    ny = dy * strength  # +Y up normal map (OpenGL convention used by glTF)
    nz = np.ones_like(h)
    inv = 1.0 / np.sqrt(nx * nx + ny * ny + nz * nz)
    out = np.stack([nx * inv, ny * inv, nz * inv], axis=-1) * 0.5 + 0.5
    return (np.clip(out, 0, 1) * 255).astype(np.uint8)


def save_rgb(path, arr):
    Image.fromarray((np.clip(arr, 0, 1) * 255 + 0.5).astype(np.uint8), "RGB").save(path, optimize=True)


def save_png_bytes(arr):
    import io
    bio = io.BytesIO()
    if arr.dtype == np.uint8:
        im = Image.fromarray(arr, "RGB")
    else:
        im = Image.fromarray((np.clip(arr, 0, 1) * 255 + 0.5).astype(np.uint8), "RGB")
    im.save(bio, format="PNG", optimize=True)
    return bio.getvalue()


# ----------------------------------------------------------------------------- AnodizedAlloy texture set
def make_anodized(n=1024, seed=7):
    rng = np.random.default_rng(seed)
    u, v = uv_grid(n)
    cells = 4
    cu_f = u * cells
    cv_f = v * cells
    cell_x = np.floor(cu_f).astype(int)
    cell_y = np.floor(cv_f).astype(int)
    cu = cu_f - cell_x
    cv = cv_f - cell_y
    du = np.minimum(cu, 1.0 - cu)
    dv = np.minimum(cv, 1.0 - cv)
    d_seam = np.minimum(du, dv) / cells
    seam_w, bevel_w = 0.0105, 0.024
    seam = 1.0 - smoothstep(d_seam / seam_w)              # 1 inside the seam groove
    bevel = smoothstep((d_seam - seam_w) / bevel_w)        # 0 at seam edge -> 1 on panel face

    rng_cell = np.random.default_rng(seed + 1)
    tint_tab = rng_cell.uniform(0.86, 1.12, size=(cells, cells)).astype(np.float32)
    tint = tint_tab[cell_y % cells, cell_x % cells]

    noise = fbm((n, n), rng, octaves=5, base=6, persistence=0.55)
    fine = fbm((n, n), rng, octaves=3, base=64, persistence=0.6)
    scratch = fbm((n, n), rng, octaves=2, base=128, persistence=0.7)
    scratch = np.clip((scratch - 0.58) * 6.0, 0, 1) * smoothstep(bevel) * 0.6

    # rivets near the four corners of every panel (cell coordinates)
    rivet = np.zeros((n, n), np.float32)
    rivet_r = 0.042
    for ox in (0.11, 0.89):
        for oy in (0.11, 0.89):
            r = np.sqrt((cu - ox) ** 2 + (cv - oy) ** 2)
            rivet = np.maximum(rivet, np.sqrt(np.clip(1.0 - (r / rivet_r) ** 2, 0.0, 1.0)) * (r < rivet_r))
    rivet_mask = np.zeros((n, n), np.float32)
    for ox in (0.11, 0.89):
        for oy in (0.11, 0.89):
            r = np.sqrt((cu - ox) ** 2 + (cv - oy) ** 2)
            rivet_mask = np.maximum(rivet_mask, 1.0 - smoothstep((r - rivet_r * 0.72) / (rivet_r * 0.28)))

    # glowing vent grille in every fourth panel (sci-fi device look)
    glow_panel = (((cell_x + 2 * cell_y) % 4) == 0).astype(np.float32)
    cx = cu - 0.5
    cy = cv - 0.5
    slots = np.zeros((n, n), np.float32)
    for sy in (-0.18, -0.06, 0.06, 0.18):
        half = 0.24
        rr = 0.022
        ax = np.clip(np.abs(cx) - (half - rr), 0, None)
        d = np.sqrt(ax * ax + (cy - sy) ** 2) - rr
        bar = 1.0 - smoothstep(d / 0.008)
        slots = np.maximum(slots, bar)
    slots *= glow_panel * smoothstep(bevel)

    # hazard band across v = 0.5
    band = smoothstep(1.0 - np.abs(v - 0.5) / 0.017)
    stripe = ((u * 26.0 + v * 150.0) % 1.0) < 0.5
    amber = np.array([0.93, 0.56, 0.10], np.float32)
    charcoal = np.array([0.075, 0.08, 0.09], np.float32)
    band_col = np.where(stripe[..., None], amber, charcoal)

    # ---- height
    h = bevel * 0.62 + rivet * 0.30 + (fine - 0.5) * 0.004 + (noise - 0.5) * 0.015
    h -= seam * 0.62
    h -= slots * (0.5 + 0.2 * (cy + 0.3))
    h += band * 0.03
    h += scratch * 0.012
    normal = height_to_normal(h, strength=0.046)

    # ---- albedo (sRGB-ish paint values)
    paint = np.array([0.20, 0.27, 0.39], np.float32)
    albedo = paint[None, None, :] * (0.88 + 0.26 * noise[..., None]) * tint[..., None]
    # worn metal along bevel edges
    edge = np.exp(-((d_seam - seam_w * 1.25) / (seam_w * 0.95)) ** 2) * (0.35 + 0.65 * scratch)
    steel = np.array([0.62, 0.65, 0.70], np.float32)
    albedo = albedo * (1 - edge[..., None] * 0.55) + steel[None, None, :] * (edge[..., None] * 0.55)
    # rivets
    riv_col = np.array([0.74, 0.76, 0.80], np.float32)
    albedo = albedo * (1 - rivet_mask[..., None]) + riv_col[None, None, :] * rivet_mask[..., None]
    # seam + slots dark
    albedo = albedo * (1 - seam[..., None]) + np.array([0.03, 0.035, 0.045], np.float32)[None, None, :] * seam[..., None]
    albedo = albedo * (1 - slots[..., None]) + np.array([0.015, 0.02, 0.028], np.float32)[None, None, :] * slots[..., None]
    # hazard band on top
    albedo = albedo * (1 - band[..., None]) + band_col * band[..., None]
    albedo += (fine[..., None] - 0.5) * 0.035

    # ---- ORM: R = AO, G = roughness, B = metallic
    ao = 1.0 - 0.62 * seam - 0.55 * slots - 0.28 * np.clip(1.0 - bevel, 0, 1)
    ao *= (1.0 - 0.22 * (1.0 - smoothstep((d_seam - seam_w * 0.2) / (seam_w * 2.2))))
    ao = np.clip(ao, 0.18, 1.0)
    rough = 0.36 + 0.12 * noise + 0.22 * scratch + 0.50 * seam + 0.55 * slots
    rough = rough * (1 - rivet_mask) + 0.24 * rivet_mask
    rough = rough * (1 - band) + 0.42 * band
    rough = np.clip(rough, 0.05, 1.0)
    metal = np.full((n, n), 0.82, np.float32)
    metal = metal * (1 - edge) + 1.0 * edge
    metal = metal * (1 - rivet_mask) + 1.0 * rivet_mask
    metal = metal * (1 - seam) + 0.95 * seam
    metal = metal * (1 - slots) + 0.0 * slots
    metal = metal * (1 - band) + 0.22 * band
    orm = np.stack([ao, rough, metal], axis=-1)

    # ---- emissive: glowing vent bars (bright cyan core)
    glow_t = np.clip(slots * glow_panel, 0, 1)
    emissive = np.zeros((n, n, 3), np.float32)
    cyan = np.array([0.22, 0.86, 1.0], np.float32)
    emissive += glow_t[..., None] * cyan[None, None, :]
    # thin indicator light at the top-right corner of glowing panels
    dot_r = np.sqrt((cu - 0.86) ** 2 + (cv - 0.14) ** 2)
    dot = (1.0 - smoothstep((dot_r - 0.014) / 0.012)) * glow_panel
    emissive += dot[..., None] * np.array([1.0, 0.62, 0.16], np.float32)[None, None, :]

    return albedo, normal, orm, emissive


# ----------------------------------------------------------------------------- Orb ceramic + gold texture set
def make_orb(n=512, seed=21):
    rng = np.random.default_rng(seed)
    u, v = uv_grid(n)
    q = (u * 4.0) % 1.0
    # groove ring at q ~ 0, gold band q in [0.42, 0.58]
    d_groove = np.minimum(q, 1.0 - q)
    groove = 1.0 - smoothstep(d_groove / 0.045)
    gold = smoothstep((q - 0.42) / 0.015) * (1.0 - smoothstep((q - 0.58) / 0.015)) * (1.0 - groove)
    gold_edge = np.exp(-((q - 0.42) / 0.012) ** 2) + np.exp(-((q - 0.58) / 0.012) ** 2)

    noise = fbm((n, n), rng, octaves=4, base=6, persistence=0.55)
    fine = fbm((n, n), rng, octaves=3, base=48, persistence=0.6)

    # height: groove recessed, gold band slightly raised with bevels, ceramic orange-peel
    h = (fine - 0.5) * 0.025 + (noise - 0.5) * 0.04
    h -= groove * 0.55
    h += gold * 0.10 + gold_edge * 0.06
    normal = height_to_normal(h, strength=0.05)

    ceramic = np.array([0.80, 0.84, 0.91], np.float32)
    gold_col = np.array([0.96, 0.72, 0.30], np.float32)
    groove_col = np.array([0.035, 0.04, 0.055], np.float32)
    albedo = ceramic[None, None, :] * (0.92 + 0.14 * noise[..., None])
    # faint blue diagonal accent on the ceramic
    accent = smoothstep(1.0 - np.abs(((u * 8.0 + v * 2.0) % 1.0) - 0.5) / 0.035) * 0.35
    albedo = albedo * (1 - accent[..., None]) + np.array([0.20, 0.50, 0.88], np.float32)[None, None, :] * accent[..., None]
    albedo = albedo * (1 - gold[..., None]) + gold_col[None, None, :] * gold[..., None]
    albedo = albedo * (1 - groove[..., None]) + groove_col[None, None, :] * groove[..., None]

    ao = np.clip(1.0 - 0.65 * groove - 0.12 * np.clip(1 - gold, 0, 1) * 0.0, 0.2, 1.0)
    rough = 0.16 + 0.06 * noise + 0.08 * fine
    rough = rough * (1 - gold) + (0.20 + 0.08 * noise) * gold
    rough = rough * (1 - groove) + 0.72 * groove
    metal = np.zeros((n, n), np.float32) + 0.06
    metal = metal * (1 - gold) + 1.0 * gold
    metal = metal * (1 - groove) + 0.35 * groove
    orm = np.stack([ao, np.clip(rough, 0.04, 1.0), np.clip(metal, 0, 1)], axis=-1)

    emissive = np.zeros((n, n, 3), np.float32)
    line = 1.0 - smoothstep(d_groove / 0.012)
    cyan = np.array([0.20, 0.88, 1.0], np.float32)
    emissive += line[..., None] * cyan[None, None, :]

    return albedo, normal, orm, emissive


# ----------------------------------------------------------------------------- geometry
def uv_sphere(radius=1.0, seg=56, rings=28):
    pos, nrm, uv, idx = [], [], [], []
    for r in range(rings + 1):
        t = r / rings
        theta = t * math.pi
        for s in range(seg + 1):
            u = s / seg
            phi = u * 2.0 * math.pi
            x = math.sin(theta) * math.cos(phi)
            y = math.cos(theta)
            z = math.sin(theta) * math.sin(phi)
            pos.append((x * radius, y * radius, z * radius))
            nrm.append((x, y, z))
            uv.append((u, t))
    for r in range(rings):
        for s in range(seg):
            a = r * (seg + 1) + s
            b = a + 1
            c = a + seg + 1
            d = c + 1
            # outward winding (right-handed, CCW seen from outside)
            idx += [a, c, b, b, c, d]
    return pos, nrm, uv, idx


def box(sx, sy, sz):
    hx, hy, hz = sx * 0.5, sy * 0.5, sz * 0.5
    faces = [
        ((1, 0, 0), [(hx, -hy, hz), (hx, -hy, -hz), (hx, hy, -hz), (hx, hy, hz)]),
        ((-1, 0, 0), [(-hx, -hy, -hz), (-hx, -hy, hz), (-hx, hy, hz), (-hx, hy, -hz)]),
        ((0, 1, 0), [(-hx, hy, hz), (hx, hy, hz), (hx, hy, -hz), (-hx, hy, -hz)]),
        ((0, -1, 0), [(-hx, -hy, -hz), (hx, -hy, -hz), (hx, -hy, hz), (-hx, -hy, hz)]),
        ((0, 0, 1), [(-hx, -hy, hz), (hx, -hy, hz), (hx, hy, hz), (-hx, hy, hz)]),
        ((0, 0, -1), [(hx, -hy, -hz), (-hx, -hy, -hz), (-hx, hy, -hz), (hx, hy, -hz)]),
    ]
    pos, nrm, uv, idx = [], [], [], []
    for n, quad in faces:
        base = len(pos)
        pos += quad
        nrm += [n] * 4
        uv += [(0, 1), (1, 1), (1, 0), (0, 0)]
        idx += [base, base + 1, base + 2, base, base + 2, base + 3]
    return pos, nrm, uv, idx


def quad(w, h):
    hw, hh = w * 0.5, h * 0.5
    # faces -Z (towards a camera standing at -Z looking at +Z)
    pos = [(-hw, -hh, 0), (-hw, hh, 0), (hw, hh, 0), (hw, -hh, 0)]
    nrm = [(0, 0, -1)] * 4
    uv = [(0, 1), (0, 0), (1, 0), (1, 1)]
    idx = [0, 1, 2, 0, 2, 3]
    return pos, nrm, uv, idx


def torus_knot(p=2, q=3, tube=0.26, scale=0.44, seg=320, sides=28):
    def center(t):
        r = 2.0 + math.cos(q * t)
        return np.array([r * math.cos(p * t), math.sin(q * t) * 1.1, r * math.sin(p * t)]) * scale

    pos, nrm, uv, idx = [], [], [], []
    eps = 1e-4
    frames = []
    # parallel-transport frame along the curve for a twist-free tube
    t0 = np.array([0.0, 0.0, 1.0])
    T_prev = center(eps) - center(-eps)
    T_prev = T_prev / np.linalg.norm(T_prev)
    N_prev = np.array([0.0, 1.0, 0.0]) - T_prev * np.dot(np.array([0.0, 1.0, 0.0]), T_prev)
    N_prev = N_prev / np.linalg.norm(N_prev)
    for i in range(seg + 1):
        t = (i % seg) / seg * 2.0 * math.pi
        c = center(t)
        T = center(t + eps) - center(t - eps)
        T = T / np.linalg.norm(T)
        N = N_prev - T * np.dot(N_prev, T)
        N = N / np.linalg.norm(N)
        B = np.cross(T, N)
        frames.append((c, T, N, B))
        N_prev = N
    for i in range(seg + 1):
        c, T, N, B = frames[i]
        u = i / seg
        for j in range(sides + 1):
            a = j / sides * 2.0 * math.pi
            radial = math.cos(a) * N + math.sin(a) * B
            pnt = c + radial * tube
            pos.append(tuple(pnt))
            nrm.append(tuple(radial))
            uv.append((u * 2.0, j / sides))
    for i in range(seg):
        for j in range(sides):
            a = i * (sides + 1) + j
            b = a + 1
            c2 = a + sides + 1
            d = c2 + 1
            idx += [a, c2, b, b, c2, d]
    # verify winding against normals (flip each triangle's 2nd/3rd vertex when the face points inward)
    p0, p1, p2 = np.array(pos[idx[0]]), np.array(pos[idx[1]]), np.array(pos[idx[2]])
    if np.dot(np.cross(p1 - p0, p2 - p0), np.array(nrm[idx[0]])) < 0:
        idx = [idx[k] if k % 3 == 0 else (idx[k + 1] if k % 3 == 1 else idx[k - 1]) for k in range(len(idx))]
    return pos, nrm, uv, idx


# ----------------------------------------------------------------------------- glTF helpers
class GltfBuilder:
    def __init__(self):
        self.bin = bytearray()
        self.views = []
        self.accessors = []

    def view(self, data, target=None):
        while len(self.bin) % 4:
            self.bin.append(0)
        off = len(self.bin)
        self.bin += data
        bv = {"buffer": 0, "byteOffset": off, "byteLength": len(data)}
        if target:
            bv["target"] = target
        self.views.append(bv)
        return len(self.views) - 1

    def accessor(self, arr, ctype, atype, target=None, minmax=False):
        dt = {5126: "<f4", 5123: "<u2", 5125: "<u4"}[ctype]
        data = np.ascontiguousarray(arr, dtype=dt).tobytes()
        bv = self.view(data, target)
        acc = {"bufferView": bv, "componentType": ctype, "count": int(len(arr)), "type": atype}
        if minmax:
            a = np.asarray(arr, dtype=np.float64)
            acc["min"] = [float(x) for x in a.min(axis=0)]
            acc["max"] = [float(x) for x in a.max(axis=0)]
        self.accessors.append(acc)
        return len(self.accessors) - 1

    def mesh(self, prims, name):
        """prims: list of (pos, nrm, uv, idx, material_index)"""
        out = []
        for pos, nrm, uv, idx, mat in prims:
            a_pos = self.accessor(np.asarray(pos, np.float32), 5126, "VEC3", 34962, minmax=True)
            a_nrm = self.accessor(np.asarray(nrm, np.float32), 5126, "VEC3", 34962)
            a_uv = self.accessor(np.asarray(uv, np.float32), 5126, "VEC2", 34962)
            a_idx = self.accessor(np.asarray(idx, np.uint16 if max(idx) < 65535 else np.uint32), 5123 if max(idx) < 65535 else 5125, "SCALAR", 34963)
            out.append({"attributes": {"POSITION": a_pos, "NORMAL": a_nrm, "TEXCOORD_0": a_uv}, "indices": a_idx, "material": mat, "mode": 4})
        return {"name": name, "primitives": out}


def write_gltf(folder, name, gltf, bin_bytes=None):
    os.makedirs(folder, exist_ok=True)
    if bin_bytes is not None:
        gltf["buffers"] = [{"byteLength": len(bin_bytes), "uri": name + ".bin"}]
        with open(os.path.join(folder, name + ".bin"), "wb") as f:
            f.write(bin_bytes)
    with open(os.path.join(folder, name + ".gltf"), "w", encoding="utf-8") as f:
        json.dump(gltf, f, indent=1)


def write_glb(folder, name, gltf, bin_bytes):
    os.makedirs(folder, exist_ok=True)
    gltf = dict(gltf)
    gltf["buffers"] = [{"byteLength": len(bin_bytes)}]
    jb = json.dumps(gltf, separators=(",", ":")).encode("utf-8")
    while len(jb) % 4:
        jb += b" "
    bb = bytes(bin_bytes)
    while len(bb) % 4:
        bb += b"\0"
    total = 12 + 8 + len(jb) + 8 + len(bb)
    with open(os.path.join(folder, name + ".glb"), "wb") as f:
        f.write(struct.pack("<III", 0x46546C67, 2, total))
        f.write(struct.pack("<II", len(jb), 0x4E4F534A))
        f.write(jb)
        f.write(struct.pack("<II", len(bb), 0x004E4942))
        f.write(bb)


def write_mat_asset(rel_path, data, guid_hex):
    full = os.path.join(ROOT, rel_path)
    os.makedirs(os.path.dirname(full), exist_ok=True)
    with open(full, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=2)
    with open(full + ".meta", "w", encoding="utf-8") as f:
        json.dump({"guid": guid_hex, "importer": ".matImporter", "importerVersion": 7}, f, indent=2)


# ----------------------------------------------------------------------------- main
def main():
    # ---- OrionPBR (external gltf + bin + PNG textures)
    folder = os.path.join(MODELS, "OrionPBR")
    os.makedirs(folder, exist_ok=True)
    albedo, normal, orm, emissive = make_anodized(1024)
    save_rgb(os.path.join(folder, "Albedo.png"), albedo)
    Image.fromarray(normal, "RGB").save(os.path.join(folder, "Normal.png"), optimize=True)
    save_rgb(os.path.join(folder, "ORM.png"), orm)
    save_rgb(os.path.join(folder, "Emissive.png"), emissive)

    gb = GltfBuilder()
    meshes = [
        gb.mesh([(*uv_sphere(1.0, 56, 28), 0)], "Sphere"),
        gb.mesh([(*box(1.1, 1.1, 1.1), 1)], "Cube"),
        gb.mesh([(*quad(2.3, 1.25), 2)], "Panel"),
    ]
    nodes = [
        {"name": "Sphere", "mesh": 0, "translation": [-0.15, 1.08, 0.25], "rotation": [0.0, 0.130526, 0.0, 0.991445]},
        {"name": "Core", "mesh": 1, "translation": [-2.15, 0.62, 0.35], "rotation": [0.069756, 0.173648, 0.0, 0.982232], "scale": [0.82, 0.82, 0.82]},
        {"name": "HoloPanel", "mesh": 2, "translation": [2.1, 1.35, 0.45], "rotation": [0.0, -0.241922, 0.0, 0.970296]},
    ]
    gltf = {
        "asset": {"version": "2.0", "generator": "Orion Tools/gen_pbr_assets.py"},
        "extensionsUsed": ["KHR_materials_emissive_strength"],
        "scene": 0,
        "scenes": [{"name": "OrionPBR", "nodes": [0, 1, 2]}],
        "nodes": nodes,
        "meshes": meshes,
        "samplers": [
            {"magFilter": 9729, "minFilter": 9987, "wrapS": 10497, "wrapT": 10497},
            {"magFilter": 9729, "minFilter": 9987, "wrapS": 33071, "wrapT": 33071},
        ],
        "images": [
            {"name": "Albedo", "uri": "Albedo.png"},
            {"name": "Normal", "uri": "Normal.png"},
            {"name": "ORM", "uri": "ORM.png"},
            {"name": "Emissive", "uri": "Emissive.png"},
        ],
        "textures": [
            {"sampler": 0, "source": 0},
            {"sampler": 0, "source": 1},
            {"sampler": 0, "source": 2},
            {"sampler": 0, "source": 3},
        ],
        "materials": [
            {
                "name": "AnodizedAlloy",
                "pbrMetallicRoughness": {
                    "baseColorFactor": [1.0, 1.0, 1.0, 1.0],
                    "baseColorTexture": {"index": 0},
                    "metallicFactor": 1.0,
                    "roughnessFactor": 1.0,
                    "metallicRoughnessTexture": {"index": 2},
                },
                "normalTexture": {"index": 1, "scale": 1.0},
                "occlusionTexture": {"index": 2, "strength": 1.0},
                "emissiveTexture": {"index": 3},
                "emissiveFactor": [1.0, 1.0, 1.0],
                "extensions": {"KHR_materials_emissive_strength": {"emissiveStrength": 2.4}},
            },
            {
                "name": "BrushedCopper",
                "pbrMetallicRoughness": {
                    "baseColorFactor": [0.95, 0.60, 0.48, 1.0],
                    "metallicFactor": 1.0,
                    "roughnessFactor": 0.72,
                    "metallicRoughnessTexture": {"index": 2},
                },
                "occlusionTexture": {"index": 2, "strength": 0.85},
            },
            {
                "name": "HoloPanel",
                "pbrMetallicRoughness": {
                    "baseColorFactor": [0.18, 0.70, 1.0, 0.30],
                    "metallicFactor": 0.0,
                    "roughnessFactor": 0.22,
                },
                "alphaMode": "BLEND",
                "doubleSided": True,
                "emissiveTexture": {"index": 3},
                "emissiveFactor": [0.22, 0.78, 1.0],
                "extensions": {"KHR_materials_emissive_strength": {"emissiveStrength": 2.8}},
            },
        ],
        "accessors": gb.accessors,
        "bufferViews": gb.views,
    }
    write_gltf(folder, "OrionPBR", gltf, bytes(gb.bin))
    print("OrionPBR.gltf written")

    # ---- OrionOrb (single GLB with embedded PNG textures)
    folder2 = os.path.join(MODELS, "OrionOrb")
    os.makedirs(folder2, exist_ok=True)
    o_albedo, o_normal, o_orm, o_emissive = make_orb(512)
    gb2 = GltfBuilder()
    orb_mesh = gb2.mesh([(*torus_knot(2, 3, tube=0.25, scale=0.46, seg=300, sides=28), 0)], "TorusKnot")
    img_views = []
    for arr in (o_albedo, o_normal, o_orm, o_emissive):
        png = save_png_bytes(arr)
        img_views.append(gb2.view(png))
    glb = {
        "asset": {"version": "2.0", "generator": "Orion Tools/gen_pbr_assets.py"},
        "extensionsUsed": ["KHR_materials_emissive_strength"],
        "scene": 0,
        "scenes": [{"name": "OrionOrb", "nodes": [0]}],
        "nodes": [{"name": "Orb", "mesh": 0}],
        "meshes": [orb_mesh],
        "samplers": [{"magFilter": 9729, "minFilter": 9987, "wrapS": 10497, "wrapT": 10497}],
        "images": [
            {"name": "OrbAlbedo", "bufferView": img_views[0], "mimeType": "image/png"},
            {"name": "OrbNormal", "bufferView": img_views[1], "mimeType": "image/png"},
            {"name": "OrbORM", "bufferView": img_views[2], "mimeType": "image/png"},
            {"name": "OrbEmissive", "bufferView": img_views[3], "mimeType": "image/png"},
        ],
        "textures": [{"sampler": 0, "source": i} for i in range(4)],
        "materials": [{
            "name": "CeramicGold",
            "pbrMetallicRoughness": {
                "baseColorFactor": [1.0, 1.0, 1.0, 1.0],
                "baseColorTexture": {"index": 0},
                "metallicFactor": 1.0,
                "roughnessFactor": 1.0,
                "metallicRoughnessTexture": {"index": 2},
            },
            "normalTexture": {"index": 1, "scale": 1.15},
            "occlusionTexture": {"index": 2, "strength": 0.9},
            "emissiveTexture": {"index": 3},
            "emissiveFactor": [1.0, 1.0, 1.0],
            "extensions": {"KHR_materials_emissive_strength": {"emissiveStrength": 2.6}},
        }],
        "accessors": gb2.accessors,
        "bufferViews": gb2.views,
    }
    write_glb(folder2, "OrionOrb", glb, bytes(gb2.bin))
    print("OrionOrb.glb written")

    # ---- studio floor material (stable GUID)
    write_mat_asset("Assets/Materials/Studio Floor.mat", {
        "name": "Studio Floor", "shader": "Standard", "renderingMode": "Opaque",
        "albedoColor": [0.115, 0.125, 0.145, 1.0], "metallic": 0.25, "smoothness": 0.58,
        "emissionColor": [0.0, 0.0, 0.0], "emissionIntensity": 0.0, "normalScale": 1.0, "occlusionStrength": 1.0,
        "tiling": [1.0, 1.0], "offset": [0.0, 0.0],
        "albedoMap": "", "normalMap": "", "ormMap": "", "emissiveMap": "",
        "alphaCutoff": 0.5, "doubleSided": False,
    }, "a1f0c3d4e5b64789a0b1c2d3e4f50617")
    print("Studio Floor.mat written")


if __name__ == "__main__":
    main()
