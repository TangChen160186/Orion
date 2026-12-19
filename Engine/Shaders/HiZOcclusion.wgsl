// GPU-driven Hi-Z occlusion test: for every indirect draw slot, tests the object's bounding sphere against the
// current frame's max-depth pyramid; fully occluded draws get instanceCount = 0 in the indirect args buffer.
#include "Common.wgsl"

@group(0) @binding(0) var<uniform> frame: FrameUniforms;
@group(0) @binding(1) var<storage, read> drawInfo: array<vec4f>;   // xyz = world center, w = radius
@group(0) @binding(2) var<storage, read_write> args: array<u32>;   // 5 u32 per slot (DrawIndexedIndirect args)
@group(0) @binding(3) var hiz0: texture_2d<f32>;
@group(0) @binding(4) var hiz1: texture_2d<f32>;
@group(0) @binding(5) var hiz2: texture_2d<f32>;
@group(0) @binding(6) var hiz3: texture_2d<f32>;
@group(0) @binding(7) var hiz4: texture_2d<f32>;
@group(0) @binding(8) var<storage, read_write> counter: array<atomic<u32>>;

fn hizMax(level: i32, tp: vec2i) -> f32 {
  if (level <= 0) { let d = vec2i(textureDimensions(hiz0)); return textureLoad(hiz0, clamp(tp, vec2i(0), d - vec2i(1)), 0).r; }
  if (level == 1) { let d = vec2i(textureDimensions(hiz1)); return textureLoad(hiz1, clamp(tp, vec2i(0), d - vec2i(1)), 0).r; }
  if (level == 2) { let d = vec2i(textureDimensions(hiz2)); return textureLoad(hiz2, clamp(tp, vec2i(0), d - vec2i(1)), 0).r; }
  if (level == 3) { let d = vec2i(textureDimensions(hiz3)); return textureLoad(hiz3, clamp(tp, vec2i(0), d - vec2i(1)), 0).r; }
  let d = vec2i(textureDimensions(hiz4));
  return textureLoad(hiz4, clamp(tp, vec2i(0), d - vec2i(1)), 0).r;
}

@compute @workgroup_size(64)
fn cs_main(@builtin(global_invocation_id) gid: vec3u) {
  let slot = gid.x;
  let count = u32(max(frame.debugParams.y, 0.0));
  if (slot >= count) { return; }
  let info = drawInfo[slot];
  let center = info.xyz;
  let radius = info.w;
  let clip = frame.viewProj * vec4f(center, 1.0);
  if (clip.w <= max(0.05, radius * 0.05)) { return; }
  let ndc = clip.xyz / clip.w;
  let sw = frame.screenParams.x;
  let sh = frame.screenParams.y;
  let pxf = vec2f(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5) * frame.screenParams.xy;
  let rPx = radius * abs(frame.proj[0][0]) * 0.5 * sw / clip.w;
  // spheres touching the screen border are skipped (conservative: depth outside the view is unknown)
  if (pxf.x - rPx < 2.0 || pxf.x + rPx > sw - 2.0 || pxf.y - rPx < 2.0 || pxf.y + rPx > sh - 2.0) { return; }
  // NDC depth of the sphere point nearest to the camera
  let dirToCam = normalize(frame.cameraPos.xyz - center);
  let nearPoint = center + dirToCam * radius;
  let nclip = frame.viewProj * vec4f(nearPoint, 1.0);
  if (nclip.w <= 1e-4) { return; }
  let zNdc = nclip.z / nclip.w;
  if (zNdc <= 0.0) { return; }
  let nearP = frame.cameraFwd.w;
  let farP = frame.cameraRight.w;
  let zNear = (nearP / max(1.0 - zNdc * (farP - nearP) / farP, 1e-5)) / farP;
  let diam = max(rPx * 2.0, 2.0);
  // HiZ level i texel covers 2^(i+1) screen pixels: pick the coarsest level whose texels still resolve the sphere
  var lvl = 0;
  if (diam > 16.0) { lvl = 4; } else if (diam > 8.0) { lvl = 3; } else if (diam > 4.0) { lvl = 2; } else if (diam > 2.0) { lvl = 1; }
  let cell = f32(1u << (u32(lvl) + 1u));
  let off = max(diam * 0.35, cell * 0.5);
  var maxZ = hizMax(lvl, vec2i(pxf / cell));
  maxZ = max(maxZ, hizMax(lvl, vec2i((pxf + vec2f(-off, -off)) / cell)));
  maxZ = max(maxZ, hizMax(lvl, vec2i((pxf + vec2f(off, -off)) / cell)));
  maxZ = max(maxZ, hizMax(lvl, vec2i((pxf + vec2f(-off, off)) / cell)));
  maxZ = max(maxZ, hizMax(lvl, vec2i((pxf + vec2f(off, off)) / cell)));
  if (zNear > maxZ + 0.0004) {
    args[slot * 5u + 1u] = 0u;
    atomicAdd(&counter[0], 1u);
  }
}
