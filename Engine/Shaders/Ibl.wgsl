// Environment lighting helpers (included AFTER the frame uniform + envTex / envSampler bindings are declared)
fn envRotateDir(dir: vec3f) -> vec3f {
  let a = frame.envParams.y;
  let c = cos(a);
  let s = sin(a);
  return vec3f(c * dir.x - s * dir.z, dir.y, s * dir.x + c * dir.z);
}

fn envEquirectUV(dir: vec3f) -> vec2f {
  let d = normalize(envRotateDir(dir));
  let u = atan2(d.x, -d.z) / 6.28318530718 + 0.5;
  let v = acos(clamp(d.y, -1.0, 1.0)) * 0.31830988618;
  return vec2f(u, clamp(v, 0.002, 0.998));
}

fn envSampleLod(dir: vec3f, lod: f32) -> vec3f {
  return textureSampleLevel(envTex, envSampler, envEquirectUV(dir), clamp(lod, 0.0, frame.envParams.w)).rgb;
}

// Roughness-driven specular environment lookup: the box-filtered equirect mip chain blurs the reflection as roughness grows.
fn envSpecular(dir: vec3f, roughness: f32) -> vec3f {
  let lod = clamp(roughness * roughness * frame.envParams.w, 0.0, frame.envParams.w);
  return envSampleLod(dir, lod) * frame.envParams.x;
}

// SH9 diffuse irradiance (coefficients pre-multiplied by the cosine-lobe weights on the CPU).
fn envDiffuse(n: vec3f) -> vec3f {
  let nn = envRotateDir(n);
  let x = nn.x;
  let y = nn.y;
  let z = nn.z;
  var e = frame.sh0.xyz * 0.282095;
  e += frame.sh1.xyz * (0.488603 * y);
  e += frame.sh2.xyz * (0.488603 * z);
  e += frame.sh3.xyz * (0.488603 * x);
  e += frame.sh4.xyz * (1.092548 * x * y);
  e += frame.sh5.xyz * (1.092548 * y * z);
  e += frame.sh6.xyz * (0.315392 * (3.0 * z * z - 1.0));
  e += frame.sh7.xyz * (1.092548 * x * z);
  e += frame.sh8.xyz * (0.546274 * (x * x - y * y));
  return max(e, vec3f(0.0)) * frame.envParams.x;
}
