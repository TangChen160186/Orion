// Orion Engine - Shader Graph generated full-screen post-process shader (shaderType: post)
// Runs on the HDR scene color before bloom / tonemapping. Bind groups: 0 = frame UBO, 1 = scene HDR color, 2 = depth, 3 = sampler.
#include "Common.wgsl"

@group(0) @binding(0) var<uniform> frame: FrameUniforms;
@group(0) @binding(1) var srcTex: texture_2d<f32>;
@group(0) @binding(2) var depthTex: texture_depth_2d;
@group(0) @binding(3) var samp: sampler;

//@@GRAPH_CONSTS@@
//@@FUNCTIONS@@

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

fn graph_time() -> f32 { return frame.misc.x; }

fn eval_post(uv: vec2f, sceneCol: vec3f, sceneDepth: f32) -> vec3f {
  //@@GRAPH_CODE@@
  return postOut;
}

@fragment fn fs_main(i: VSOut) -> @location(0) vec4f {
  let src = textureSampleLevel(srcTex, samp, i.uv, 0.0);
  let dims = vec2i(textureDimensions(depthTex));
  let px = clamp(vec2i(i.pos.xy), vec2i(0), dims - vec2i(1));
  let ndc = textureLoad(depthTex, px, 0);
  let near = frame.cameraFwd.w;
  let far = frame.cameraRight.w;
  var sceneDepth = far;
  if (ndc < 0.99999) { sceneDepth = near / max(1.0 - ndc * (far - near) / far, 1e-5); }
  let c = eval_post(i.uv, src.rgb, sceneDepth);
  return vec4f(c, src.a);
}
