// Bloom upsample (9-tap tent), rendered additively into the lower mip.
@group(0) @binding(0) var samp: sampler;
@group(0) @binding(1) var src: texture_2d<f32>;
@group(0) @binding(2) var<uniform> params: vec4f; // intensity, radius(texel scale), 0, 0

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

@fragment fn fs_up(i: VSOut) -> @location(0) vec4f {
  let texel = 1.0 / vec2f(textureDimensions(src)) * params.y;
  var c = textureSampleLevel(src, samp, i.uv, 0.0).rgb * 4.0;
  c += textureSampleLevel(src, samp, i.uv + texel * vec2f(-1.0, 0.0), 0.0).rgb * 2.0;
  c += textureSampleLevel(src, samp, i.uv + texel * vec2f(1.0, 0.0), 0.0).rgb * 2.0;
  c += textureSampleLevel(src, samp, i.uv + texel * vec2f(0.0, -1.0), 0.0).rgb * 2.0;
  c += textureSampleLevel(src, samp, i.uv + texel * vec2f(0.0, 1.0), 0.0).rgb * 2.0;
  c += textureSampleLevel(src, samp, i.uv + texel * vec2f(-1.0, -1.0), 0.0).rgb;
  c += textureSampleLevel(src, samp, i.uv + texel * vec2f(1.0, -1.0), 0.0).rgb;
  c += textureSampleLevel(src, samp, i.uv + texel * vec2f(-1.0, 1.0), 0.0).rgb;
  c += textureSampleLevel(src, samp, i.uv + texel * vec2f(1.0, 1.0), 0.0).rgb;
  return vec4f(c / 16.0 * params.x, 1.0);
}
