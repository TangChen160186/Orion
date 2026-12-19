// Clustered light culling: one thread per cluster, conservative world-space AABB test.
#include "Common.wgsl"

@group(0) @binding(0) var<uniform> frame: FrameUniforms;
@group(0) @binding(1) var<storage, read> lights: array<Light>;
@group(0) @binding(2) var<storage, read_write> clusterCounts: array<u32>;
@group(0) @binding(3) var<storage, read_write> clusterIndices: array<u32>;

@compute @workgroup_size(4, 4, 4)
fn cs_main(@builtin(global_invocation_id) gid: vec3u) {
  let gx = u32(frame.clusterParams.x);
  let gy = u32(frame.clusterParams.y);
  let gz = u32(frame.clusterParams.z);
  if (gid.x >= gx || gid.y >= gy || gid.z >= gz) { return; }

  let near = frame.cameraFwd.w;
  let far = frame.clusterParams2.x;
  let zNear = near * pow(far / near, f32(gid.z) / f32(gz));
  let zFar = near * pow(far / near, f32(gid.z + 1u) / f32(gz));
  let x0 = f32(gid.x) / f32(gx) * 2.0 - 1.0;
  let x1 = f32(gid.x + 1u) / f32(gx) * 2.0 - 1.0;
  let y0 = f32(gid.y) / f32(gy) * 2.0 - 1.0;
  let y1 = f32(gid.y + 1u) / f32(gy) * 2.0 - 1.0;
  let m = frame.invViewProj;

  var mn = vec3f(1e30);
  var mx = vec3f(-1e30);
  for (var c = 0u; c < 8u; c = c + 1u) {
    let cx = select(x1, x0, (c & 1u) == 0u);
    let cy = select(y1, y0, (c & 2u) == 0u);
    let d = select(zFar, zNear, (c & 4u) == 0u);
    let ndcZ = far * (d - near) / ((far - near) * d);
    let w = m * vec4f(cx, cy, ndcZ, 1.0);
    let p = w.xyz / w.w;
    mn = min(mn, p);
    mx = max(mx, p);
  }

  let idx = (gid.z * gy + gid.y) * gx + gid.x;
  let maxLights = u32(frame.clusterParams.w);
  let lightCount = u32(frame.clusterParams2.y);
  let base = idx * maxLights;
  var count = 0u;
  for (var i = 0u; i < lightCount; i = i + 1u) {
    let l = lights[i];
    var hit = true;
    if (l.dirType.w > 0.5) {
      let center = l.posRange.xyz;
      let closest = clamp(center, mn, mx);
      let dv = center - closest;
      hit = dot(dv, dv) <= l.posRange.w * l.posRange.w;
    }
    if (hit && count < maxLights) {
      clusterIndices[base + count] = i;
      count = count + 1u;
    }
  }
  clusterCounts[idx] = count;
}
