// Orion Engine - Shader Graph generated Forward+ PBR shader
// The ShaderGraphCompiler injects the node graph code at the graph-code markers:
//   GRAPH_CONSTS marker     render_mode constants (unshaded / shadows_disabled / ambient_light_disabled / fog_disabled)
//   VERTEX_CODE marker      Vertex stage (eval_vertex)
//   GRAPH_CODE marker       Fragment stage (eval_graph)
//   CUSTOM_LIGHT_BEGIN / CUSTOM_LIGHT_END markers: Light stage (per-light Godot light()-style function), only replaced when
//                           the graph has a connected Light Output — otherwise the built-in PBR loop below is kept verbatim.
#include "Common.wgsl"
#include "GraphCommon.wgsl"
//@@FUNCTIONS@@

//@@GRAPH_CONSTS@@

@group(0) @binding(0) var<uniform> frame: FrameUniforms;
@group(0) @binding(1) var<storage, read> lights: array<Light>;
@group(0) @binding(2) var<storage, read> clusterCounts: array<u32>;
@group(0) @binding(3) var<storage, read> clusterIndices: array<u32>;
@group(0) @binding(4) var envTex: texture_2d<f32>;
@group(0) @binding(5) var envSampler: sampler;

@group(1) @binding(0) var<uniform> mat: GraphMaterialUniforms;
@group(1) @binding(1) var tex0: texture_2d<f32>;
@group(1) @binding(2) var tex1: texture_2d<f32>;
@group(1) @binding(3) var tex2: texture_2d<f32>;
@group(1) @binding(4) var matSampler: sampler;

@group(2) @binding(0) var<uniform> obj: ObjectUniforms;

@group(3) @binding(0) var shadow0: texture_depth_2d;
@group(3) @binding(1) var shadow1: texture_depth_2d;
@group(3) @binding(2) var shadow2: texture_depth_2d;
@group(3) @binding(3) var shadow3: texture_depth_2d;
@group(3) @binding(4) var shadowSampler: sampler_comparison;
@group(3) @binding(5) var localShadow0: texture_depth_2d;
@group(3) @binding(6) var localShadow1: texture_depth_2d;
@group(3) @binding(7) var localShadow2: texture_depth_2d;
@group(3) @binding(8) var localShadow3: texture_depth_2d;
@group(3) @binding(9) var<storage, read> skinPalette: array<mat4x4f>;
@group(3) @binding(10) var<storage, read> morphDeltas: array<vec4f>;
@group(3) @binding(11) var pointShadow0: texture_2d<f32>;
@group(3) @binding(12) var pointShadow1: texture_2d<f32>;
@group(3) @binding(13) var pointShadowSampler: sampler;
#include "Ibl.wgsl"
#include "Shadows.wgsl"

fn graph_time() -> f32 { return frame.misc.x; }

fn skin_matrix(base: u32, joints: vec4u, weights: vec4f) -> mat4x4f {
  var m: mat4x4f;
  let ws = max(weights.x + weights.y + weights.z + weights.w, 1e-4);
  let w = weights / ws;
  let j = joints;
  if (w.x > 0.0) { m += skinPalette[base + j.x] * w.x; }
  if (w.y > 0.0) { m += skinPalette[base + j.y] * w.y; }
  if (w.z > 0.0) { m += skinPalette[base + j.z] * w.z; }
  if (w.w > 0.0) { m += skinPalette[base + j.w] * w.w; }
  return m;
}

struct VSIn {
  @location(0) position: vec3f,
  @location(1) normal: vec4f,   // snorm8x4 packed normal
  @location(2) tangent: vec4f,  // snorm8x4 packed tangent (w = handedness sign)
  @location(3) uv: vec2f,
  @location(4) joints: vec4u,   // uint8x4 joint indices
  @location(5) weights: vec4f,  // unorm8x4 skin weights
};

struct GraphVSIn {
  position: vec3f,
  normal: vec3f,
  uv: vec2f,
};

struct VSOut {
  @builtin(position) clipPos: vec4f,
  @location(0) worldPos: vec3f,
  @location(1) worldNormal: vec3f,
  @location(2) worldTangent: vec4f,
  @location(3) uv: vec2f,
};

