// Silhouette selection outline: dilates the selection mask (two rings: crisp stroke + soft outer halo)
// and blends a vivid orange rim over the FXAA image. Rendered into a separate persistent texture.
@group(0) @binding(0) var<uniform> P: vec4f; // texelX, texelY, thickness px, unused
@group(0) @binding(1) var sceneTex: texture_2d<f32>;
@group(0) @binding(2) var maskTex: texture_2d<f32>;
@group(0) @binding(3) var samp: sampler;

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

fn M(uv: vec2f) -> f32 { return textureSampleLevel(maskTex, samp, uv, 0.0).r; }

@fragment fn fs_main(i: VSOut) -> @location(0) vec4f {
  let base = textureSampleLevel(sceneTex, samp, i.uv, 0.0);
  let t = P.xy;
  let c = M(i.uv);
  let r1 = P.z;
  let r2 = P.z * 2.35;
  var inner = 0.0;
  inner = max(inner, M(i.uv + t * vec2f( r1, 0.0)));
  inner = max(inner, M(i.uv + t * vec2f(-r1, 0.0)));
  inner = max(inner, M(i.uv + t * vec2f( 0.0,  r1)));
  inner = max(inner, M(i.uv + t * vec2f( 0.0, -r1)));
  inner = max(inner, M(i.uv + t * vec2f( r1,  r1) * 0.7071));
  inner = max(inner, M(i.uv + t * vec2f(-r1,  r1) * 0.7071));
  inner = max(inner, M(i.uv + t * vec2f( r1, -r1) * 0.7071));
  inner = max(inner, M(i.uv + t * vec2f(-r1, -r1) * 0.7071));
  var outer = 0.0;
  outer = max(outer, M(i.uv + t * vec2f( r2, 0.0)));
  outer = max(outer, M(i.uv + t * vec2f(-r2, 0.0)));
  outer = max(outer, M(i.uv + t * vec2f( 0.0,  r2)));
  outer = max(outer, M(i.uv + t * vec2f( 0.0, -r2)));
  outer = max(outer, M(i.uv + t * vec2f( r2,  r2) * 0.7071));
  outer = max(outer, M(i.uv + t * vec2f(-r2,  r2) * 0.7071));
  outer = max(outer, M(i.uv + t * vec2f( r2, -r2) * 0.7071));
  outer = max(outer, M(i.uv + t * vec2f(-r2, -r2) * 0.7071));
  let stroke = clamp((inner - c) * 1.35, 0.0, 1.0);
  let halo = clamp(outer - c, 0.0, 1.0) * 0.45;
  let a = clamp(max(stroke, halo), 0.0, 1.0);
  let oc = vec3f(1.0, 0.36, 0.055); // linear orange (#FF9A2E-ish)
  return vec4f(mix(base.rgb, oc, a), base.a);
}
