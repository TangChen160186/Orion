// Skybox: HDRI environment background when an .hdr environment is bound, else the procedural sky gradient
#include "Common.wgsl"

@group(0) @binding(0) var<uniform> frame: FrameUniforms;
@group(0) @binding(1) var envTex: texture_2d<f32>;
@group(0) @binding(2) var envSampler: sampler;
#include "Ibl.wgsl"

struct VSOut {
  @builtin(position) pos: vec4f,
  @location(0) ray: vec3f,
};

@vertex fn vs_main(@builtin(vertex_index) vi: u32) -> VSOut {
  var o: VSOut;
  let x = f32((vi << 1u) & 2u) * 2.0 - 1.0;
  let y = f32(vi & 2u) * 2.0 - 1.0;
  o.pos = vec4f(x, y, 1.0, 1.0);
  let w = frame.invViewProj * vec4f(x, y, 1.0, 1.0);
  o.ray = w.xyz / w.w - frame.cameraPos.xyz;
  return o;
}

@fragment fn fs_main(i: VSOut) -> @location(0) vec4f {
  let dir = normalize(i.ray);
  if (frame.envParams.z > 0.5) {
    return vec4f(envSampleLod(dir, 0.0) * frame.envParams.x, 1.0);
  }
  return vec4f(skyColor(dir, frame.sunDir, frame.sunColor), 1.0);
}
