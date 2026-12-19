"""Generates the R6 material-ecosystem showcase assets.

Creates:
  Assets/Shaders/Film Post.shadergraph            (shaderType: post, warm grade + vignette + pulse)
  Assets/Shaders/Aurora Sky.shadergraph           (shaderType: sky, gradient + animated aurora bands)
  Assets/Shaders/Keyword Glow.shadergraph         (keywords GLOW / PULSE) + Keyword Glow On/Off .mat
  Assets/Shaders/Custom Function.shadergraph      (custom WGSL function node) + Custom Function.mat
  Assets/Settings/Default Pipeline.renderpipeline (Low / Medium / High / Ultra quality tiers)

Run from the project root:  python Tools/gen_r6_assets.py
"""
import json, os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

def node(nid, typ, px, py, stage="fragment", **params):
    return {"id": nid, "type": typ, "stage": stage, "x": px, "y": py, "params": params}

def edge(frm, frm_port, to, to_port):
    return {"from": frm, "fromPort": frm_port, "to": to, "toPort": to_port}

def write(path, data, guid, importer):
    full = os.path.join(ROOT, path)
    os.makedirs(os.path.dirname(full), exist_ok=True)
    with open(full, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=2)
    with open(full + ".meta", "w", encoding="utf-8") as f:
        json.dump({"guid": guid, "importer": importer}, f, indent=2)

def graph(name, shader_type, nodes, edges, next_id, keywords=None):
    g = {"name": name, "version": 4, "shaderType": shader_type, "nextNodeId": next_id, "properties": [], "nodes": nodes, "edges": edges}
    if keywords:
        g["keywords"] = keywords
    return g

# ---------------------------------------------------------------------- 1. Film Post
def film_post():
    n = [
        node(0, "post_master", 720, 120),
        node(1, "post_screen_uv", 0, 0),
        node(2, "post_scene_color", 0, 120),
        node(3, "const_float", 0, 200, value=0.5),
        node(4, "split", 150, 0),
        node(5, "subtract", 280, 20),
        node(6, "subtract", 280, 110),
        node(7, "multiply", 400, 20),
        node(8, "multiply", 400, 110),
        node(9, "add", 500, 60),
        node(10, "const_float", 400, 200, value=0.5),
        node(11, "power", 600, 60),
        node(12, "const_float", 500, 260, value=1.35),
        node(13, "multiply", 700, 60),
        node(14, "saturate", 800, 60),
        node(15, "oneminus", 900, 60),
        node(16, "const_vec3", 0, 340, x=1.05, y=1.0, z=0.92),
        node(17, "multiply", 200, 160),
        node(18, "multiply", 1000, 120),
        node(19, "time", 0, 460),
        node(20, "const_float", 0, 540, value=1.7),
        node(21, "multiply", 150, 480),
        node(22, "sin", 280, 480),
        node(23, "const_float", 150, 580, value=0.035),
        node(24, "multiply", 400, 500),
        node(25, "const_float", 400, 580, value=0.965),
        node(26, "add", 520, 520),
        node(27, "multiply", 1140, 120),
    ]
    e = [
        edge(1, 0, 4, 0),
        edge(4, 0, 5, 0), edge(3, 0, 5, 1),
        edge(4, 1, 6, 0), edge(3, 0, 6, 1),
        edge(5, 0, 7, 0), edge(5, 0, 7, 1),
        edge(6, 0, 8, 0), edge(6, 0, 8, 1),
        edge(7, 0, 9, 0), edge(8, 0, 9, 1),
        edge(9, 0, 11, 0), edge(10, 0, 11, 1),
        edge(11, 0, 13, 0), edge(12, 0, 13, 1),
        edge(13, 0, 14, 0), edge(14, 0, 15, 0),
        edge(2, 0, 17, 0), edge(16, 0, 17, 1),
        edge(17, 0, 18, 0), edge(15, 0, 18, 1),
        edge(19, 0, 21, 0), edge(20, 0, 21, 1),
        edge(21, 0, 22, 0),
        edge(22, 0, 24, 0), edge(23, 0, 24, 1),
        edge(24, 0, 26, 1), edge(25, 0, 26, 0),
        edge(18, 0, 27, 0), edge(26, 0, 27, 1),
        edge(27, 0, 0, 0),
    ]
    return graph("Film Post", "post", n, e, 40)

