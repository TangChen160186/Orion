// Renders the selected object's mesh into a full-resolution R8 mask (white = object pixels, supports GPU skinning).
#include "Common.wgsl"

struct SelVSIn {
  @location(0) position: vec3f,
  @location(4) joints: vec4u,
  @location(5) weights: vec4f,
};

@group(0) @binding(0) var<uniform> frame: FrameUniforms;
@group(1) @binding(0) var<uniform> obj: ObjectUniforms;
@group(2) @binding(0) var<storage, read> skinPalette: array<mat4x4f>;
@group(2) @binding(1) var<storage, read> morphDeltas: array<vec4f>;

@vertex fn vs_main(v: SelVSIn, @builtin(vertex_index) vid: u32) -> @builtin(position) vec4f {
  var p = v.position;
  let mc = u32(obj.p1.y);
  if (mc > 0u) {
    let base = u32(obj.p1.x);
    let vc = u32(obj.p1.z);
    var mw = array<f32, 8>(obj.p2.x, obj.p2.y, obj.p2.z, obj.p2.w, obj.p3.x, obj.p3.y, obj.p3.z, obj.p3.w);
    var dp = vec3f(0.0);
    for (var k = 0u; k < mc; k = k + 1u) {
      let w = mw[k];
      if (abs(w) > 1e-6) { dp += morphDeltas[base + k * vc * 2u + vid].xyz * w; }
    }
    p += dp;
  }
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
    p = (m * vec4f(p, 1.0)).xyz;
  }
  return frame.viewProj * obj.model * vec4f(p, 1.0);
}

@fragment fn fs_main() -> @location(0) vec4f {
  return vec4f(1.0, 1.0, 1.0, 1.0);
}
