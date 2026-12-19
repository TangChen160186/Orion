// Screen-space reflections: depth-reconstructed normals + view-space reflection ray marched in screen space.
// Reads the opaque HDR color + scene depth and outputs HDR + reflection (no G-buffer roughness mask; Fresnel weighted).
#include "Common.wgsl"

@group(0) @binding(0) var<uniform> frame: FrameUniforms;
@group(0) @binding(1) var colorTex: texture_2d<f32>;
@group(0) @binding(2) var depthTex: texture_depth_2d;
@group(0) @binding(3) var samp: sampler;
@group(0) @binding(4) var<uniform> params: vec4f; // intensity, maxDistance, steps, thickness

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

fn worldAt(uv: vec2f, d: f32) -> vec3f {
  let w = frame.invViewProj * vec4f(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, d, 1.0);
  return w.xyz / w.w;
}

// linear view-space depth (positive distance in front of the camera) from NDC depth
fn linearDepth(ndc: f32) -> f32 {
  let near = frame.cameraFwd.w;
  let far = frame.cameraRight.w;
  return near / max(1.0 - ndc * (far - near) / far, 1e-5);
}

fn screenOf(wp: vec3f) -> vec3f {
  let clip = frame.viewProj * vec4f(wp, 1.0);
  let invW = 1.0 / max(abs(clip.w), 1e-5) * sign(clip.w);
  return vec3f(clip.x * invW * 0.5 + 0.5, 0.5 - clip.y * invW * 0.5, clip.z * invW);
}

@fragment fn fs_main(i: VSOut) -> @location(0) vec4f {
  let scene = textureSampleLevel(colorTex, samp, i.uv, 0.0);
  let d0 = textureSampleLevel(depthTex, samp, i.uv, 0.0);
  if (d0 >= 0.99999) { return scene; }
  let dims = vec2f(textureDimensions(colorTex));
  let px = vec2i(i.pos.xy);
  let p0 = worldAt(i.uv, d0);
  let pR = worldAt(i.uv + vec2f(1.0, 0.0) / dims, loadDepth(px + vec2i(1, 0)));
  let pU = worldAt(i.uv + vec2f(0.0, -1.0) / dims, loadDepth(px + vec2i(0, 1)));
  var N = normalize(cross(pR - p0, pU - p0) + vec3f(1e-7));
  let V = normalize(frame.cameraPos.xyz - p0);
  if (dot(N, V) < 0.0) { N = -N; }
  let NdotV = max(dot(N, V), 0.0);
  let fresnel = 0.04 + 0.50 * pow(1.0 - NdotV, 5.0);
  let R = normalize(reflect(-V, N));
  if (dot(R, N) <= 0.01) { return scene; }

  let stepCount = i32(clamp(params.z, 4.0, 64.0));
  let maxDist = max(params.y, 0.5);
  let thickness = max(params.w, 0.02);
  var t = 0.18;
  var hitUv = vec2f(-1.0);
  var hitDist = 0.0;
  var prevT = 0.0;
  let origin = p0 + N * 0.02;
  for (var s = 0; s < stepCount; s = s + 1) {
    let wp = origin + R * t;
    let sp = screenOf(wp);
    if (sp.x < 0.002 || sp.x > 0.998 || sp.y < 0.002 || sp.y > 0.998 || sp.z > 1.0 || sp.z < 0.0) { break; }
    let sd = loadDepth(vec2i(sp.xy * dims));
    let sceneZ = linearDepth(sd);
    let rayZ = -(frame.view * vec4f(wp, 1.0)).z;
    if (sd < 0.99999 && rayZ > sceneZ && rayZ - sceneZ < thickness + t * 0.04) {
      // binary refine between the previous and current step
      var lo = prevT;
      var hi = t;
      for (var k = 0; k < 4; k = k + 1) {
        let mid = (lo + hi) * 0.5;
        let mw = origin + R * mid;
        let mp = screenOf(mw);
        let md = loadDepth(vec2i(mp.xy * dims));
        let mz = -(frame.view * vec4f(mw, 1.0)).z;
        if (md < 0.99999 && mz > linearDepth(md)) { hi = mid; } else { lo = mid; }
      }
      let fw = origin + R * hi;
      let fp = screenOf(fw);
      hitUv = fp.xy;
      hitDist = hi;
      break;
    }
    prevT = t;
    t += max(0.15, t * 0.18);
    if (t > maxDist) { break; }
  }
  if (hitUv.x < 0.0) { return scene; }
  // fade reflections near screen edges and at long ray distances
  let edge = smoothstep(0.0, 0.08, hitUv.x) * smoothstep(1.0, 0.92, hitUv.x) * smoothstep(0.0, 0.08, hitUv.y) * smoothstep(1.0, 0.92, hitUv.y);
  let distFade = clamp(1.0 - hitDist / maxDist, 0.0, 1.0);
  let refl = textureSampleLevel(colorTex, samp, hitUv, 0.0).rgb;
  let k = fresnel * edge * distFade * distFade * params.x;
  return vec4f(scene.rgb + refl * k, scene.a);
}