# ---------------------------------------------------------------------- 2. Aurora Sky
def aurora_sky():
    n = [
        node(0, "sky_master", 1020, 140),
        node(1, "sky_direction", 0, 0),
        node(2, "split", 140, 0),
        node(3, "time", 0, 420),
        node(4, "const_float", 0, 120, value=0.15),
        node(5, "add", 280, 20),
        node(6, "const_float", 280, 120, value=1.4),
        node(7, "multiply", 400, 20),
        node(8, "saturate", 520, 20),
        node(9, "const_vec3", 520, 140, x=0.95, y=0.42, z=0.22),
        node(10, "const_vec3", 520, 240, x=0.03, y=0.08, z=0.28),
        node(11, "lerp", 680, 160),
        node(12, "const_float", 140, 160, value=5.0),
        node(13, "multiply", 280, 180),
        node(14, "const_float", 140, 260, value=2.5),
        node(15, "multiply", 280, 280),
        node(16, "add", 400, 220),
        node(17, "const_float", 140, 520, value=0.6),
        node(18, "multiply", 280, 420),
        node(19, "add", 520, 320),
        node(20, "sin", 640, 320),
        node(21, "const_float", 520, 420, value=0.5),
        node(22, "multiply", 720, 360),
        node(23, "add", 820, 360),
        node(24, "saturate", 900, 360),
        node(25, "const_float", 820, 460, value=3.0),
        node(26, "power", 980, 360),
        node(27, "const_float", 280, 40, value=2.2),
        node(28, "multiply", 420, 100),
        node(29, "saturate", 540, 100),
        node(30, "multiply", 1100, 220),
        node(31, "const_float", 1100, 320, value=0.6),
        node(32, "multiply", 1200, 240),
        node(33, "const_vec3", 1200, 350, x=0.10, y=0.86, z=0.45),
        node(34, "lerp", 1380, 180),
    ]
    e = [
        edge(1, 0, 2, 0),
        edge(2, 1, 5, 0), edge(4, 0, 5, 1),
        edge(5, 0, 7, 0), edge(6, 0, 7, 1),
        edge(7, 0, 8, 0),
        edge(9, 0, 11, 0), edge(10, 0, 11, 1), edge(8, 0, 11, 2),
        edge(2, 0, 13, 0), edge(12, 0, 13, 1),
        edge(2, 2, 15, 0), edge(14, 0, 15, 1),
        edge(13, 0, 16, 0), edge(15, 0, 16, 1),
        edge(3, 0, 18, 0), edge(17, 0, 18, 1),
        edge(16, 0, 19, 0), edge(18, 0, 19, 1),
        edge(19, 0, 20, 0),
        edge(20, 0, 22, 0), edge(21, 0, 22, 1),
        edge(22, 0, 23, 0), edge(21, 0, 23, 1),
        edge(23, 0, 24, 0),
        edge(24, 0, 26, 0), edge(25, 0, 26, 1),
        edge(2, 1, 28, 0), edge(27, 0, 28, 1),
        edge(28, 0, 29, 0),
        edge(26, 0, 30, 0), edge(29, 0, 30, 1),
        edge(30, 0, 32, 0), edge(31, 0, 32, 1),
        edge(11, 0, 34, 0), edge(33, 0, 34, 1), edge(32, 0, 34, 2),
        edge(34, 0, 0, 0),
    ]
    return graph("Aurora Sky", "sky", n, e, 48)

# ---------------------------------------------------------------------- 3. Keyword Glow
def keyword_glow():
    n = [
        node(0, "master", 620, 140),
        node(100, "vertex_master", 620, 140, stage="vertex"),
        node(101, "light_master", 1000, 150, stage="light"),
        node(1, "const_vec3", 40, 60, x=0.04, y=0.16, z=0.19),
        node(2, "const_vec3", 40, 300, x=2.4, y=0.85, z=0.28),
        node(3, "keyword_bool", 40, 180, keyword="GLOW"),
        node(4, "keyword_bool", 40, 420, keyword="PULSE"),
        node(5, "time", 40, 520),
        node(6, "const_float", 40, 600, value=3.0),
        node(7, "multiply", 180, 540),
        node(8, "sin", 300, 540),
        node(9, "const_float", 300, 620, value=0.5),
        node(10, "multiply", 420, 560),
        node(11, "add", 520, 580),
        node(12, "const_float", 520, 680, value=1.0),
        node(13, "lerp", 640, 560),
        node(14, "multiply", 300, 300),
        node(15, "multiply", 760, 360),
    ]
    e = [
        edge(1, 0, 0, 0),
        edge(5, 0, 7, 0), edge(6, 0, 7, 1),
        edge(7, 0, 8, 0),
        edge(8, 0, 10, 0), edge(9, 0, 10, 1),
        edge(10, 0, 11, 0), edge(9, 0, 11, 1),
        edge(12, 0, 13, 0), edge(11, 0, 13, 1), edge(4, 0, 13, 2),
        edge(2, 0, 14, 0), edge(3, 0, 14, 1),
        edge(14, 0, 15, 0), edge(13, 0, 15, 1),
        edge(15, 0, 0, 5),
    ]
    return graph("Keyword Glow", "spatial", n, e, 30, keywords=["GLOW", "PULSE"])

