"""Generates the R2 Shader Graph showcase assets (multi-stage graphs + materials).

Creates:
  Assets/Shaders/Custom Light.shadergraph        + Assets/Materials/Custom Light.mat
  Assets/Shaders/Unshaded Hologram.shadergraph   + Assets/Materials/Unshaded Hologram.mat
  Assets/Shaders/Displace Cutout.shadergraph     + Assets/Materials/Displace Cutout.mat
  Assets/Shaders/Inside Out.shadergraph          + Assets/Materials/Inside Out.mat

Run from the project root:  python Tools/gen_r2_assets.py
"""
import json
import os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def prop(name, display, typ="Float", float_=0.0, mn=0.0, mx=1.0, color=(1, 1, 1, 1), vec=(0, 0)):
    return {"name": name, "display": display, "type": typ, "float": float_, "min": mn, "max": mx,
            "color": list(color), "vector": list(vec)}


def p_color(name, display, rgb, a=1.0):
    return prop(name, display, "Color", color=(rgb[0], rgb[1], rgb[2], a))


def p_float(name, display, v, mn=0.0, mx=1.0):
    return prop(name, display, "Float", float_=v, mn=mn, mx=mx)


def node(nid, typ, stage, x, y, **params):
    return {"id": nid, "type": typ, "stage": stage, "x": x, "y": y, "params": params}


def edge(frm, frm_port, to, to_port):
    return {"from": frm, "fromPort": frm_port, "to": to, "toPort": to_port}


def master(nid, typ, stage, x, y):
    return {"id": nid, "type": typ, "stage": stage, "x": x, "y": y, "params": {}}


def write_graph(file_name, data, guid):
    path = os.path.join(ROOT, "Assets", "Shaders", file_name + ".shadergraph")
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=2)
    with open(path + ".meta", "w", encoding="utf-8") as f:
        json.dump({"guid": guid, "importer": ".shadergraphImporter"}, f, indent=2)


def write_material(file_name, data, guid):
    path = os.path.join(ROOT, "Assets", "Materials", file_name + ".mat")
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=2)
    with open(path + ".meta", "w", encoding="utf-8") as f:
        json.dump({"guid": guid, "importer": ".matImporter"}, f, indent=2)


def material(name, shader_guid, mode="Opaque", cutoff=0.5, double_sided=False, props=None):
    m = {
        "name": name, "shader": shader_guid, "renderingMode": mode,
        "albedoColor": [0.8, 0.8, 0.8, 1], "metallic": 0, "smoothness": 0.5,
        "emissionColor": [0, 0, 0], "emissionIntensity": 0,
        "normalScale": 1, "occlusionStrength": 1,
        "tiling": [1, 1], "offset": [0, 0],
        "albedoMap": "", "normalMap": "", "ormMap": "", "emissiveMap": "",
        "alphaCutoff": cutoff, "doubleSided": double_sided,
    }
    if props:
        m["graphProps"] = props
    return m


# ====================================================================== 1. Custom Light (banded toon-ish diffuse via Light stage)
def custom_light_graph():
    g = {
        "name": "Custom Light", "version": 3, "shaderType": "spatial", "nextNodeId": 130,
        "properties": [
            p_color("_BaseColor", "Base Color", (0.12, 0.58, 0.54)),
            p_float("_Metallic", "Metallic", 0.15),
            p_float("_Smoothness", "Smoothness", 0.58),
            p_float("_Bands", "Diffuse Bands", 4.0, 1.0, 8.0),
        ],
        "nodes": [
            master(0, "master", "fragment", 520, 120),
            master(100, "vertex_master", "vertex", 520, 120),
            master(101, "light_master", "light", 960, 150),
            # fragment stage: standard PBR surface from properties
            node(1, "property", "fragment", 40, 60, prop="_BaseColor"),
            node(2, "property", "fragment", 40, 140, prop="_Metallic"),
            node(3, "property", "fragment", 40, 220, prop="_Smoothness"),
            # light stage: diffuse = albedo * floor(saturate(N.L) * bands) / bands  (stylized colour bands)
            node(110, "surface_normal", "light", 20, 20),
            node(111, "light_direction", "light", 20, 100),
            node(112, "dot", "light", 180, 50),
            node(113, "saturate", "light", 320, 50),
            node(114, "property", "light", 20, 180, prop="_Bands"),
            node(115, "multiply", "light", 440, 80),
            node(116, "floor", "light", 560, 80),
            node(117, "divide", "light", 670, 110),
            node(118, "surface_albedo", "light", 440, 220),
            node(119, "multiply", "light", 790, 170),
        ],
        "edges": [
            edge(1, 0, 0, 0), edge(2, 0, 0, 2), edge(3, 0, 0, 3),
            edge(110, 0, 112, 0), edge(111, 0, 112, 1),
            edge(112, 0, 113, 0), edge(113, 0, 115, 0), edge(114, 0, 115, 1),
            edge(115, 0, 116, 0), edge(116, 0, 117, 0), edge(114, 0, 117, 1),
            edge(118, 0, 119, 0), edge(117, 0, 119, 1),
            edge(119, 0, 101, 0),
        ],
    }
    return g


