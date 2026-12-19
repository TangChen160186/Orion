// Orion Engine - shared declarations for Shader Graph generated shaders (included after Common.wgsl)
// Layout matches the 512-byte material uniform buffer written by SceneRenderer.WriteGraphUniforms.
struct GraphMaterialUniforms {
  baseColor: vec4f,          // offset 0
  emission: vec4f,           // offset 16
  pbr: vec4f,                // offset 32
  uvParams: vec4f,           // offset 48
  flags: vec4f,              // offset 64  x = unused, y = unused, z = alpha cutoff, w = double sided
  custom: array<vec4f, 16>,  // offset 80  exposed graph properties (Float in .x, Vector2 in .xy, Color in rgba)
};
