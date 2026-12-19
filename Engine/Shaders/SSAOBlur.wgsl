// 3x3 gaussian blur for SSAO
@group(0) @binding(0) var<uniform> params: vec4f; // texelX, texelY, 0, 0
@group(0) @binding(1) var src: texture_2d<f32>;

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
  let dims = vec2i(textureDimensions(src));
  let c = vec2i(i.pos.xy);
  var sum = 0.0;
  var wts = array<f32, 5>(1.0, 4.0, 6.0, 4.0, 1.0);
  for (var y = -2; y <= 2; y = y + 1) {
    for (var x = -2; x <= 2; x = x + 1) {
      let w = wts[x + 2] * wts[y + 2];
      let px = clamp(c + vec2i(x, y), vec2i(0), dims - vec2i(1));
      sum += textureLoad(src, px, 0).r * w;
    }
  }
  return vec4f(sum / 256.0, 0.0, 0.0, 1.0);
}