# ---------------------------------------------------------------------- 4. Custom Function
CUSTOM_CODE = """let d = length(a.xy - vec2f(0.5, 0.5));
let ring = abs(fract(d * 6.0 + b.x) - 0.5) * 2.0;
let stripes = smoothstep(0.15, 0.55, ring);
let col = mix(vec3f(0.08, 0.12, 0.40), vec3f(0.95, 0.55, 0.15), stripes);
return vec4f(col, 1.0);"""

def custom_function():
    n = [
        node(0, "master", 520, 120),
        node(100, "vertex_master", 520, 120, stage="vertex"),
        node(101, "light_master", 960, 150, stage="light"),
        node(1, "uv", 40, 60),
        node(2, "time", 40, 180),
        node(3, "custom_function", 300, 100, code=CUSTOM_CODE),
    ]
    e = [
        edge(1, 0, 3, 0), edge(2, 0, 3, 1),
        edge(3, 0, 0, 0),
    ]
    return graph("Custom Function", "spatial", n, e, 12)

def mat(name, shader_guid, **extra):
    m = {
        "name": name, "shader": shader_guid, "renderingMode": "Opaque",
        "albedoColor": [0.8, 0.8, 0.8, 1], "metallic": 0, "smoothness": 0.5,
        "emissionColor": [0, 0, 0], "emissionIntensity": 0, "normalScale": 1, "occlusionStrength": 1,
        "tiling": [1, 1], "offset": [0, 0], "albedoMap": "", "normalMap": "", "ormMap": "", "emissiveMap": "",
        "alphaCutoff": 0.5, "doubleSided": False,
    }
    m.update(extra)
    return m

def pipeline():
    def q(name, **kw):
        base = {"name": name, "shadowResolution": 2048, "shadowDistance": 45, "cascadeCount": 4, "pointShadows": True,
                "pointShadowResolution": 512, "ssao": True, "bloom": True, "taa": False, "autoExposure": False, "ssr": False,
                "instancing": True, "hiZOcclusion": True, "exposure": 0.94, "ssaoIntensity": 0.95, "bloomIntensity": 0.65}
        base.update(kw)
        return base
    return {
        "name": "Default Pipeline", "defaultQuality": 2,
        "qualityLevels": [
            q("Low", shadowResolution=512, shadowDistance=22, cascadeCount=2, pointShadows=False, pointShadowResolution=256, ssao=False, bloom=False),
            q("Medium", shadowResolution=1024, shadowDistance=32, cascadeCount=3, pointShadowResolution=256),
            q("High"),
            q("Ultra", shadowResolution=4096, shadowDistance=70, cascadeCount=4, pointShadowResolution=1024, taa=True, exposure=0.9),
        ],
    }

if __name__ == "__main__":
    g1 = "e6a1b2c3d4e5f60718293a4b5c6d7e11"
    g2 = "e6a1b2c3d4e5f60718293a4b5c6d7e12"
    g3 = "e6a1b2c3d4e5f60718293a4b5c6d7e13"
    g4 = "e6a1b2c3d4e5f60718293a4b5c6d7e14"
    write("Assets/Shaders/Film Post.shadergraph", film_post(), g1, ".shadergraphImporter")
    write("Assets/Shaders/Aurora Sky.shadergraph", aurora_sky(), g2, ".shadergraphImporter")
    write("Assets/Shaders/Keyword Glow.shadergraph", keyword_glow(), g3, ".shadergraphImporter")
    write("Assets/Shaders/Custom Function.shadergraph", custom_function(), g4, ".shadergraphImporter")
    write("Assets/Materials/Keyword Glow On.mat", mat("Keyword Glow On", g3, keywords=["GLOW"]), "e6b2c3d4e5f60718293a4b5c6d7e8f21", ".matImporter")
    write("Assets/Materials/Keyword Glow Pulse.mat", mat("Keyword Glow Pulse", g3, keywords=["GLOW", "PULSE"]), "e6b2c3d4e5f60718293a4b5c6d7e8f22", ".matImporter")
    write("Assets/Materials/Keyword Glow Off.mat", mat("Keyword Glow Off", g3), "e6b2c3d4e5f60718293a4b5c6d7e8f23", ".matImporter")
    write("Assets/Materials/Custom Function.mat", mat("Custom Function", g4, smoothness=0.25), "e6b2c3d4e5f60718293a4b5c6d7e8f24", ".matImporter")
    write("Assets/Settings/Default Pipeline.renderpipeline", pipeline(), "e6d4a5b6c7d8e9f0a1b2c3d4e5f60701", ".renderPipelineImporter")
    print("generated R6 assets")
