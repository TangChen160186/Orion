// Multiplies the HDR scene color by the blurred SSAO buffer.
@group(0) @binding(0) var hdrSrc: texture_2d<f32>;
@group(0) @binding(1) var aoSrc: texture_2d<f32>;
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

@fragment fn fs_main(i: VSOut) -> @location(0) vec4f {
  let c = textureSampleLevel(hdrSrc, samp, i.uv, 0.0);
  let ao = textureSampleLevel(aoSrc, samp, i.uv, 0.0).r;
  return vec4f(c.rgb * ao, c.a);
}
