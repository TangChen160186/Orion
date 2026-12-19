// Orion Engine - shared WGSL declarations (included by other shaders)

struct FrameUniforms {
  viewProj: mat4x4f,
  invViewProj: mat4x4f,
  view: mat4x4f,
  proj: mat4x4f,
  cameraPos: vec4f,      // xyz = position, w = time
  cameraFwd: vec4f,      // xyz = forward, w = near plane
  sunDir: vec4f,         // xyz = direction TO sun, w = valid flag
  sunColor: vec4f,       // rgb = sun radiance
  ambient: vec4f,        // rgb = ambient multiplier, w = fog density
  clusterParams: vec4f,  // gridX, gridY, gridZ, maxLightsPerCluster
  clusterParams2: vec4f, // clusterFar, lightCount, cascadeCount, reserved
  screenParams: vec4f,   // width, height, 1/width, 1/height
  misc: vec4f,           // time, shadowEnabled, shadowStrength, reserved
  cascadeSplits: vec4f,  // far view depth of each cascade
  cameraRight: vec4f,    // xyz = right, w = camera far plane
  cameraUp: vec4f,       // xyz = up, w = orthographic flag
  cascade0: mat4x4f,
  cascade1: mat4x4f,
  cascade2: mat4x4f,
  cascade3: mat4x4f,
  cascadeTexel: vec4f,   // world size of one shadow texel per cascade
  pad: vec4f,
  localShadow0: mat4x4f,
  localShadow1: mat4x4f,
  localShadow2: mat4x4f,
  localShadow3: mat4x4f,
  localShadowCount: vec4f,
  envParams: vec4f,      // x = env intensity, y = rotation radians, z = hasEnv, w = max env mip
  sh0: vec4f, sh1: vec4f, sh2: vec4f, sh3: vec4f, sh4: vec4f, sh5: vec4f, sh6: vec4f, sh7: vec4f, sh8: vec4f,
  fogParams: vec4f,      // x = height fog density at base, y = base height, z = falloff, w = unused
  debugParams: vec4f,    // x = Rendering Debugger view mode (0 = off)
  prevViewProj: mat4x4f, // previous frame camera view-projection (TAA)
};

struct Light {
  posRange: vec4f,       // xyz = world position, w = range
  colorIntensity: vec4f, // rgb = linear color, w = intensity
  dirType: vec4f,        // xyz = light forward direction, w = type (0 dir, 1 point, 2 spot)
  spotParams: vec4f,     // x = cos(inner), y = cos(outer), z = unused, w = shadow index
};

struct MaterialUniforms {
  baseColor: vec4f,      // rgb albedo, a alpha
  emission: vec4f,       // rgb emission color, w = intensity
  pbr: vec4f,            // x = metallic, y = roughness, z = normal scale, w = occlusion strength
  uvParams: vec4f,       // xy = tiling, zw = offset
  flags: vec4f,          // x = use normal map, y = use orm map, z = alpha cutoff, w = reserved
};

struct ObjectUniforms {
  model: mat4x4f,
  normalMatrix: mat4x4f,
  tint: vec4f,
  p0: vec4f,             // x = skin palette base index, y = 1 when GPU skinning is enabled
  p1: vec4f,             // x = morph delta base (vec4 index), y = morph target count, z = vertex count
  p2: vec4f,             // morph weights 0..3
  p3: vec4f,             // morph weights 4..7
  p4: vec4f,
  p5: vec4f,
  p6: vec4f,
};

struct ShadowUniforms {
  lightViewProj: mat4x4f,
  params: vec4f,
  pad0: vec4f,           // point shadows: xyz = light world position, w = range
};

const PI: f32 = 3.14159265359;

fn skyGradient(dir: vec3f) -> vec3f {
  let y = dir.y;
  let zenith = vec3f(0.045, 0.12, 0.34);
  let horizon = vec3f(0.46, 0.62, 0.86);
  let ground = vec3f(0.035, 0.04, 0.055);
  let t = pow(clamp(1.0 - max(y, 0.0), 0.0, 1.0), 2.6);
  let sky = mix(zenith, horizon, t);
  return mix(sky, ground, smoothstep(0.0, -0.12, y));
}

fn skyColor(dir: vec3f, sunDir: vec4f, sunColor: vec4f) -> vec3f {
  var c = skyGradient(dir);
  let sd = normalize(sunDir.xyz);
  let d = max(dot(normalize(dir), sd), 0.0);
  let glow = pow(d, 6.0) * 0.22 + pow(d, 48.0) * 0.55;
  c += sunColor.rgb * glow * 0.45 * sunDir.w;
  let disc = smoothstep(0.9993, 0.99975, d);
  c += sunColor.rgb * disc * 8.0 * sunDir.w;
  return c;
}

fn acesFilm(x: vec3f) -> vec3f {
  let a = 2.51; let b = 0.03; let c = 2.43; let d = 0.59; let e = 0.14;
  return clamp((x * (a * x + b)) / (x * (c * x + d) + e), vec3f(0.0), vec3f(1.0));
}

fn hash12(p: vec2f) -> f32 {
  var p3 = fract(vec3f(p.xyx) * 0.1031);
  p3 += dot(p3, p3.yzx + 33.33);
  return fract((p3.x + p3.y) * p3.z);
}

fn hash32(p: vec2f) -> vec3f {
  var p3 = fract(vec3f(p.xyx) * vec3f(0.1031, 0.1030, 0.0973));
  p3 += dot(p3, p3.yxz + 33.33);
  return fract((p3.xxy + p3.yzz) * p3.zyx);
}