# ====================================================================== 2. Unshaded Hologram (unshaded + blend_add + cull_disabled)
def holo_graph():
    g = {
        "name": "Unshaded Hologram", "version": 3, "shaderType": "spatial", "nextNodeId": 60,
        "renderModes": ["unshaded", "blend_add", "cull_disabled"],
        "properties": [
            p_color("_Color", "Color", (0.16, 0.82, 1.0)),
            p_float("_Intensity", "Intensity", 2.4, 0.0, 8.0),
            p_float("_ScanSpeed", "Scan Speed", 3.0, 0.0, 12.0),
            p_float("_ScanDensity", "Scan Density", 26.0, 1.0, 80.0),
        ],
        "nodes": [
            master(0, "master", "fragment", 620, 120),
            master(100, "vertex_master", "vertex", 520, 120),
            master(101, "light_master", "light", 520, 120),
            node(10, "property", "fragment", 20, 60, prop="_Color"),
            node(11, "property", "fragment", 20, 140, prop="_Intensity"),
            node(12, "property", "fragment", 20, 220, prop="_ScanSpeed"),
            node(13, "property", "fragment", 20, 300, prop="_ScanDensity"),
            node(20, "uv", "fragment", 20, 380),
            node(21, "split", "fragment", 170, 380),
            node(22, "time", "fragment", 20, 470),
            node(23, "multiply", "fragment", 170, 220),
            node(24, "multiply", "fragment", 330, 330),
            node(25, "add", "fragment", 460, 300),
            node(26, "fract", "fragment", 570, 300),
            node(27, "sin", "fragment", 660, 360),
            node(29, "const_float", "fragment", 570, 420, value=0.5),
            node(28, "multiply", "fragment", 760, 380),
            node(30, "add", "fragment", 860, 400),
            node(31, "saturate", "fragment", 960, 400),
            node(32, "multiply", "fragment", 1060, 400),
            node(33, "multiply", "fragment", 1180, 220),
        ],
        "edges": [
            edge(20, 0, 21, 0), edge(22, 0, 23, 0), edge(12, 0, 23, 1),
            edge(21, 1, 24, 0), edge(13, 0, 24, 1),
            edge(23, 0, 25, 0), edge(24, 0, 25, 1),
            edge(25, 0, 26, 0), edge(26, 0, 27, 0),
            edge(27, 0, 28, 0), edge(29, 0, 28, 1),
            edge(28, 0, 30, 0), edge(29, 0, 30, 1),
            edge(30, 0, 31, 0), edge(31, 0, 32, 0), edge(11, 0, 32, 1),
            edge(10, 0, 33, 0), edge(32, 0, 33, 1),
            edge(33, 0, 0, 0),
        ],
    }
    return g


