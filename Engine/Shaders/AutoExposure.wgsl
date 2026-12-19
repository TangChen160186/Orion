// Histogram-based automatic exposure: cs_hist builds a 64-bin log-luminance histogram per workgroup tile (32x18 tiles of
// 16x16 samples). Each workgroup writes its 64 bins into the partial buffer; AutoExposureAdapt reduces them.
struct ExpParams {
  screen: vec4f, // width, height, 1/width, 1/height
  params: vec4f, // key, minExposure, maxExposure, adaptSpeed
  timing: vec4f, // dt, reset flag, unused, unused
};

@group(0) @binding(0) var<uniform> ep: ExpParams;
@group(0) @binding(1) var hdrTex: texture_2d<f32>;
@group(0) @binding(2) var<storage, read_write> partial: array<u32>;
var<workgroup> lhist: array<atomic<u32>, 64>;

@compute @workgroup_size(16, 16)
fn cs_hist(@builtin(global_invocation_id) gid: vec3u, @builtin(local_invocation_id) lid: vec3u) {
  if (lid.x == 0u && lid.y == 0u) {
    for (var k = 0u; k < 64u; k = k + 1u) { atomicStore(&lhist[k], 0u); }
  }
  workgroupBarrier();
  // gid.xy spans 512x288 samples; each 16x16 workgroup = one histogram tile
  let tile = gid.xy / 16u;
  let dims = vec2f(textureDimensions(hdrTex));
  let uv = (vec2f(gid.xy) + vec2f(0.5)) / vec2f(512.0, 288.0);
  let px = clamp(vec2i(uv * dims), vec2i(0), vec2i(dims) - vec2i(1));
  let c = textureLoad(hdrTex, px, 0).rgb;
  let lum = max(dot(c, vec3f(0.2126, 0.7152, 0.0722)), 1e-5);
  let logLum = clamp((log2(lum) + 12.0) / 20.0, 0.0, 1.0);
  let bin = min(u32(logLum * 63.999), 63u);
  atomicAdd(&lhist[bin], 1u);
  workgroupBarrier();
  if (lid.x == 0u && lid.y == 0u) {
    let base = (tile.y * 32u + tile.x) * 64u;
    for (var k = 0u; k < 64u; k = k + 1u) { partial[base + k] = atomicLoad(&lhist[k]); }
  }
}
