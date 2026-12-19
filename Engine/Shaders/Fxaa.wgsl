// FXAA (Lottes, condensed)
@group(0) @binding(0) var<uniform> params: vec4f; // texelX, texelY, 0, 0
@group(0) @binding(1) var src: texture_2d<f32>;
@group(0) @binding(2) var samp: sampler;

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

fn luma(c: vec3f) -> f32 {
  return dot(c, vec3f(0.299, 0.587, 0.114));
}

@fragment fn fs_main(i: VSOut) -> @location(0) vec4f {
  let uv = i.uv;
  let rcp = params.xy;
  let rgbM = textureSample(src, samp, uv).rgb;
  let lumaM = luma(rgbM);
  let lumaNW = luma(textureSample(src, samp, uv + vec2f(-1.0, -1.0) * rcp).rgb);
  let lumaNE = luma(textureSample(src, samp, uv + vec2f(1.0, -1.0) * rcp).rgb);
  let lumaSW = luma(textureSample(src, samp, uv + vec2f(-1.0, 1.0) * rcp).rgb);
  let lumaSE = luma(textureSample(src, samp, uv + vec2f(1.0, 1.0) * rcp).rgb);
  let lumaMin = min(lumaM, min(min(lumaNW, lumaNE), min(lumaSW, lumaSE)));
  let lumaMax = max(lumaM, max(max(lumaNW, lumaNE), max(lumaSW, lumaSE)));
  var dir = vec2f(
    -((lumaNW + lumaNE) - (lumaSW + lumaSE)),
    ((lumaNW + lumaSW) - (lumaNE + lumaSE)));
  let dirReduce = max((lumaNW + lumaNE + lumaSW + lumaSE) * 0.03125, 0.0078125);
  let rcpDirMin = 1.0 / (min(abs(dir.x), abs(dir.y)) + dirReduce);
  dir = clamp(dir * rcpDirMin, vec2f(-8.0), vec2f(8.0)) * rcp;
  let rgbA = 0.5 * (
    textureSample(src, samp, uv + dir * (1.0 / 3.0 - 0.5)).rgb +
    textureSample(src, samp, uv + dir * (2.0 / 3.0 - 0.5)).rgb);
  let rgbB = rgbA * 0.5 + 0.25 * (
    textureSample(src, samp, uv + dir * -0.5).rgb +
    textureSample(src, samp, uv + dir * 0.5).rgb);
  let lumaB = luma(rgbB);
  if (lumaB < lumaMin || lumaB > lumaMax) {
    return vec4f(rgbA, 1.0);
  }
  return vec4f(rgbB, 1.0);
}