struct VertexSurface {
  position: vec3f,
  normal: vec3f,
  uv: vec2f,
};

fn eval_vertex(v: GraphVSIn) -> VertexSurface {
  var s: VertexSurface;
  //@@VERTEX_CODE@@
  return s;
}

@vertex fn vs_main(v: VSIn, @builtin(vertex_index) vid: u32) -> VSOut {
  var o: VSOut;
  var p = v.position;
  var n = normalize(v.normal.xyz);
  let mc = u32(obj.p1.y);
  if (mc > 0u) {
    let base = u32(obj.p1.x);
    let vc = u32(obj.p1.z);
    var mw = array<f32, 8>(obj.p2.x, obj.p2.y, obj.p2.z, obj.p2.w, obj.p3.x, obj.p3.y, obj.p3.z, obj.p3.w);
    var dp = vec3f(0.0);
    var dn = vec3f(0.0);
    for (var k = 0u; k < mc; k = k + 1u) {
      let w = mw[k];
      if (abs(w) > 1e-6) {
        let o = base + k * vc * 2u;
        dp += morphDeltas[o + vid].xyz * w;
        dn += morphDeltas[o + vc + vid].xyz * w;
      }
    }
    p += dp;
    n = normalize(n + dn);
  }
  var vin: GraphVSIn;
  vin.position = p;
  vin.normal = n;
  vin.uv = v.uv;
  var tangentXyz = v.tangent.xyz;
  if (obj.p0.y > 0.5) {
    let m = skin_matrix(u32(obj.p0.x), v.joints, v.weights);
    vin.position = (m * vec4f(p, 1.0)).xyz;
    vin.normal = (m * vec4f(n, 0.0)).xyz;
    tangentXyz = (m * vec4f(v.tangent.xyz, 0.0)).xyz;
  }
  let vs = eval_vertex(vin);
  let wp = obj.model * vec4f(vs.position, 1.0);
  o.worldPos = wp.xyz;
  o.worldNormal = (obj.normalMatrix * vec4f(vs.normal, 0.0)).xyz;
  o.worldTangent = vec4f((obj.model * vec4f(tangentXyz, 0.0)).xyz, select(-1.0, 1.0, v.tangent.w >= 0.0));
  o.uv = vs.uv;
  o.clipPos = frame.viewProj * wp;
  return o;
}

fn distributionGGX(NdotH: f32, roughness: f32) -> f32 {
  let a = roughness * roughness;
  let a2 = a * a;
  let d = NdotH * NdotH * (a2 - 1.0) + 1.0;
  return a2 / (PI * d * d + 1e-6);
}

fn geometrySchlickGGX(NdotX: f32, roughness: f32) -> f32 {
  let r = roughness + 1.0;
  let k = (r * r) / 8.0;
  return NdotX / (NdotX * (1.0 - k) + k + 1e-6);
}

