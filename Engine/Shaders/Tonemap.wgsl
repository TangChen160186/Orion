// Tonemapping (ACES / Khronos PBR Neutral / Reinhard) + bloom composite + grading + 3D LUT (.cube strip) + auto exposure,
// outputs sRGB-encoded LDR via the sRGB render target.
#include "Common.wgsl"

@group(0) @binding(0) var<uniform> params: array<vec4f, 3>;
@group(0) @binding(1) var hdrTex: texture_2d<f32>;
@group(0) @binding(2) var bloomTex: texture_2d<f32>;
@group(0) @binding(3) var samp: sampler;
@group(0) @binding(4) var lutTex: texture_2d<f32>;
@group(0) @binding(5) var<storage, read> expState: array<vec4f>;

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

// Khronos PBR Neutral tone mapper: keeps hue / saturation of bright colours while softly compressing highlights.
fn neutralFilm(color: vec3f) -> vec3f {
  let startCompression = 0.8 - 0.04;
  let desaturation = 0.15;
  let x = min(color.r, min(color.g, color.b));
  let offset = select(0.04, x - 6.25 * x * x, x < 0.08);
  var c = max(color - vec3f(offset), vec3f(0.0));
  let peak = max(c.r, max(c.g, c.b));
  if (peak < startCompression) { return c; }
  let d = 1.0 - startCompression;
  let newPeak = 1.0 - d * d / (peak + d - startCompression);
  c *= newPeak / peak;
  let g = 1.0 - 1.0 / (desaturation * (peak - newPeak) + 1.0);
  return mix(c, vec3f(newPeak), g);
}

fn reinhardFilm(color: vec3f) -> vec3f {
  return color / (vec3f(1.0) + color);
}

// 2D strip LUT: width = N*N (r + g*N), height = N (b); data is display-referred (sRGB-ish)
fn lutTexel(x: i32, y: i32, z: i32, n: i32) -> vec3f {
  return textureLoad(lutTex, vec2i(x + y * n, z), 0).rgb;
}

fn lutSample(srgb: vec3f, size: f32) -> vec3f {
  let n = i32(round(size));
  let last = f32(n - 1);
  let c = clamp(srgb, vec3f(0.0), vec3f(1.0)) * last;
  let i0 = vec2i(i32(floor(c.x)), i32(floor(c.y)));
  let i1 = min(i0 + vec2i(1), vec2i(n - 1));
  let z0 = i32(floor(c.z));
  let z1 = min(z0 + 1, n - 1);
  let f = fract(c);
  let t00 = mix(lutTexel(i0.x, i0.y, z0, n), lutTexel(i1.x, i0.y, z0, n), f.x);
  let t10 = mix(lutTexel(i0.x, i1.y, z0, n), lutTexel(i1.x, i1.y, z0, n), f.x);
  let t01 = mix(lutTexel(i0.x, i0.y, z1, n), lutTexel(i1.x, i0.y, z1, n), f.x);
  let t11 = mix(lutTexel(i0.x, i1.y, z1, n), lutTexel(i1.x, i1.y, z1, n), f.x);
  return mix(mix(t00, t10, f.y), mix(t01, t11, f.y), f.z);
}

@fragment fn fs_main(i: VSOut) -> @location(0) vec4f {
  let p0 = params[0]; // exposure, bloomIntensity, contrast, saturation
  let p1 = params[1]; // vignette, temperature, tonemapMode (0 ACES, 1 Neutral, 2 Reinhard), unused
  let p2 = params[2]; // lutIntensity, autoExposure flag, lutSize, debugView
  var c = textureSampleLevel(hdrTex, samp, i.uv, 0.0).rgb;
  if (i32(round(p2.w)) > 0) {
    // Rendering Debugger views: material shaders wrote raw debug values, bypass exposure / grading
    return vec4f(clamp(c, vec3f(0.0), vec3f(1.0)), 1.0);
  }
  let bloom = textureSampleLevel(bloomTex, samp, i.uv, 0.0).rgb;
  c += bloom * p0.y;
  var exposure = p0.x;
  if (p2.y > 0.5) {
    let ae = expState[0].x;
    if (ae > 1e-5) { exposure *= ae; }
  }
  c *= exposure;
  // subtle white balance
  c *= vec3f(1.0 + p1.y * 0.12, 1.0, 1.0 - p1.y * 0.12);
  let mode = i32(round(p1.z));
  if (mode == 1) {
    c = neutralFilm(c);
  } else if (mode == 2) {
    c = reinhardFilm(c);
  } else {
    c = acesFilm(c * 1.05);
  }
  let lum = dot(c, vec3f(0.2126, 0.7152, 0.0722));
  c = mix(vec3f(lum), c, p0.w);
  c = (c - vec3f(0.5)) * p0.z + vec3f(0.5);
  c = clamp(c, vec3f(0.0), vec3f(1.0));
  if (p2.z > 1.5) {
    // LUT stores display-referred values: encode sRGB, look up, decode back to linear for the sRGB target
    let disp = pow(c, vec3f(1.0 / 2.2));
    let graded = lutSample(disp, p2.z);
    let decoded = pow(graded, vec3f(2.2));
    c = mix(c, decoded, clamp(p2.x, 0.0, 1.0));
  }
  let q = i.uv - vec2f(0.5);
  let vig = clamp(1.0 - dot(q, q) * p1.x, 0.0, 1.0);
  c *= vig;
  return vec4f(clamp(c, vec3f(0.0), vec3f(1.0)), 1.0);
}
