using System.Runtime.InteropServices;

namespace Orion;

/// <summary>Unity-style quaternion (left-handed coordinate system, ZXY euler order).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Quaternion : IEquatable<Quaternion>
{
    public float x, y, z, w;
    public Quaternion(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }

    public static Quaternion identity => new(0, 0, 0, 1);

    public static Quaternion operator *(Quaternion a, Quaternion b) => new(
        a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
        a.w * b.y + a.y * b.w + a.z * b.x - a.x * b.z,
        a.w * b.z + a.z * b.w + a.x * b.y - a.y * b.x,
        a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);

    public static Vector3 operator *(Quaternion q, Vector3 v)
    {
        float x2 = q.x * 2f, y2 = q.y * 2f, z2 = q.z * 2f;
        float xx = q.x * x2, yy = q.y * y2, zz = q.z * z2;
        float xy = q.x * y2, xz = q.x * z2, yz = q.y * z2;
        float wx = q.w * x2, wy = q.w * y2, wz = q.w * z2;
        return new Vector3(
            (1f - (yy + zz)) * v.x + (xy - wz) * v.y + (xz + wy) * v.z,
            (xy + wz) * v.x + (1f - (xx + zz)) * v.y + (yz - wx) * v.z,
            (xz - wy) * v.x + (yz + wx) * v.y + (1f - (xx + yy)) * v.z);
    }

    public static Quaternion AngleAxis(float angleDeg, Vector3 axis)
    {
        axis = axis.normalized;
        float h = angleDeg * Mathf.Deg2Rad * 0.5f;
        float s = MathF.Sin(h);
        return new Quaternion(axis.x * s, axis.y * s, axis.z * s, MathF.Cos(h));
    }

    /// <summary>Unity euler angles in degrees: rotation applied Z, then X, then Y (q = qy * qx * qz).</summary>
    public static Quaternion Euler(float xDeg, float yDeg, float zDeg)
    {
        float hx = xDeg * Mathf.Deg2Rad * 0.5f, hy = yDeg * Mathf.Deg2Rad * 0.5f, hz = zDeg * Mathf.Deg2Rad * 0.5f;
        float sx = MathF.Sin(hx), cx = MathF.Cos(hx), sy = MathF.Sin(hy), cy = MathF.Cos(hy), sz = MathF.Sin(hz), cz = MathF.Cos(hz);
        return new Quaternion(
            cy * sx * cz + sy * cx * sz,
            sy * cx * cz - cy * sx * sz,
            cy * cx * sz - sy * sx * cz,
            cy * cx * cz + sy * sx * sz);
    }
    public static Quaternion Euler(Vector3 e) => Euler(e.x, e.y, e.z);

    public Vector3 eulerAngles
    {
        get
        {
            // R = Ry * Rx * Rz  ->  row1 = [ca*sg, ca*cg, -sa], row0 = [..., ..., sb*ca], row2 = [..., ..., cb*ca]
            Matrix4x4 m = Matrix4x4.Rotate(this);
            float sinX = Mathf.Clamp(-m.M23, -1f, 1f);
            float x = MathF.Asin(sinX);
            float y, z;
            if (MathF.Abs(sinX) < 0.99999f)
            {
                y = MathF.Atan2(m.M13, m.M33);
                z = MathF.Atan2(m.M21, m.M22);
            }
            else
            {
                z = 0f;
                y = MathF.Atan2(-m.M31, m.M11);
            }
            return new Vector3(Norm360(x * Mathf.Rad2Deg), Norm360(y * Mathf.Rad2Deg), Norm360(z * Mathf.Rad2Deg));
        }
        set { this = Euler(value); }
    }

    static float Norm360(float d) { d %= 360f; if (d < 0) d += 360f; if (d > 359.9999f) d = 0; return d; }

    public static float Dot(Quaternion a, Quaternion b) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
    /// <summary>Returns the angle in degrees between two rotations.</summary>
    public static float Angle(Quaternion a, Quaternion b)
    {
        float d = MathF.Min(1f, MathF.Abs(Dot(a.normalized, b.normalized)));
        return MathF.Acos(d) * 2f * Mathf.Rad2Deg;
    }

    public Quaternion normalized { get { float m = MathF.Sqrt(x * x + y * y + z * z + w * w); return m > 1e-6f ? new Quaternion(x / m, y / m, z / m, w / m) : identity; } }
    public Quaternion Inverse() => new(-x, -y, -z, w);

    public static Quaternion Slerp(Quaternion a, Quaternion b, float t)
    {
        t = Mathf.Clamp01(t);
        float dot = Dot(a, b);
        if (dot < 0f) { b = new Quaternion(-b.x, -b.y, -b.z, -b.w); dot = -dot; }
        if (dot > 0.9995f)
        {
            var r = new Quaternion(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t);
            return r.normalized;
        }
        float theta = MathF.Acos(Mathf.Clamp(dot, -1f, 1f));
        float sinTheta = MathF.Sin(theta);
        float w1 = MathF.Sin((1f - t) * theta) / sinTheta, w2 = MathF.Sin(t * theta) / sinTheta;
        return new Quaternion(a.x * w1 + b.x * w2, a.y * w1 + b.y * w2, a.z * w1 + b.z * w2, a.w * w1 + b.w * w2);
    }

    public static Quaternion LookRotation(Vector3 forward, Vector3 upwards)
    {
        forward = forward.normalized;
        if (forward.sqrMagnitude < 1e-8f) return identity;
        Vector3 right = Vector3.Cross(upwards, forward);
        if (right.sqrMagnitude < 1e-8f) right = Vector3.Cross(MathF.Abs(forward.y) > 0.99f ? Vector3.right : Vector3.up, forward);
        right = right.normalized;
        Vector3 up = Vector3.Cross(forward, right);
        return FromRotationMatrix(right, up, forward);
    }
    public static Quaternion LookRotation(Vector3 forward) => LookRotation(forward, Vector3.up);

    public static Quaternion FromToRotation(Vector3 from, Vector3 to)
    {
        from = from.normalized; to = to.normalized;
        float d = Vector3.Dot(from, to);
        if (d >= 0.99999f) return identity;
        if (d <= -0.99999f)
        {
            Vector3 axis = Vector3.Cross(Vector3.right, from);
            if (axis.sqrMagnitude < 1e-6f) axis = Vector3.Cross(Vector3.up, from);
            return AngleAxis(180f, axis.normalized);
        }
        Vector3 c = Vector3.Cross(from, to);
        return new Quaternion(c.x, c.y, c.z, 1f + d).normalized;
    }

    public static Quaternion FromRotationMatrix(Vector3 right, Vector3 up, Vector3 forward)
    {
        // columns = right, up, forward
        float m00 = right.x, m01 = up.x, m02 = forward.x;
        float m10 = right.y, m11 = up.y, m12 = forward.y;
        float m20 = right.z, m21 = up.z, m22 = forward.z;
        float tr = m00 + m11 + m22;
        Quaternion q;
        if (tr > 0f)
        {
            float s = MathF.Sqrt(tr + 1f) * 2f;
            q = new Quaternion((m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s, 0.25f * s);
        }
        else if (m00 > m11 && m00 > m22)
        {
            float s = MathF.Sqrt(1f + m00 - m11 - m22) * 2f;
            q = new Quaternion(0.25f * s, (m01 + m10) / s, (m02 + m20) / s, (m21 - m12) / s);
        }
        else if (m11 > m22)
        {
            float s = MathF.Sqrt(1f + m11 - m00 - m22) * 2f;
            q = new Quaternion((m01 + m10) / s, 0.25f * s, (m12 + m21) / s, (m02 - m20) / s);
        }
        else
        {
            float s = MathF.Sqrt(1f + m22 - m00 - m11) * 2f;
            q = new Quaternion((m02 + m20) / s, (m12 + m21) / s, 0.25f * s, (m10 - m01) / s);
        }
        return q.normalized;
    }

    public bool Equals(Quaternion o) => x == o.x && y == o.y && z == o.z && w == o.w;
    public override bool Equals(object o) => o is Quaternion q && Equals(q);
    public override int GetHashCode() => HashCode.Combine(x, y, z, w);
    public override string ToString() => $"({x:F3}, {y:F3}, {z:F3}, {w:F3})";
}
