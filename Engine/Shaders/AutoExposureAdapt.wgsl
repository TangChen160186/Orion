// Second phase of histogram auto exposure: reduce all 32x18 tile histograms, derive the target exposure
// (key value / average luminance) and adapt the persistent state buffer with exponential smoothing.
struct ExpParams {
  screen: vec4f, // width, height, 1/width, 1/height
  params: vec4f, // key, minExposure, maxExposure, adaptSpeed
  timing: vec4f, // dt, reset flag, unused, unused
};

@group(0) @binding(0) var<uniform> ep: ExpParams;
@group(0) @binding(1) var<storage, read> partial: array<u32>;
@group(0) @binding(2) var<storage, read_write> state: array<vec4f>;
var<workgroup> totals: array<u32, 64>;

@compute @workgroup_size(64)
fn cs_adapt(@builtin(local_invocation_index) lid: u32) {
  var acc = 0u;
  for (var t = 0u; t < 576u; t = t + 1u) { acc += partial[t * 64u + lid]; }
  totals[lid] = acc;
  workgroupBarrier();
  if (lid == 0u) {
    var weightSum = 0.0;
    var logSum = 0.0;
    for (var k = 0u; k < 64u; k = k + 1u) {
      let n = f32(totals[k]);
      if (n > 0.0 && k > 0u) {
        let logLum = (f32(k) + 0.5) / 64.0 * 20.0 - 12.0;
        weightSum += n;
        logSum += n * logLum;
      }
    }
    var avgLum = 1.0;
    if (weightSum > 0.0) { avgLum = exp2(logSum / weightSum); }
    let expTarget = clamp(ep.params.x / max(avgLum, 1e-4), ep.params.y, ep.params.z);
    let prev = state[0];
    var adapted = expTarget;
    if (prev.w > 0.5 && ep.timing.y < 0.5) {
      let a = 1.0 - exp(-max(ep.params.w, 0.01) * max(ep.timing.x, 0.0));
      adapted = mix(prev.x, expTarget, clamp(a, 0.0, 1.0));
    }
    state[0] = vec4f(adapted, avgLum, ep.timing.x, 1.0);
  }
}
