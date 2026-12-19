// Point light cube shadow face: writes linear distance / range into an Rgba16float atlas cell
#include "Common.wgsl"

struct PointShadowVSIn {
  @location(0) position: vec3f,
  @location(4) joints: vec4u,
  @location(5) weights: vec4f,
};

@group(0) @binding(0) var<uniform> shadow: ShadowUniforms;
@group(1) @binding(0) var<uniform> obj: ObjectUniforms;
@group(2) @binding(0) var<storage, read> skinPalette: array<mat4x4f>;
@group(2) @binding(1) var<storage, read> morphDeltas: array<vec4f>;
@group(2) @binding(2) var<storage, read> objects: array<ObjectUniforms>;

struct VSOut {
  @builtin(position) clipPos: vec4f,
  @location(0) dist: f32,
};

@vertex fn vs_main(v: PointShadowVSIn, @builtin(vertex_index) vid: u32, @builtin(instance_index) iid: u32) -> VSOut {
  var obju = obj;
  if (obj.p4.y > 0.5) { obju = objects[u32(obj.p4.x) + iid]; }
  var p = v.position;
  let mc = u32(obju.p1.y);
  if (mc > 0u) {
    let base = u32(obju.p1.x);
    let vc = u32(obju.p1.z);
    var mw = array<f32, 8>(obju.p2.x, obju.p2.y, obju.p2.z, obju.p2.w, obju.p3.x, obju.p3.y, obju.p3.z, obju.p3.w);
    var dp = vec3f(0.0);
    for (var k = 0u; k < mc; k = k + 1u) {
      let w = mw[k];
      if (abs(w) > 1e-6) { dp += morphDeltas[base + k * vc * 2u + vid].xyz * w; }
    }
    p += dp;
  }
  if (obju.p0.y > 0.5) {
    let base = u32(obju.p0.x);
    let ws = max(v.weights.x + v.weights.y + v.weights.z + v.weights.w, 1e-4);
    let w = v.weights / ws;
    let j = v.joints;
    var m: mat4x4f;
    if (w.x > 0.0) { m += skinPalette[base + j.x] * w.x; }
    if (w.y > 0.0) { m += skinPalette[base + j.y] * w.y; }
    if (w.z > 0.0) { m += skinPalette[base + j.z] * w.z; }
    if (w.w > 0.0) { m += skinPalette[base + j.w] * w.w; }
    p = (m * vec4f(p, 1.0)).xyz;
  }
  let wp = obju.model * vec4f(p, 1.0);
  var o: VSOut;
  o.clipPos = shadow.lightViewProj * wp;
  o.dist = length(wp.xyz - shadow.pad0.xyz) / max(shadow.pad0.w, 0.001);
  return o;
}

@fragment fn fs_main(i: VSOut) -> @location(0) vec4f {
  return vec4f(i.dist, i.dist, i.dist, 1.0);
}
