// Orion Engine - Shader Graph generated procedural sky shader (shaderType: sky)
// Bind groups: 0 = frame UBO, 1 = environment texture, 2 = environment sampler (same layout as the built-in Skybox pass).
#include "Common.wgsl"

@group(0) @binding(0) var<uniform> frame: FrameUniforms;
@group(0) @binding(1) var envTex: texture_2d<f32>;
@group(0) @binding(2) var envSampler: sampler;
#include "Ibl.wgsl"

//@@GRAPH_CONSTS@@
//@@FUNCTIONS@@

fn graph_time() -> f32 { return frame.misc.x; }

fn eval_sky(skyDir: vec3f) -> vec3f {
  //@@GRAPH_CODE@@
  return skyOut;
}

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
  return vec4f(eval_sky(dir), 1.0);
}

// Equirectangular capture entry point: renders the sky graph into a 2:1 environment map (used to build SH9 + reflection mips).
struct CapOut {
  @builtin(position) pos: vec4f,
  @location(0) uv: vec2f,
};

@vertex fn vs_capture(@builtin(vertex_index) vi: u32) -> CapOut {
  var o: CapOut;
  let x = f32((vi << 1u) & 2u) * 2.0 - 1.0;
  let y = f32(vi & 2u) * 2.0 - 1.0;
  o.pos = vec4f(x, y, 0.0, 1.0);
  o.uv = vec2f(x * 0.5 + 0.5, 0.5 - y * 0.5);
  return o;
}

@fragment fn fs_capture(i: CapOut) -> @location(0) vec4f {
  let az = (i.uv.x - 0.5) * 6.28318530718;
  let theta = i.uv.y * 3.14159265359;
  let s = sin(theta);
  let dir = vec3f(s * sin(az), cos(theta), -s * cos(az));
  return vec4f(eval_sky(normalize(dir)), 1.0);
}
