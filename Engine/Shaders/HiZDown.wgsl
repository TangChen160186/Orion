// Hi-Z depth pyramid downsample: 2x2 max of the previous (farther) level into the next coarser level.
@group(0) @binding(0) var srcTex: texture_2d<f32>;
@group(0) @binding(1) var dstTex: texture_storage_2d<rgba16float, write>;

@compute @workgroup_size(8, 8)
fn cs_down(@builtin(global_invocation_id) gid: vec3u) {
  let dims = vec2i(textureDimensions(dstTex));
  let p = vec2i(gid.xy);
  if (p.x >= dims.x || p.y >= dims.y) { return; }
  let sd = vec2i(textureDimensions(srcTex));
  let base = p * 2;
  var m = 0.0;
  for (var y = 0; y < 2; y = y + 1) {
    for (var x = 0; x < 2; x = x + 1) {
      let q = clamp(base + vec2i(x, y), vec2i(0), sd - vec2i(1));
      m = max(m, textureLoad(srcTex, q, 0).r);
    }
  }
  textureStore(dstTex, p, vec4f(m, 0.0, 0.0, 1.0));
}