fn fresnelSchlick(cosTheta: f32, F0: vec3f) -> vec3f {
  return F0 + (vec3f(1.0) - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
}

fn pcf(tex: texture_depth_2d, uv: vec2f, depth: f32, texel: f32) -> f32 {
  var sum = 0.0;
  for (var y = -1; y <= 1; y = y + 1) {
    for (var x = -1; x <= 1; x = x + 1) {
      let o = vec2f(f32(x), f32(y)) * texel;
      sum += textureSampleCompareLevel(tex, shadowSampler, clamp(uv + o, vec2f(0.0), vec2f(1.0)), depth);
    }
  }
  return sum / 9.0;
}

fn evalShadow(cascade: i32, worldPos: vec3f, N: vec3f, L: vec3f) -> f32 {
  var m: mat4x4f;
  if (cascade == 0) { m = frame.cascade0; }
  else if (cascade == 1) { m = frame.cascade1; }
  else if (cascade == 2) { m = frame.cascade2; }
  else { m = frame.cascade3; }
  let texelWorld = frame.cascadeTexel[cascade];
  let p = worldPos + N * texelWorld * 2.0;
  let clip = m * vec4f(p, 1.0);
  let ndc = clip.xyz / clip.w;
  let uv = vec2f(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
  if (uv.x < 0.002 || uv.x > 0.998 || uv.y < 0.002 || uv.y > 0.998 || ndc.z > 1.0 || ndc.z < 0.0) { return 1.0; }
  let slope = 1.0 - clamp(dot(N, L), 0.0, 1.0);
  let bias = 0.0009 + texelWorld * 0.9 * slope;
  let depth = ndc.z - bias;
  if (cascade == 0) { return pcf(shadow0, uv, depth, 1.0 / f32(textureDimensions(shadow0).x)); }
  if (cascade == 1) { return pcf(shadow1, uv, depth, 1.0 / f32(textureDimensions(shadow1).x)); }
  if (cascade == 2) { return pcf(shadow2, uv, depth, 1.0 / f32(textureDimensions(shadow2).x)); }
  return pcf(shadow3, uv, depth, 1.0 / f32(textureDimensions(shadow3).x));
}

fn evalLocalShadow(slot: i32, worldPos: vec3f, N: vec3f, L: vec3f) -> f32 {
  var m: mat4x4f;
  if (slot == 0) { m = frame.localShadow0; }
  else if (slot == 1) { m = frame.localShadow1; }
  else if (slot == 2) { m = frame.localShadow2; }
  else { m = frame.localShadow3; }
  let p = worldPos + N * 0.045 + L * 0.03;
  let clip = m * vec4f(p, 1.0);
  if (clip.w <= 0.0001) { return 1.0; }
  let ndc = clip.xyz / clip.w;
  let uv = vec2f(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
  if (uv.x < 0.004 || uv.x > 0.996 || uv.y < 0.004 || uv.y > 0.996 || ndc.z > 1.0 || ndc.z < 0.0) { return 1.0; }
  let slope = 1.0 - clamp(dot(N, L), 0.0, 1.0);
  let bias = 0.0010 + slope * 0.0025;
  let depth = ndc.z - bias;
  if (slot == 0) { return pcf(localShadow0, uv, depth, 1.0 / f32(textureDimensions(localShadow0).x)); }
  if (slot == 1) { return pcf(localShadow1, uv, depth, 1.0 / f32(textureDimensions(localShadow1).x)); }
  if (slot == 2) { return pcf(localShadow2, uv, depth, 1.0 / f32(textureDimensions(localShadow2).x)); }
  return pcf(localShadow3, uv, depth, 1.0 / f32(textureDimensions(localShadow3).x));
}

struct GraphSurface {
  baseColor: vec4f,
  metallic: f32,
  roughness: f32,
  ao: f32,
  emission: vec3f,
  normalTS: vec3f,
  useNormal: f32,
};

fn eval_graph(i: VSOut, uv: vec2f, geoN: vec3f, V: vec3f) -> GraphSurface {
  var s: GraphSurface;
  //@@GRAPH_CODE@@
  return s;
}

@fragment fn fs_main(i: VSOut, @builtin(front_facing) frontFacing: bool) -> @location(0) vec4f {
  let uv = i.uv * mat.uvParams.xy + mat.uvParams.zw;
  var N = normalize(i.worldNormal);
  if (!frontFacing) { N = -N; }
  let geoN = N;
  let V = normalize(frame.cameraPos.xyz - i.worldPos);
  let s = eval_graph(i, uv, geoN, V);
  let albedo = s.baseColor.rgb * obj.tint.rgb;
  let alpha = s.baseColor.a * obj.tint.a;
  if (mat.flags.z > 0.0 && alpha < mat.flags.z) { discard; }

  if (s.useNormal > 0.5) {
    let T = normalize(i.worldTangent.xyz - N * dot(N, i.worldTangent.xyz));
    let B = cross(N, T) * i.worldTangent.w;
    N = normalize(T * s.normalTS.x + B * s.normalTS.y + N * s.normalTS.z);
  }

  let metallic = clamp(s.metallic, 0.0, 1.0);
  let roughness = clamp(s.roughness, 0.045, 1.0);
  let ao = clamp(s.ao, 0.0, 1.0);
  let dbg = i32(round(frame.debugParams.x));
  if (dbg > 0 && dbg < 7) {
    var dc = vec3f(0.0);
    if (dbg == 1) { dc = albedo; }
    else if (dbg == 2) { dc = N * 0.5 + 0.5; }
    else if (dbg == 3) { dc = vec3f(roughness); }
    else if (dbg == 4) { dc = vec3f(metallic); }
    else if (dbg == 5) { dc = vec3f(ao); }
    else { dc = s.emission; }
    return vec4f(clamp(dc, vec3f(0.0), vec3f(1.0)), 1.0);
  }
  let NdotV = max(dot(N, V), 1e-4);
  let F0 = mix(vec3f(0.04), albedo, metallic);
  let diffColor = albedo * (1.0 - metallic);
  var color = vec3f(0.0);
  let lightUvDx = dpdx(uv);
  let lightUvDy = dpdy(uv);

  if (!GRAPH_UNSHADED) {
  // ---- clustered light lookup
  let tileX = u32(clamp(i.clipPos.x / frame.screenParams.x, 0.0, 0.99999) * frame.clusterParams.x);
  let ndcY = 1.0 - i.clipPos.y / frame.screenParams.y;
  let tileY = u32(clamp(ndcY, 0.0, 0.99999) * frame.clusterParams.y);
  let viewPos = (frame.view * vec4f(i.worldPos, 1.0)).xyz;
  let viewDepth = -viewPos.z;
  let near = frame.cameraFwd.w;
  let far = frame.clusterParams2.x;
  let sliceF = clamp(log(max(viewDepth, near) / near) / log(far / near), 0.0, 0.99999);
  let slice = u32(sliceF * frame.clusterParams.z);
  let gy = u32(frame.clusterParams.y);
  let gx = u32(frame.clusterParams.x);
  let clusterIdx = (slice * gy + tileY) * gx + tileX;
  let maxL = u32(frame.clusterParams.w);
  let lc = min(clusterCounts[clusterIdx], maxL);
  let base = clusterIdx * maxL;
  let shEnabled = frame.misc.y > 0.5 && !GRAPH_SHADOWS_DISABLED;
  let cascadeCount = i32(frame.clusterParams2.z);

  for (var ci = 0u; ci < lc; ci = ci + 1u) {
    let light = lights[clusterIndices[base + ci]];
    let ltype = light.dirType.w;
    let lcColor = light.colorIntensity.rgb * light.colorIntensity.w;
    var lcAtten = 1.0;
    var L: vec3f;
    var radiance: vec3f;
    var shadow = 1.0;
    if (ltype < 0.5) {
      L = normalize(-light.dirType.xyz);
      radiance = lcColor;
      if (shEnabled && cascadeCount > 0) {
        var cascade = 0;
        if (viewDepth > frame.cascadeSplits.x) { cascade = 1; }
        if (viewDepth > frame.cascadeSplits.y) { cascade = 2; }
        if (viewDepth > frame.cascadeSplits.z) { cascade = 3; }
        cascade = min(cascade, cascadeCount - 1);
        var maxDist = frame.cascadeSplits.x;
        if (cascadeCount > 1) { maxDist = frame.cascadeSplits.y; }
        if (cascadeCount > 2) { maxDist = frame.cascadeSplits.z; }
        if (cascadeCount > 3) { maxDist = frame.cascadeSplits.w; }
        if (viewDepth >= maxDist) {
          // beyond the shadow distance: lit by the sun without real-time shadows (not unlit)
          shadow = 1.0;
        } else {
          shadow = evalShadow(cascade, i.worldPos, N, L);
          shadow = mix(1.0, shadow, frame.misc.z);
        }
      }
      lcAtten = shadow;
    } else {
      let toL = light.posRange.xyz - i.worldPos;
      let dist = length(toL);
      L = toL / max(dist, 1e-4);
      let d = dist / max(light.posRange.w, 1e-3);
      let win = clamp(1.0 - d * d * d * d, 0.0, 1.0);
      var atten = win * win / (dist * dist + 0.5);
      if (ltype > 1.5) {
        let dir = normalize(light.dirType.xyz);
        let cd = dot(-L, dir);
        atten *= smoothstep(light.spotParams.y, light.spotParams.x, cd);
        let sslot = i32(round(light.spotParams.w));
        if (sslot >= 0) {
          if (!GRAPH_SHADOWS_DISABLED) {
            let ls = evalLocalShadow(sslot, i.worldPos, N, L);
            atten *= mix(1.0, ls, frame.misc.z);
          }
        }
      }
      if (ltype < 1.5) {
        if (!GRAPH_SHADOWS_DISABLED) {
          let pslot = i32(round(light.spotParams.w));
          if (pslot >= 0) {
            let ps = evalPointShadow(pslot, i.worldPos, N, light.posRange.xyz, light.posRange.w);
            atten *= mix(1.0, ps, frame.misc.z);
          }
        }
      }
      radiance = lcColor * atten;
      lcAtten = atten;
    }
    //@@CUSTOM_LIGHT_BEGIN@@
    let NdotL = max(dot(N, L), 0.0);
    if (NdotL > 0.0) {
      let H = normalize(V + L);
      let NdotH = max(dot(N, H), 0.0);
      let HdotV = max(dot(H, V), 0.0);
      let D = distributionGGX(NdotH, roughness);
      let G = geometrySchlickGGX(NdotV, roughness) * geometrySchlickGGX(NdotL, roughness);
      let F = fresnelSchlick(HdotV, F0);
      let spec = (D * G * F) / (4.0 * NdotV * NdotL + 1e-4);
      let kd = vec3f(1.0) - F;
      color += (kd * diffColor / PI + spec) * radiance * NdotL * shadow;
    }
    //@@CUSTOM_LIGHT_END@@
  }
  }

  if (GRAPH_UNSHADED) { color = albedo; }

  // ---- ambient: HDRI environment (SH9 diffuse + roughness-filtered specular) or procedural sky approximation
  if (!GRAPH_UNSHADED && !GRAPH_AMBIENT_DISABLED) {
    let ambOcc = ao;
    let R = reflect(-V, N);
    if (frame.envParams.z > 0.5) {
      let irr = envDiffuse(N);
      color += irr * diffColor * ambOcc;
      let envSpec = envSpecular(R, roughness);
      let Fenv = fresnelSchlick(NdotV, F0) * (1.0 - roughness * 0.55);
      let envBrdf = 0.65 + 0.35 * (1.0 - roughness);
      color += envSpec * Fenv * ambOcc * envBrdf * 1.35;
    } else {
      let skyAmb = skyColor(N, frame.sunDir, frame.sunColor);
      color += skyAmb * diffColor * ambOcc * frame.ambient.rgb;
      let envSpec = mix(skyColor(R, frame.sunDir, frame.sunColor), skyColor(vec3f(0.0, 1.0, 0.0), frame.sunDir, frame.sunColor), roughness * roughness);
      let Fenv = fresnelSchlick(NdotV, F0) * (1.0 - roughness * 0.65);
      color += envSpec * Fenv * ambOcc * frame.ambient.rgb * 1.5;
    }
  }

  // emission produced by the graph
  color += s.emission;

  // distance fog: uniform density + analytic height fog
  if (!GRAPH_UNSHADED && !GRAPH_FOG_DISABLED) {
    let fogDensity = frame.ambient.w;
    let hFogDensity = frame.fogParams.x;
    if (fogDensity > 0.0 || hFogDensity > 0.0) {
      let dist = length(frame.cameraPos.xyz - i.worldPos);
      var fogAmount = fogDensity * dist;
      if (hFogDensity > 0.0) {
        let falloff = max(frame.fogParams.z, 1e-4);
        let baseH = frame.fogParams.y;
        let y0 = frame.cameraPos.y;
        let dy = i.worldPos.y - y0;
        let densAtCam = hFogDensity * exp(-falloff * clamp(y0 - baseH, -60.0, 60.0));
        let k = falloff * dy;
        let integral = select((1.0 - exp(-k)) / k, 1.0 - 0.5 * k, abs(k) < 1e-3);
        fogAmount += max(densAtCam * integral, 0.0) * dist;
      }
      let fogFactor = clamp(1.0 - exp(-fogAmount), 0.0, 1.0);
      let fogColor = skyColor(-V, frame.sunDir, frame.sunColor) * 0.85;
      color = mix(color, fogColor, fogFactor);
    }
  }
  return vec4f(color, alpha);
}
