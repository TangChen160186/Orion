using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Orion;

[StructLayout(LayoutKind.Sequential)]
public struct Vector2 : IEquatable<Vector2>
{
    public float x, y;
    public Vector2(float x, float y) { this.x = x; this.y = y; }
    public static Vector2 zero => new(0, 0);
    public static Vector2 one => new(1, 1);
    public static Vector2 up => new(0, 1);
    public static Vector2 down => new(0, -1);
    public static Vector2 left => new(-1, 0);
    public static Vector2 right => new(1, 0);
    public float magnitude => MathF.Sqrt(x * x + y * y);
    public float sqrMagnitude => x * x + y * y;
    public Vector2 normalized { get { float m = magnitude; return m > 1e-6f ? new Vector2(x / m, y / m) : zero; } }
    public float this[int i] { get => i == 0 ? x : y; set { if (i == 0) x = value; else y = value; } }
    public static float Dot(Vector2 a, Vector2 b) => a.x * b.x + a.y * b.y;
    public static float Distance(Vector2 a, Vector2 b) => (a - b).magnitude;
    public static Vector2 Lerp(Vector2 a, Vector2 b, float t) { t = Mathf.Clamp01(t); return new(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t); }
    public static Vector2 Min(Vector2 a, Vector2 b) => new(MathF.Min(a.x, b.x), MathF.Min(a.y, b.y));
    public static Vector2 Max(Vector2 a, Vector2 b) => new(MathF.Max(a.x, b.x), MathF.Max(a.y, b.y));
    public static Vector2 operator +(Vector2 a, Vector2 b) => new(a.x + b.x, a.y + b.y);
    public static Vector2 operator -(Vector2 a, Vector2 b) => new(a.x - b.x, a.y - b.y);
    public static Vector2 operator -(Vector2 a) => new(-a.x, -a.y);
    public static Vector2 operator *(Vector2 a, float d) => new(a.x * d, a.y * d);
    public static Vector2 operator *(float d, Vector2 a) => new(a.x * d, a.y * d);
    public static Vector2 operator *(Vector2 a, Vector2 b) => new(a.x * b.x, a.y * b.y);
    public static Vector2 operator /(Vector2 a, float d) => new(a.x / d, a.y / d);
    public static bool operator ==(Vector2 a, Vector2 b) => (a - b).sqrMagnitude < 9.99999944E-11f;
    public static bool operator !=(Vector2 a, Vector2 b) => !(a == b);
    public bool Equals(Vector2 o) => x == o.x && y == o.y;
    public override bool Equals(object o) => o is Vector2 v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(x, y);
    public override string ToString() => $"({x:F3}, {y:F3})";
    public static implicit operator Vector2(Vector3 v) => new(v.x, v.y);
}

