// Ground-truth-style horizon ambient occlusion (GTAO-like): 4 screen-space slices, 6 steps per side, horizon cosine integration.
#include "Common.wgsl"

@group(0) @binding(0) var<uniform> frame: FrameUniforms;
@group(0) @binding(1) var depthTex: texture_depth_2d;
@group(0) @binding(2) var<uniform> params: vec4f; // radius, intensity, bias, unused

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

fn loadDepth(px: vec2i) -> f32 {
  let dims = vec2i(textureDimensions(depthTex));
  return textureLoad(depthTex, clamp(px, vec2i(0), dims - vec2i(1)), 0);
}

fn viewPosAt(px: vec2f) -> vec3f {
  let dims = vec2f(textureDimensions(depthTex));
  let uv = px / dims;
  let d = loadDepth(vec2i(px));
  let ndc = vec3f(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, d);
  let w = frame.invViewProj * vec4f(ndc, 1.0);
  return (frame.view * vec4f(w.xyz / w.w, 1.0)).xyz;
}

@fragment fn fs_main(i: VSOut) -> @location(0) vec4f {
  let dims = vec2f(textureDimensions(depthTex));
  let px = i.pos.xy;
  if (loadDepth(vec2i(px)) >= 0.99999) { return vec4f(1.0, 0.0, 0.0, 1.0); }

  let p = viewPosAt(px);
  let pR = viewPosAt(px + vec2f(1.0, 0.0));
  let pU = viewPosAt(px + vec2f(0.0, -1.0));
  var N = normalize(cross(pR - p, pU - p) + vec3f(1e-7));
  let viewDir = normalize(-p);
  if (dot(N, viewDir) < 0.0) { N = -N; }
  let NdotV = clamp(dot(N, viewDir), 0.0, 1.0);

  let radius = params.x;
  let bias = params.z;
  let pxRadius = clamp(radius * frame.proj[1][1] * 0.5 * dims.y / max(-p.z, 0.01), 2.0, 64.0);
  // slice tangent frame around the view-space normal
  var T = cross(N, viewDir);
  if (dot(T, T) < 1e-5) { T = vec3f(1.0, 0.0, 0.0); }
  T = normalize(T);
  let B = cross(N, T);
  let rnd = hash12(px) * 6.2831853;
  let cs = cos(rnd);
  let sn = sin(rnd);
  let T0 = T * cs + B * sn;
  let B0 = cross(N, T0);
  let origin = p + N * bias;

  var occlusion = 0.0;
  let steps = 6;
  for (var s = 0; s < 4; s = s + 1) {
    let ang = f32(s) * 0.785398 + 0.392699; // 45 degree slices
    let dir = normalize(T0 * cos(ang) + B0 * sin(ang));
    // project the view-space slice direction to screen space
    let clipDir = frame.proj * vec4f(dir, 0.0);
    let sdirRaw = vec2f(clipDir.x, -clipDir.y);
    if (dot(sdirRaw, sdirRaw) < 1e-8) { continue; }
    let sdir = normalize(sdirRaw);
    var hPos = 0.0;
    var hNeg = 0.0;
    for (var k = 1; k <= steps; k = k + 1) {
      let frac = f32(k) / f32(steps);
      let off = sdir * pxRadius * frac;
      for (var side = 0; side < 2; side = side + 1) {
        let sp = px + select(off, -off, side > 0);
        let d = loadDepth(vec2i(sp));
        if (d >= 0.99999) { continue; }
        let sv = viewPosAt(sp);
        let delta = sv - origin;
        let len = length(delta);
        if (len < 1e-4 || len > radius * 2.5) { continue; }
        let v = delta / len;
        if (dot(v, N) <= 0.0) { continue; }
        let horiz = abs(dot(v, dir));
        let elev = atan2(dot(v, N), max(horiz, 1e-4));
        if (side == 0) { hPos = max(hPos, elev); } else { hNeg = max(hNeg, elev); }
      }
    }
    occlusion += (1.0 - cos(clamp(hPos, 0.0, 1.5707963))) + (1.0 - cos(clamp(hNeg, 0.0, 1.5707963)));
  }
  let occ = occlusion / 8.0;
  let ao = clamp(1.0 - occ * params.y * (0.55 + 0.45 * NdotV), 0.0, 1.0);
  return vec4f(ao, 0.0, 0.0, 1.0);
}
