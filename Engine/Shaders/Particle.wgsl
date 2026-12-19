// Analytic GPU particles: every instance (instance_index) computes its own birth time, random launch direction, ballistic
// motion and camera-facing billboard in the vertex shader from a single emitter uniform block (no per-particle CPU work).
#include "Common.wgsl"

struct ParticleUniforms {
  origin: vec4f,      // xyz emitter world position, w unused
  gravity: vec4f,     // xyz gravity, w unused
  emit: vec4f,        // x duration, y emissionRate, z lifetime, w speed
  sizeParams: vec4f,  // x startSize, y endSize, z spread, w unused
  colorStart: vec4f,
  colorEnd: vec4f,
};

@group(0) @binding(0) var<uniform> frame: FrameUniforms;
@group(0) @binding(1) var<uniform> ps: ParticleUniforms;
@group(0) @binding(2) var spriteTex: texture_2d<f32>;
@group(0) @binding(3) var samp: sampler;

struct VSOut {
  @builtin(position) clipPos: vec4f,
  @location(0) uv: vec2f,
  @location(1) color: vec4f,
};

fn hash11(n: f32) -> f32 {
  return fract(sin(n * 127.1 + 311.7) * 43758.5453);
}

@vertex fn vs_main(@builtin(vertex_index) vid: u32, @builtin(instance_index) iid: u32) -> VSOut {
  var o: VSOut;
  let idx = f32(iid) + 0.37;
  let cycle = max(ps.emit.x, 0.01);
  let rate = max(ps.emit.y, 0.001);
  let lifetime = max(ps.emit.z, 0.01);
  let t = frame.misc.x - cycle * floor(frame.misc.x / cycle);
  let spawn = f32(iid) / rate;
  let age = t - spawn;
  let alive = age >= 0.0 && age <= lifetime;
  let agec = clamp(age, 0.0, lifetime);
  let r1 = hash11(idx * 1.13);
  let r2 = hash11(idx * 2.71 + 5.0);
  let r3 = hash11(idx * 4.19 + 9.0);
  let ang = r1 * 6.2831853;
  let elev = (r2 - 0.5) * ps.sizeParams.z * 3.14159;
  var dir = vec3f(cos(ang) * cos(elev), sin(elev) + 0.45, sin(ang) * cos(elev));
  dir = normalize(dir);
  let speed = ps.emit.w * (0.55 + 0.9 * r3);
  let pos = ps.origin.xyz + dir * speed * agec + 0.5 * ps.gravity.xyz * agec * agec;
  let lifeFrac = clamp(agec / lifetime, 0.0, 1.0);
  let size = mix(ps.sizeParams.x, ps.sizeParams.y, lifeFrac) * (1.0 - smoothstep(0.85, 1.0, lifeFrac));
  var col = mix(ps.colorStart, ps.colorEnd, lifeFrac);
  col.a *= 1.0 - smoothstep(0.72, 1.0, lifeFrac);
  let camRight = frame.cameraRight.xyz;
  let camUp = frame.cameraUp.xyz;
  var quad = array<vec2f, 6>(vec2f(-1.0, -1.0), vec2f(1.0, -1.0), vec2f(1.0, 1.0), vec2f(-1.0, -1.0), vec2f(1.0, 1.0), vec2f(-1.0, 1.0));
  let qc = quad[vid];
  let wp = pos + (camRight * qc.x + camUp * qc.y) * size;
  o.clipPos = frame.viewProj * vec4f(wp, 1.0);
  o.uv = qc * 0.5 + 0.5;
  o.color = col;
  if (!alive) {
    o.clipPos = vec4f(2.0, 2.0, 2.0, 1.0);
    o.color = vec4f(0.0);
  }
  return o;
}

@fragment fn fs_main(i: VSOut) -> @location(0) vec4f {
  let tex = textureSample(spriteTex, samp, i.uv);
  let d = length(i.uv - vec2f(0.5)) * 2.0;
  let disc = smoothstep(1.0, 0.35, d);
  let a = tex.a * disc * i.color.a;
  if (a <= 0.001) { discard; }
  return vec4f(i.color.rgb * tex.rgb * a, a);
}