[StructLayout(LayoutKind.Sequential)]
public struct Vector3 : IEquatable<Vector3>
{
    public float x, y, z;
    public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
    public Vector3(float x, float y) { this.x = x; this.y = y; this.z = 0; }
    public Vector3(float v) { x = y = z = v; }
    public static Vector3 zero => new(0, 0, 0);
    public static Vector3 one => new(1, 1, 1);
    public static Vector3 up => new(0, 1, 0);
    public static Vector3 down => new(0, -1, 0);
    public static Vector3 left => new(-1, 0, 0);
    public static Vector3 right => new(1, 0, 0);
    public static Vector3 forward => new(0, 0, 1);
    public static Vector3 back => new(0, 0, -1);
    public static Vector3 positiveInfinity => new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
    public float magnitude => MathF.Sqrt(x * x + y * y + z * z);
    public float sqrMagnitude => x * x + y * y + z * z;
    public Vector3 normalized { get { float m = magnitude; return m > 1e-6f ? new Vector3(x / m, y / m, z / m) : zero; } }
    public void Normalize() { float m = magnitude; if (m > 1e-6f) { x /= m; y /= m; z /= m; } else { x = y = z = 0; } }
    public float this[int i] { get => i == 0 ? x : (i == 1 ? y : z); set { if (i == 0) x = value; else if (i == 1) y = value; else z = value; } }
    public static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
    public static Vector3 Cross(Vector3 a, Vector3 b) => new(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);
    public static float Distance(Vector3 a, Vector3 b) => (a - b).magnitude;
    public static float Magnitude(Vector3 v) => v.magnitude;
    public static Vector3 Normalize(Vector3 v) => v.normalized;
    public static Vector3 Lerp(Vector3 a, Vector3 b, float t) { t = Mathf.Clamp01(t); return new(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t); }
    public static Vector3 LerpUnclamped(Vector3 a, Vector3 b, float t) => new(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);
    public static Vector3 Min(Vector3 a, Vector3 b) => new(MathF.Min(a.x, b.x), MathF.Min(a.y, b.y), MathF.Min(a.z, b.z));
    public static Vector3 Max(Vector3 a, Vector3 b) => new(MathF.Max(a.x, b.x), MathF.Max(a.y, b.y), MathF.Max(a.z, b.z));
    public static Vector3 Scale(Vector3 a, Vector3 b) => new(a.x * b.x, a.y * b.y, a.z * b.z);
    public static Vector3 Project(Vector3 v, Vector3 onNormal) { float sq = Dot(onNormal, onNormal); return sq < 1e-9f ? zero : onNormal * (Dot(v, onNormal) / sq); }
    public static Vector3 ProjectOnPlane(Vector3 v, Vector3 n) => v - Project(v, n);
    public static Vector3 Reflect(Vector3 v, Vector3 n) => v - 2f * Dot(v, n) * n;
    public static Vector3 MoveTowards(Vector3 cur, Vector3 target, float maxDelta) { Vector3 d = target - cur; float m = d.magnitude; return m <= maxDelta || m < 1e-6f ? target : cur + d / m * maxDelta; }
    public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.x + b.x, a.y + b.y, a.z + b.z);
    public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.x - b.x, a.y - b.y, a.z - b.z);
    public static Vector3 operator -(Vector3 a) => new(-a.x, -a.y, -a.z);
    public static Vector3 operator *(Vector3 a, float d) => new(a.x * d, a.y * d, a.z * d);
    public static Vector3 operator *(float d, Vector3 a) => new(a.x * d, a.y * d, a.z * d);
    public static Vector3 operator /(Vector3 a, float d) => new(a.x / d, a.y / d, a.z / d);
    public static bool operator ==(Vector3 a, Vector3 b) => (a - b).sqrMagnitude < 9.99999944E-11f;
    public static bool operator !=(Vector3 a, Vector3 b) => !(a == b);
    public bool Equals(Vector3 o) => x == o.x && y == o.y && z == o.z;
    public override bool Equals(object o) => o is Vector3 v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(x, y, z);
    public override string ToString() => $"({x:F3}, {y:F3}, {z:F3})";
}

[StructLayout(LayoutKind.Sequential)]
public struct Vector4 : IEquatable<Vector4>
{
    public float x, y, z, w;
    public Vector4(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
    public Vector4(float x, float y, float z) { this.x = x; this.y = y; this.z = z; this.w = 0; }
    public Vector4(Vector3 v, float w) { x = v.x; y = v.y; z = v.z; this.w = w; }
    public static Vector4 zero => new(0, 0, 0, 0);
    public static Vector4 one => new(1, 1, 1, 1);
    public float this[int i] { get => i == 0 ? x : i == 1 ? y : i == 2 ? z : w; set { if (i == 0) x = value; else if (i == 1) y = value; else if (i == 2) z = value; else w = value; } }
    public static float Dot(Vector4 a, Vector4 b) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
    public static Vector4 operator +(Vector4 a, Vector4 b) => new(a.x + b.x, a.y + b.y, a.z + b.z, a.w + b.w);
    public static Vector4 operator -(Vector4 a, Vector4 b) => new(a.x - b.x, a.y - b.y, a.z - b.z, a.w - b.w);
    public static Vector4 operator *(Vector4 a, float d) => new(a.x * d, a.y * d, a.z * d, a.w * d);
    public static Vector4 operator *(float d, Vector4 a) => a * d;
    public static Vector4 operator /(Vector4 a, float d) => new(a.x / d, a.y / d, a.z / d, a.w / d);
    public static implicit operator Vector4(Vector3 v) => new(v.x, v.y, v.z, 0);
    public static implicit operator Vector3(Vector4 v) => new(v.x, v.y, v.z);
    public bool Equals(Vector4 o) => x == o.x && y == o.y && z == o.z && w == o.w;
    public override bool Equals(object o) => o is Vector4 v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(x, y, z, w);
    public override string ToString() => $"({x:F3}, {y:F3}, {z:F3}, {w:F3})";
}