# ====================================================================== 3. Displace Cutout (vertex wave + procedural cutout alpha)
def displace_cutout_graph():
    g = {
        "name": "Displace Cutout", "version": 3, "shaderType": "spatial", "nextNodeId": 60,
        "properties": [
            p_color("_BaseColor", "Base Color", (0.28, 0.78, 0.24)),
            p_float("_Metallic", "Metallic", 0.0),
            p_float("_Smoothness", "Smoothness", 0.45),
            p_float("_WaveAmount", "Wave Amount", 0.09, 0.0, 0.5),
            p_float("_WaveSpeed", "Wave Speed", 2.4, 0.0, 12.0),
            p_float("_StripeScale", "Stripe Scale", 5.0, 1.0, 20.0),
        ],
        "nodes": [
            master(0, "master", "fragment", 620, 120),
            master(100, "vertex_master", "vertex", 560, 160),
            master(101, "light_master", "light", 520, 120),
            # fragment: properties -> PBR surface; alpha = floor(fract((u+v) * scale) * 2)  (striped holes via Cutout)
            node(1, "property", "fragment", 20, 40, prop="_BaseColor"),
            node(2, "property", "fragment", 20, 120, prop="_Metallic"),
            node(3, "property", "fragment", 20, 200, prop="_Smoothness"),
            node(10, "property", "fragment", 20, 280, prop="_StripeScale"),
            node(20, "uv", "fragment", 20, 360),
            node(21, "split", "fragment", 160, 360),
            node(22, "add", "fragment", 300, 360),
            node(23, "multiply", "fragment", 420, 330),
            node(24, "fract", "fragment", 540, 330),
            node(25, "const_float", "fragment", 420, 430, value=2.0),
            node(26, "multiply", "fragment", 640, 380),
            node(27, "floor", "fragment", 750, 380),
            # vertex: position + normal * sin(time * speed) * amount
            node(30, "time", "vertex", 20, 20),
            node(31, "property", "vertex", 20, 100, prop="_WaveSpeed"),
            node(32, "multiply", "vertex", 180, 50),
            node(33, "sin", "vertex", 310, 50),
            node(34, "property", "vertex", 20, 180, prop="_WaveAmount"),
            node(35, "multiply", "vertex", 440, 100),
            node(36, "vertex_normal", "vertex", 180, 210),
            node(37, "multiply", "vertex", 440, 220),
            node(38, "vertex_position", "vertex", 180, 310),
            node(39, "add", "vertex", 590, 260),
        ],
        "edges": [
            edge(1, 0, 0, 0), edge(2, 0, 0, 2), edge(3, 0, 0, 3),
            edge(20, 0, 21, 0), edge(21, 0, 22, 0), edge(21, 1, 22, 1),
            edge(22, 0, 23, 0), edge(10, 0, 23, 1),
            edge(23, 0, 24, 0), edge(24, 0, 26, 0), edge(25, 0, 26, 1),
            edge(26, 0, 27, 0), edge(27, 0, 0, 1),
            edge(30, 0, 32, 0), edge(31, 0, 32, 1), edge(32, 0, 33, 0),
            edge(33, 0, 35, 0), edge(34, 0, 35, 1),
            edge(36, 0, 37, 0), edge(35, 0, 37, 1),
            edge(38, 0, 39, 0), edge(37, 0, 39, 1),
            edge(39, 0, 100, 0),
        ],
    }
    return g


# ====================================================================== 4. Inside Out (cull_front + unshaded)
def inside_out_graph():
    g = {
        "name": "Inside Out", "version": 3, "shaderType": "spatial", "nextNodeId": 20,
        "renderModes": ["cull_front", "unshaded"],
        "properties": [
            p_color("_BaseColor", "Base Color", (0.62, 0.22, 0.82)),
        ],
        "nodes": [
            master(0, "master", "fragment", 520, 120),
            master(100, "vertex_master", "vertex", 520, 120),
            master(101, "light_master", "light", 520, 120),
            node(1, "property", "fragment", 40, 60, prop="_BaseColor"),
        ],
        "edges": [edge(1, 0, 0, 0)],
    }
    return g


def main():
    gl_guid = "c0a1b2c3d4e5f60718293a4b5c6d7e11"
    write_graph("Custom Light", custom_light_graph(), gl_guid)
    write_material("Custom Light", material("Custom Light", gl_guid, props={
        "_BaseColor": [0.12, 0.58, 0.54, 1], "_Metallic": [0.15, 0, 0, 0], "_Smoothness": [0.58, 0, 0, 0], "_Bands": [4, 0, 0, 0],
    }), "c0a1b2c3d4e5f60718293a4b5c6d7e12")

    holo_guid = "c0a1b2c3d4e5f60718293a4b5c6d7e21"
    write_graph("Unshaded Hologram", holo_graph(), holo_guid)
    write_material("Unshaded Hologram", material("Unshaded Hologram", holo_guid, props={
        "_Color": [0.16, 0.82, 1.0, 1], "_Intensity": [2.4, 0, 0, 0], "_ScanSpeed": [3.0, 0, 0, 0], "_ScanDensity": [26.0, 0, 0, 0],
    }), "c0a1b2c3d4e5f60718293a4b5c6d7e22")

    cut_guid = "c0a1b2c3d4e5f60718293a4b5c6d7e31"
    write_graph("Displace Cutout", displace_cutout_graph(), cut_guid)
    write_material("Displace Cutout", material("Displace Cutout", cut_guid, mode="Cutout", cutoff=0.5, props={
        "_BaseColor": [0.28, 0.78, 0.24, 1], "_Metallic": [0, 0, 0, 0], "_Smoothness": [0.45, 0, 0, 0],
        "_WaveAmount": [0.09, 0, 0, 0], "_WaveSpeed": [2.4, 0, 0, 0], "_StripeScale": [5.0, 0, 0, 0],
    }), "c0a1b2c3d4e5f60718293a4b5c6d7e32")

    io_guid = "c0a1b2c3d4e5f60718293a4b5c6d7e41"
    write_graph("Inside Out", inside_out_graph(), io_guid)
    write_material("Inside Out", material("Inside Out", io_guid, props={
        "_BaseColor": [0.62, 0.22, 0.82, 1],
    }), "c0a1b2c3d4e5f60718293a4b5c6d7e42")
    print("R2 showcase shader graphs + materials written.")


if __name__ == "__main__":
    main()
