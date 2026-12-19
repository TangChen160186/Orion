// Temporal anti-aliasing resolve: camera-reprojected history with 3x3 neighborhood clamping (no per-object motion vectors).
#include "Common.wgsl"

@group(0) @binding(0) var<uniform> frame: FrameUniforms;
@group(0) @binding(1) var curTex: texture_2d<f32>;
@group(0) @binding(2) var histTex: texture_2d<f32>;
@group(0) @binding(3) var depthTex: texture_depth_2d;
@group(0) @binding(4) var samp: sampler;
@group(0) @binding(5) var<uniform> taa: vec4f; // x = blend weight (current frame), y = reset flag

struct VSOut {
  @builtin(position) pos: vec4f,
  @location(0) uv: vec2f,
};

@vertex fn vs_main(@builtin(vertex_index) vi: u32) -> VSOut {
  var o: VSOut;
  let x = f32((vi << 1u) & 2u) * 2.0 - 1.0;
  let y = f32(vi & 2u) * 2.0 - 1.0;
  o.pos = vec4f(x, y, 0.0, 1.0);
  o.uv = vec2f(x * 0.5 + 0.5, 0.5 - y * 0.5);
  return o;
}

@fragment fn fs_main(i: VSOut) -> @location(0) vec4f {
  let cur = textureSampleLevel(curTex, samp, i.uv, 0.0).rgb;
  if (taa.y > 0.5) { return vec4f(cur, 1.0); }
  let d = textureSampleLevel(depthTex, samp, i.uv, 0.0);
  if (d >= 0.99999) { return vec4f(cur, 1.0); }
  let clip = vec4f(i.uv.x * 2.0 - 1.0, 1.0 - i.uv.y * 2.0, d, 1.0);
  let w = frame.invViewProj * clip;
  if (abs(w.w) < 1e-6) { return vec4f(cur, 1.0); }
  let world = w.xyz / w.w;
  let pc = frame.prevViewProj * vec4f(world, 1.0);
  if (pc.w <= 1e-5) { return vec4f(cur, 1.0); }
  let puv = vec2f(pc.x / pc.w * 0.5 + 0.5, 0.5 - pc.y / pc.w * 0.5);
  if (puv.x < 0.002 || puv.x > 0.998 || puv.y < 0.002 || puv.y > 0.998) { return vec4f(cur, 1.0); }
  // 3x3 neighborhood clamp of the current frame suppresses ghosting from disocclusion / moving objects
  let texel = 1.0 / vec2f(textureDimensions(curTex));
  var mn = cur;
  var mx = cur;
  for (var y = -1; y <= 1; y = y + 1) {
    for (var x = -1; x <= 1; x = x + 1) {
      if (x == 0 && y == 0) { continue; }
      let c = textureSampleLevel(curTex, samp, i.uv + vec2f(f32(x), f32(y)) * texel, 0.0).rgb;
      mn = min(mn, c);
      mx = max(mx, c);
    }
  }
  let hist = clamp(textureSampleLevel(histTex, samp, puv, 0.0).rgb, mn, mx);
  return vec4f(mix(hist, cur, clamp(taa.x, 0.02, 1.0)), 1.0);
}
