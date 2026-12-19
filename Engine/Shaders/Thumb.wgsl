// Thumbnail preview shader: single directional light PBR-lite for asset preview rendering.
#include "Common.wgsl"

struct ThumbFrame {
  viewProj: mat4x4f,
  model: mat4x4f,
  normalMat: mat4x4f,
  lightDir: vec4f,   // xyz direction TO light, w intensity
  camPos: vec4f,     // xyz, w ambient strength
  baseColor: vec4f,  // tint * albedo color
  pbr: vec4f,        // metallic, roughness, normalScale, occlusion
  flags: vec4f,      // useNormal, useOrm, 0, 0
};

@group(0) @binding(0) var<uniform> tf: ThumbFrame;
@group(1) @binding(0) var<uniform> mat: MaterialUniforms;
@group(1) @binding(1) var albedoTex: texture_2d<f32>;
@group(1) @binding(2) var normalTex: texture_2d<f32>;
@group(1) @binding(3) var ormTex: texture_2d<f32>;
@group(1) @binding(4) var matSampler: sampler;

struct VSIn {
  @location(0) position: vec3f,
  @location(1) normal: vec3f,
  @location(2) tangent: vec4f,
  @location(3) uv: vec2f,
};

struct VSOut {
  @builtin(position) clipPos: vec4f,
  @location(0) worldPos: vec3f,
  @location(1) worldNormal: vec3f,
  @location(2) worldTangent: vec4f,
  @location(3) uv: vec2f,
};

@vertex fn vs_main(v: VSIn) -> VSOut {
  var o: VSOut;
  let wp = tf.model * vec4f(v.position, 1.0);
  o.worldPos = wp.xyz;
  o.worldNormal = (tf.normalMat * vec4f(v.normal, 0.0)).xyz;
  o.worldTangent = vec4f((tf.model * vec4f(v.tangent.xyz, 0.0)).xyz, v.tangent.w);
  o.uv = v.uv;
  o.clipPos = tf.viewProj * wp;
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
fn freshEnv(cosTheta: f32, F0: vec3f, roughness: f32) -> vec3f {
  return F0 + (max(vec3f(1.0 - roughness), F0) - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
}

@fragment fn fs_main(i: VSOut) -> @location(0) vec4f {
  let uv = i.uv * mat.uvParams.xy + mat.uvParams.zw;
  let albedoS = textureSample(albedoTex, matSampler, uv);
  let albedo = albedoS.rgb * mat.baseColor.rgb * tf.baseColor.rgb;
  let alpha = albedoS.a * mat.baseColor.a;
  var N = normalize(i.worldNormal);
  let V = normalize(tf.camPos.xyz - i.worldPos);
  if (mat.flags.x > 0.5) {
    let nt = textureSample(normalTex, matSampler, uv).xyz * 2.0 - 1.0;
    let T = normalize(i.worldTangent.xyz - N * dot(N, i.worldTangent.xyz));
    let B = cross(N, T) * i.worldTangent.w;
    N = normalize(T * nt.x * mat.pbr.z + B * nt.y * mat.pbr.z + N * nt.z);
  }
  var metallic = tf.pbr.x;
  var roughness = tf.pbr.y;
  if (mat.flags.y > 0.5) {
    let orm = textureSample(ormTex, matSampler, uv).rgb;
    roughness = orm.g;
    metallic = orm.b;
  }
  roughness = clamp(roughness, 0.05, 1.0);
  let NdotV = max(dot(N, V), 1e-4);
  let F0 = mix(vec3f(0.04), albedo, metallic);
  let diffColor = albedo * (1.0 - metallic);

  let L = normalize(tf.lightDir.xyz);
  let radiance = vec3f(1.0, 0.96, 0.9) * tf.lightDir.w;
  let NdotL = max(dot(N, L), 0.0);
  let H = normalize(V + L);
  let NdotH = max(dot(N, H), 0.0);
  let HdotV = max(dot(H, V), 0.0);
  let D = distributionGGX(NdotH, roughness);
  let G = geometrySchlickGGX(NdotV, roughness) * geometrySchlickGGX(NdotL, roughness);
  let F = fresnelSchlick(HdotV, F0);
  let spec = (D * G * F) / (4.0 * NdotV * NdotL + 1e-4);
  let direct = ((vec3f(1.0) - F) * diffColor / PI + spec) * radiance * NdotL;

  // hemisphere ambient + a soft rim light from the back
  let sky = vec3f(0.42, 0.52, 0.72);
  let ground = vec3f(0.12, 0.10, 0.09);
  let amb = mix(ground, sky, clamp(N.y * 0.5 + 0.5, 0.0, 1.0)) * tf.camPos.w;
  let L2 = normalize(vec3f(-L.x, 0.35, -L.z));
  let rim = pow(1.0 - NdotV, 3.0) * 0.5 * max(dot(N, L2), 0.0) * sky;
  // cheap studio environment reflection so metals read well in thumbnails
  let R = reflect(-V, N);
  let studio = mix(vec3f(0.10, 0.10, 0.12), vec3f(0.95, 0.97, 1.05), clamp(R.y * 0.5 + 0.5, 0.0, 1.0));
  let softbox = smoothstep(0.35, 0.95, dot(R, normalize(vec3f(0.3, 0.85, 0.45)))) * 0.9;
  let envSpec = (studio + softbox) * freshEnv(NdotV, F0, roughness);
  var color = direct + diffColor * amb + F0 * rim + envSpec * 0.75 + mat.emission.rgb * mat.emission.w;
  color = acesFilm(color * 1.15);
  return vec4f(color, alpha);
}
