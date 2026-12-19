// Projected decal: draws the decal's unit-cube volume, reconstructs the opaque scene world position from depth and
// blends the decal texture onto surfaces inside the box (local space [-0.5, 0.5]^3, projected along local Z).
#include "Common.wgsl"

struct DecalUniforms {
  world: mat4x4f,
  worldToLocal: mat4x4f,
  color: vec4f,    // rgb tint, a opacity
  params: vec4f,   // x = normal strength, y = edge fade, z/w reserved
};

@group(0) @binding(0) var<uniform> frame: FrameUniforms;
@group(0) @binding(1) var<uniform> decal: DecalUniforms;
@group(0) @binding(2) var depthTex: texture_depth_2d;
@group(0) @binding(3) var albedoTex: texture_2d<f32>;
@group(0) @binding(4) var samp: sampler;

struct VSIn {
  @location(0) position: vec3f,
};

struct VSOut {
  @builtin(position) clipPos: vec4f,
};

@vertex fn vs_main(v: VSIn) -> VSOut {
  var o: VSOut;
  o.clipPos = frame.viewProj * decal.world * vec4f(v.position, 1.0);
  return o;
}

@fragment fn fs_main(i: VSOut) -> @location(0) vec4f {
  let dims = vec2i(textureDimensions(depthTex));
  let px = clamp(vec2i(i.clipPos.xy), vec2i(0), dims - vec2i(1));
  let d = textureLoad(depthTex, px, 0);
  if (d >= 0.99999) { discard; }
  let uv = i.clipPos.xy * frame.screenParams.zw;
  let w = frame.invViewProj * vec4f(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, d, 1.0);
  let world = w.xyz / w.w;
  let lp = (decal.worldToLocal * vec4f(world, 1.0)).xyz;
  if (abs(lp.x) > 0.5 || abs(lp.y) > 0.5 || abs(lp.z) > 0.5) { discard; }
  let u = lp.x + 0.5;
  let v = 0.5 - lp.y;
  let s = textureSample(albedoTex, samp, vec2f(u, v));
  let fade = max(decal.params.y, 0.01);
  let edge = smoothstep(0.5, 0.5 - fade, abs(lp.x)) * smoothstep(0.5, 0.5 - fade, abs(lp.y)) * smoothstep(0.5, 0.5 - fade * 1.4, abs(lp.z));
  let a = s.a * decal.color.a * edge;
  if (a <= 0.002) { discard; }
  return vec4f(s.rgb * decal.color.rgb, a);
}
