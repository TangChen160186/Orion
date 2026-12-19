// Orion UI shader: SDF rounded rectangles, borders, soft shadows, glyphs, textured quads, AA lines.
@group(0) @binding(0) var<uniform> ui: vec4f; // screenW, screenH, time, dpi
@group(0) @binding(1) var tex: texture_2d<f32>;
@group(0) @binding(2) var samp: sampler;

struct VSIn {
  @location(0) pos: vec2f,
  @location(1) uv: vec2f,
  @location(2) color: vec4f,
  @location(3) shape: vec4f,
  @location(4) extra: vec4f,
};

struct VSOut {
  @builtin(position) pos: vec4f,
  @location(0) uv: vec2f,
  @location(1) color: vec4f,
  @location(2) shape: vec4f,
  @location(3) extra: vec4f,
};

@vertex fn vs_main(v: VSIn) -> VSOut {
  var o: VSOut;
  o.pos = vec4f(v.pos.x / ui.x * 2.0 - 1.0, 1.0 - v.pos.y / ui.y * 2.0, 0.0, 1.0);
  o.uv = v.uv;
  o.color = v.color;
  o.shape = v.shape;
  o.extra = v.extra;
  return o;
}

fn srgbToLinear(c: vec3f) -> vec3f {
  return select(c / 12.92, pow((c + 0.055) / 1.055, vec3f(2.4)), c > vec3f(0.04045));
}

fn sdRoundBox(p: vec2f, b: vec2f, r: f32) -> f32 {
  let q = abs(p) - b + vec2f(r);
  return min(max(q.x, q.y), 0.0) + length(max(q, vec2f(0.0))) - r;
}

@fragment fn fs_main(i: VSOut) -> @location(0) vec4f {
  let mode = i32(i.extra.w + 0.5);
  let col = vec4f(srgbToLinear(i.color.rgb), i.color.a);
  var outCol = col;
  if (mode == 0) {
    let d = sdRoundBox(i.pos.xy - i.shape.xy, i.shape.zw, i.extra.x);
    outCol = vec4f(col.rgb, clamp(0.5 - d, 0.0, 1.0) * col.a);
  } else if (mode == 1) {
    let mask = textureSample(tex, samp, i.uv).r;
    outCol = vec4f(col.rgb, mask * col.a);
  } else if (mode == 2) {
    let t = textureSample(tex, samp, i.uv);
    outCol = vec4f(t.rgb * col.rgb, t.a * col.a);
  } else if (mode == 3) {
    let t = textureSample(tex, samp, i.uv);
    let d = sdRoundBox(i.pos.xy - i.shape.xy, i.shape.zw, i.extra.x);
    outCol = vec4f(t.rgb * col.rgb, t.a * col.a * clamp(0.5 - d, 0.0, 1.0));
  } else if (mode == 4) {
    let d = sdRoundBox(i.pos.xy - i.shape.xy, i.shape.zw, i.extra.x);
    let t = i.extra.y;
    let ring = abs(d + t * 0.5) - t * 0.5;
    outCol = vec4f(col.rgb, clamp(0.5 - ring, 0.0, 1.0) * col.a);
  } else if (mode == 5) {
    let d = sdRoundBox(i.pos.xy - i.shape.xy, i.shape.zw, i.extra.x);
    let blur = max(i.extra.y, 0.001);
    var a = 1.0 - smoothstep(-blur, blur, d);
    a = a * a * col.a;
    outCol = vec4f(col.rgb, a);
  } else if (mode == 6) {
    outCol = col;
  } else if (mode == 7) {
    let a = i.shape.xy;
    let b = i.shape.zw;
    let pa = i.pos.xy - a;
    let ba = b - a;
    let h = clamp(dot(pa, ba) / max(dot(ba, ba), 1e-4), 0.0, 1.0);
    let d = length(pa - ba * h) - i.extra.x * 0.5;
    outCol = vec4f(col.rgb, clamp(0.5 - d, 0.0, 1.0) * col.a);
  }
  return outCol;
}
