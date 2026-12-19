// Hi-Z depth pyramid base level: downsamples the scene depth buffer (full res) into a half-res max-depth texture.
// Depth is linearized to view-space distance / far plane so the pyramid keeps precision at mid/far distances.
#include "Common.wgsl"

@group(0) @binding(0) var<uniform> frame: FrameUniforms;
@group(0) @binding(1) var depthTex: texture_depth_2d;
@group(0) @binding(2) var dstTex: texture_storage_2d<rgba16float, write>;

fn linearize(ndc: f32) -> f32 {
  let near = frame.cameraFwd.w;
  let far = frame.cameraRight.w;
  return (near / max(1.0 - ndc * (far - near) / far, 1e-5)) / far;
}

@compute @workgroup_size(8, 8)
fn cs_depth(@builtin(global_invocation_id) gid: vec3u) {
  let dims = vec2i(textureDimensions(dstTex));
  let p = vec2i(gid.xy);
  if (p.x >= dims.x || p.y >= dims.y) { return; }
  let sd = vec2i(textureDimensions(depthTex));
  let base = p * 2;
  var m = 0.0;
  for (var y = 0; y < 2; y = y + 1) {
    for (var x = 0; x < 2; x = x + 1) {
      let q = clamp(base + vec2i(x, y), vec2i(0), sd - vec2i(1));
      m = max(m, linearize(textureLoad(depthTex, q, 0)));
    }
  }
  textureStore(dstTex, p, vec4f(m, 0.0, 0.0, 1.0));
}
