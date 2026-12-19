// Point light shadow sampling: each point light shadows are stored as a 3x2 atlas of linear distance maps
// (6 faces: +X -X +Y -Y +Z -Z rendered with 90 degree cameras; r = distance / range).
// Requires pointShadow0 / pointShadow1 (texture_2d<f32>) and pointShadowSampler to be declared by the including shader.
fn evalPointShadow(slot: i32, worldPos: vec3f, N: vec3f, lightPos: vec3f, range: f32) -> f32 {
  let p = worldPos + N * 0.03;
  let rel = p - lightPos;
  let dist = length(rel);
  let d = rel / max(dist, 1e-4);
  let ad = abs(d);
  var face: i32;
  var uv: vec2f;
  if (ad.x >= ad.y && ad.x >= ad.z) {
    if (d.x >= 0.0) { face = 0; let inv = 1.0 / max(d.x, 1e-4); uv = vec2f(0.5 - 0.5 * d.z * inv, 0.5 - 0.5 * d.y * inv); }
    else { face = 1; let inv = 1.0 / max(-d.x, 1e-4); uv = vec2f(0.5 + 0.5 * d.z * inv, 0.5 - 0.5 * d.y * inv); }
  } else if (ad.y >= ad.z) {
    if (d.y >= 0.0) { face = 2; let inv = 1.0 / max(d.y, 1e-4); uv = vec2f(0.5 + 0.5 * d.x * inv, 0.5 + 0.5 * d.z * inv); }
    else { face = 3; let inv = 1.0 / max(-d.y, 1e-4); uv = vec2f(0.5 + 0.5 * d.x * inv, 0.5 - 0.5 * d.z * inv); }
  } else {
    if (d.z >= 0.0) { face = 4; let inv = 1.0 / max(d.z, 1e-4); uv = vec2f(0.5 + 0.5 * d.x * inv, 0.5 - 0.5 * d.y * inv); }
    else { face = 5; let inv = 1.0 / max(-d.z, 1e-4); uv = vec2f(0.5 - 0.5 * d.x * inv, 0.5 - 0.5 * d.y * inv); }
  }
  let cell = vec2f(f32(face % 3), f32(face / 3));
  let cellSize = max(f32(textureDimensions(pointShadow0).x / 3u), 1.0);
  let texel = 1.5 / cellSize;
  let distRef = dist / max(range, 1e-3) - 0.012;
  var lit = 0.0;
  for (var y = -1; y <= 1; y = y + 1) {
    for (var x = -1; x <= 1; x = x + 1) {
      let fuv = clamp(uv + vec2f(f32(x), f32(y)) * texel, vec2f(0.004), vec2f(0.996));
      let auv = (cell + fuv) * vec2f(1.0 / 3.0, 0.5);
      var s: f32;
      if (slot == 0) { s = textureSampleLevel(pointShadow0, pointShadowSampler, auv, 0.0).r; }
      else { s = textureSampleLevel(pointShadow1, pointShadowSampler, auv, 0.0).r; }
      lit += select(0.0, 1.0, distRef <= s);
    }
  }
  return lit / 9.0;
}
