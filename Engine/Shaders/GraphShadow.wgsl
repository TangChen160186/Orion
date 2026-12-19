// Orion Engine - Shader Graph generated shadow depth shader
// Runs the graph's Vertex stage (displacement must match the forward pass) and provides an alpha-cutout fragment stage
// used when the material uses Cutout. Bind groups: 0 = shadow UBO (dynamic offset), 1 = graph material, 2 = object, 3 = skin/morph.
#include "Common.wgsl"
#include "GraphCommon.wgsl"
//@@GRAPH_CONSTS@@
//@@FUNCTIONS@@

@group(0) @binding(0) var<uniform> shadow: ShadowUniforms;
@group(1) @binding(0) var<uniform> mat: GraphMaterialUniforms;
@group(1) @binding(1) var tex0: texture_2d<f32>;
@group(1) @binding(2) var tex1: texture_2d<f32>;
@group(1) @binding(3) var tex2: texture_2d<f32>;
@group(1) @binding(4) var matSampler: sampler;
@group(2) @binding(0) var<uniform> obj: ObjectUniforms;
@group(3) @binding(0) var<storage, read> skinPalette: array<mat4x4f>;
@group(3) @binding(1) var<storage, read> morphDeltas: array<vec4f>;

fn graph_time() -> f32 { return shadow.params.z; }

struct VSIn {
  @location(0) position: vec3f,
  @location(1) normal: vec4f,   // snorm8x4 packed normal
  @location(2) tangent: vec4f,  // snorm8x4 packed tangent (w = handedness sign)
  @location(3) uv: vec2f,
  @location(4) joints: vec4u,   // uint8x4 joint indices
  @location(5) weights: vec4f,  // unorm8x4 skin weights
};

struct GraphVSIn {
  position: vec3f,
  normal: vec3f,
  uv: vec2f,
};

struct VSOut {
  @builtin(position) clipPos: vec4f,
  @location(0) worldPos: vec3f,
  @location(1) worldNormal: vec3f,
  @location(2) uv: vec2f,
  @location(3) dist: f32,
};

struct VertexSurface {
  position: vec3f,
  normal: vec3f,
  uv: vec2f,
};

fn eval_vertex(v: GraphVSIn) -> VertexSurface {
  var s: VertexSurface;
  //@@VERTEX_CODE@@
  return s;
}

@vertex fn vs_main(v: VSIn, @builtin(vertex_index) vid: u32) -> VSOut {
  var o: VSOut;
  var p = v.position;
  var n = normalize(v.normal.xyz);
  let mc = u32(obj.p1.y);
  if (mc > 0u) {
    let base = u32(obj.p1.x);
    let vc = u32(obj.p1.z);
    var mw = array<f32, 8>(obj.p2.x, obj.p2.y, obj.p2.z, obj.p2.w, obj.p3.x, obj.p3.y, obj.p3.z, obj.p3.w);
    var dp = vec3f(0.0);
    var dn = vec3f(0.0);
    for (var k = 0u; k < mc; k = k + 1u) {
      let w = mw[k];
      if (abs(w) > 1e-6) {
        let oo = base + k * vc * 2u;
        dp += morphDeltas[oo + vid].xyz * w;
        dn += morphDeltas[oo + vc + vid].xyz * w;
      }
    }
    p += dp;
    n = normalize(n + dn);
  }
  var vin: GraphVSIn;
  vin.position = p;
  vin.normal = n;
  vin.uv = v.uv;
  if (obj.p0.y > 0.5) {
    let base = u32(obj.p0.x);
    let ws = max(v.weights.x + v.weights.y + v.weights.z + v.weights.w, 1e-4);
    let w = v.weights / ws;
    let j = v.joints;
    var m: mat4x4f;
    if (w.x > 0.0) { m += skinPalette[base + j.x] * w.x; }
    if (w.y > 0.0) { m += skinPalette[base + j.y] * w.y; }
    if (w.z > 0.0) { m += skinPalette[base + j.z] * w.z; }
    if (w.w > 0.0) { m += skinPalette[base + j.w] * w.w; }
    vin.position = (m * vec4f(p, 1.0)).xyz;
    vin.normal = (m * vec4f(n, 0.0)).xyz;
  }
  let vs = eval_vertex(vin);
  let wp = obj.model * vec4f(vs.position, 1.0);
  o.worldPos = wp.xyz;
  o.worldNormal = (obj.normalMatrix * vec4f(vs.normal, 0.0)).xyz;
  o.uv = vs.uv;
  o.clipPos = shadow.lightViewProj * wp;
  o.dist = length(wp.xyz - shadow.pad0.xyz) / max(shadow.pad0.w, 0.001);
  return o;
}

struct GraphSurface {
  baseColor: vec4f,
  metallic: f32,
  roughness: f32,
  ao: f32,
  emission: vec3f,
  normalTS: vec3f,
  useNormal: f32,
};

fn eval_graph(i: VSOut, uv: vec2f, geoN: vec3f, V: vec3f) -> GraphSurface {
  var s: GraphSurface;
  //@@GRAPH_CODE@@
  return s;
}

// Depth-only cutout: discards fragments below the material alpha cutoff; writes no colour (void entry point).
@fragment fn fs_cutout(i: VSOut, @builtin(front_facing) frontFacing: bool) {
  let uv = i.uv * mat.uvParams.xy + mat.uvParams.zw;
  var N = normalize(i.worldNormal);
  if (!frontFacing) { N = -N; }
  let s = eval_graph(i, uv, N, vec3f(0.0, 0.0, 1.0));
  let alpha = s.baseColor.a * obj.tint.a;
  if (mat.flags.z > 0.0 && alpha < mat.flags.z) { discard; }
}

// Point light cube shadow face: linear distance / range (shadow.pad0 = light position xyz, range w), alpha cutout respected.
@fragment fn fs_point(i: VSOut, @builtin(front_facing) frontFacing: bool) -> @location(0) vec4f {
  let uv = i.uv * mat.uvParams.xy + mat.uvParams.zw;
  var N = normalize(i.worldNormal);
  if (!frontFacing) { N = -N; }
  let s = eval_graph(i, uv, N, vec3f(0.0, 0.0, 1.0));
  let alpha = s.baseColor.a * obj.tint.a;
  if (mat.flags.z > 0.0 && alpha < mat.flags.z) { discard; }
  let d = i.dist;
  return vec4f(d, d, d, 1.0);
}
