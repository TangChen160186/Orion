// Editor scene-view infinite grid on the XZ plane (depth-tested against the depth prepass)
#include "Common.wgsl"

@group(0) @binding(0) var<uniform> frame: FrameUniforms;

struct VSOut {
  @builtin(position) pos: vec4f,
  @location(0) ndc: vec2f,
};

@vertex fn vs_main(@builtin(vertex_index) vi: u32) -> VSOut {
  var o: VSOut;
  let x = f32((vi << 1u) & 2u) * 2.0 - 1.0;
  let y = f32(vi & 2u) * 2.0 - 1.0;
  o.pos = vec4f(x, y, 1.0, 1.0);
  o.ndc = vec2f(x, y);
  return o;
}

fn unproject(ndc: vec2f, z: f32) -> vec3f {
  let w = frame.invViewProj * vec4f(ndc, z, 1.0);
  return w.xyz / w.w;
}

@fragment fn fs_main(i: VSOut) -> @location(0) vec4f {
  let nearW = unproject(i.ndc, 0.0);
  let farW = unproject(i.ndc, 1.0);
  let dir = farW - nearW;
  if (abs(dir.y) < 1e-6) { discard; }
  let t = -nearW.y / dir.y;
  if (t < 0.0 || t > 1.0) { discard; }
  let P = nearW + dir * t;
  let coord = P.xz;
  let dudv = max(fwidth(coord), vec2f(1e-5));
  let grid = abs(fract(coord - 0.5) - 0.5) / dudv;
  let line = 1.0 - min(min(grid.x, grid.y), 1.0);
  let dist = length(P - frame.cameraPos.xyz);
  let fade = clamp(1.0 - dist / 70.0, 0.0, 1.0);
  let l = line * fade * 0.55;
  if (l < 0.004) { discard; }
  let major = abs(fract(coord / 10.0 - 0.5) - 0.5) / (dudv / 10.0);
  let majorLine = 1.0 - min(min(major.x, major.y), 1.0);
  let col = mix(vec3f(0.36, 0.39, 0.43), vec3f(0.52, 0.56, 0.62), majorLine);
  return vec4f(col * l, l);
}
