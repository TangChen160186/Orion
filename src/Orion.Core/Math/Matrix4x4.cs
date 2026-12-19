using System.Runtime.InteropServices;

namespace Orion;

/// <summary>
/// 4x4 matrix stored column-major (m[col*4+row]) for direct GPU upload.
/// Uses column-vector convention: v' = M * v. Translation lives in m12..m14.
/// Named elements Mrowcol follow Unity (M23 = row 2, col 3).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct Matrix4x4
{
    public float m0, m1, m2, m3;     // column 0
    public float m4, m5, m6, m7;     // column 1
    public float m8, m9, m10, m11;   // column 2
    public float m12, m13, m14, m15; // column 3 (translation in m12,m13,m14)

    public float M11 { get => m0; set => m0 = value; }
    public float M21 { get => m1; set => m1 = value; }
    public float M31 { get => m2; set => m2 = value; }
    public float M41 { get => m3; set => m3 = value; }
    public float M12 { get => m4; set => m4 = value; }
    public float M22 { get => m5; set => m5 = value; }
    public float M32 { get => m6; set => m6 = value; }
    public float M42 { get => m7; set => m7 = value; }
    public float M13 { get => m8; set => m8 = value; }
    public float M23 { get => m9; set => m9 = value; }
    public float M33 { get => m10; set => m10 = value; }
    public float M43 { get => m11; set => m11 = value; }
    public float M14 { get => m12; set => m12 = value; }
    public float M24 { get => m13; set => m13 = value; }
    public float M34 { get => m14; set => m14 = value; }
    public float M44 { get => m15; set => m15 = value; }

    public float this[int row, int col]
    {
        get => Get(row - 1, col - 1);
        set => Set(row - 1, col - 1, value);
    }

    public float Get(int row, int col)
    {
        switch (col * 4 + row)
        {
            case 0: return m0; case 1: return m1; case 2: return m2; case 3: return m3;
            case 4: return m4; case 5: return m5; case 6: return m6; case 7: return m7;
            case 8: return m8; case 9: return m9; case 10: return m10; case 11: return m11;
            case 12: return m12; case 13: return m13; case 14: return m14; default: return m15;
        }
    }
    public void Set(int row, int col, float v)
    {
        switch (col * 4 + row)
        {
            case 0: m0 = v; break; case 1: m1 = v; break; case 2: m2 = v; break; case 3: m3 = v; break;
            case 4: m4 = v; break; case 5: m5 = v; break; case 6: m6 = v; break; case 7: m7 = v; break;
            case 8: m8 = v; break; case 9: m9 = v; break; case 10: m10 = v; break; case 11: m11 = v; break;
            case 12: m12 = v; break; case 13: m13 = v; break; case 14: m14 = v; break; default: m15 = v; break;
        }
    }

    public static Matrix4x4 identity => new() { m0 = 1, m5 = 1, m10 = 1, m15 = 1 };
    public static Matrix4x4 zero => new();

    public static Matrix4x4 Translate(Vector3 t) { var r = identity; r.m12 = t.x; r.m13 = t.y; r.m14 = t.z; return r; }
    public static Matrix4x4 Scale(Vector3 s) { var r = identity; r.m0 = s.x; r.m5 = s.y; r.m10 = s.z; return r; }

    public static Matrix4x4 Rotate(Quaternion q)
    {
        float x = q.x, y = q.y, z = q.z, w = q.w;
        float xx = x * x, yy = y * y, zz = z * z;
        float xy = x * y, xz = x * z, yz = y * z;
        float wx = w * x, wy = w * y, wz = w * z;
        var r = identity;
        // column 0
        r.m0 = 1f - 2f * (yy + zz); r.m1 = 2f * (xy + wz); r.m2 = 2f * (xz - wy);
        // column 1
        r.m4 = 2f * (xy - wz); r.m5 = 1f - 2f * (xx + zz); r.m6 = 2f * (yz + wx);
        // column 2
        r.m8 = 2f * (xz + wy); r.m9 = 2f * (yz - wx); r.m10 = 1f - 2f * (xx + yy);
        return r;
    }

    public static Matrix4x4 TRS(Vector3 pos, Quaternion rot, Vector3 scale)
    {
        Matrix4x4 r = Rotate(rot);
        r.m0 *= scale.x; r.m1 *= scale.x; r.m2 *= scale.x;
        r.m4 *= scale.y; r.m5 *= scale.y; r.m6 *= scale.y;
        r.m8 *= scale.z; r.m9 *= scale.z; r.m10 *= scale.z;
        r.m12 = pos.x; r.m13 = pos.y; r.m14 = pos.z; r.m15 = 1f;
        return r;
    }

    public static Matrix4x4 operator *(Matrix4x4 a, Matrix4x4 b)
    {
        Matrix4x4 r = default;
        for (int c = 0; c < 4; c++)
        {
            float b0 = b.Get(0, c), b1 = b.Get(1, c), b2 = b.Get(2, c), b3 = b.Get(3, c);
            r.Set(0, c, a.m0 * b0 + a.m4 * b1 + a.m8 * b2 + a.m12 * b3);
            r.Set(1, c, a.m1 * b0 + a.m5 * b1 + a.m9 * b2 + a.m13 * b3);
            r.Set(2, c, a.m2 * b0 + a.m6 * b1 + a.m10 * b2 + a.m14 * b3);
            r.Set(3, c, a.m3 * b0 + a.m7 * b1 + a.m11 * b2 + a.m15 * b3);
        }
        return r;
    }

    /// <summary>Transform a point (w=1), with perspective divide skipped (returns raw xyzw).</summary>
    public Vector3 MultiplyPoint(Vector3 p)
    {
        float x = m0 * p.x + m4 * p.y + m8 * p.z + m12;
        float y = m1 * p.x + m5 * p.y + m9 * p.z + m13;
        float z = m2 * p.x + m6 * p.y + m10 * p.z + m14;
        float w = m3 * p.x + m7 * p.y + m11 * p.z + m15;
        if (MathF.Abs(w) > 1e-7f && MathF.Abs(w - 1f) > 1e-6f) { float iw = 1f / w; return new Vector3(x * iw, y * iw, z * iw); }
        return new Vector3(x, y, z);
    }
    public Vector4 MultiplyPoint4(Vector3 p, float wIn = 1f)
    {
        return new Vector4(
            m0 * p.x + m4 * p.y + m8 * p.z + m12 * wIn,
            m1 * p.x + m5 * p.y + m9 * p.z + m13 * wIn,
            m2 * p.x + m6 * p.y + m10 * p.z + m14 * wIn,
            m3 * p.x + m7 * p.y + m11 * p.z + m15 * wIn);
    }
    public Vector3 MultiplyPoint3x4(Vector3 p) => new(m0 * p.x + m4 * p.y + m8 * p.z + m12, m1 * p.x + m5 * p.y + m9 * p.z + m13, m2 * p.x + m6 * p.y + m10 * p.z + m14);
    public Vector3 MultiplyVector(Vector3 v) => new(m0 * v.x + m4 * v.y + m8 * v.z, m1 * v.x + m5 * v.y + m9 * v.z, m2 * v.x + m6 * v.y + m10 * v.z);

    public Matrix4x4 Transposed() => Transpose();
    public Matrix4x4 Transpose()
    {
        Matrix4x4 r = default;
        for (int c = 0; c < 4; c++) for (int rr = 0; rr < 4; rr++) r.Set(c, rr, Get(rr, c));
        return r;
    }

    public float Determinant()
    {
        float a00 = m0, a01 = m4, a02 = m8, a03 = m12;
        float a10 = m1, a11 = m5, a12 = m9, a13 = m13;
        float a20 = m2, a21 = m6, a22 = m10, a23 = m14;
        float a30 = m3, a31 = m7, a32 = m11, a33 = m15;
        return a00 * Det3(a11, a12, a13, a21, a22, a23, a31, a32, a33)
             - a01 * Det3(a10, a12, a13, a20, a22, a23, a30, a32, a33)
             + a02 * Det3(a10, a11, a13, a20, a21, a23, a30, a31, a33)
             - a03 * Det3(a10, a11, a12, a20, a21, a22, a30, a31, a32);
    }
    static float Det3(float a, float b, float c, float d, float e, float f, float g, float h, float i) => a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);

    public Matrix4x4 Inverse()
    {
        // Column-major -> build row-major a[row,col]
        float a00 = m0, a01 = m4, a02 = m8, a03 = m12;
        float a10 = m1, a11 = m5, a12 = m9, a13 = m13;
        float a20 = m2, a21 = m6, a22 = m10, a23 = m14;
        float a30 = m3, a31 = m7, a32 = m11, a33 = m15;
        float b00 = a00 * a11 - a01 * a10, b01 = a00 * a12 - a02 * a10, b02 = a00 * a13 - a03 * a10;
        float b03 = a01 * a12 - a02 * a11, b04 = a01 * a13 - a03 * a11, b05 = a02 * a13 - a03 * a12;
        float b06 = a20 * a31 - a21 * a30, b07 = a20 * a32 - a22 * a30, b08 = a20 * a33 - a23 * a30;
        float b09 = a21 * a32 - a22 * a31, b10 = a21 * a33 - a23 * a31, b11 = a22 * a33 - a23 * a32;
        float det = b00 * b11 - b01 * b10 + b02 * b09 + b03 * b08 - b04 * b07 + b05 * b06;
        if (MathF.Abs(det) < 1e-12f) return identity;
        float id = 1f / det;
        Matrix4x4 r = default;
        // r(row, col) = cofactor(col,row)*id  (inverse = adjugate / det)
        r.m0 = (a11 * b11 - a12 * b10 + a13 * b09) * id; r.m4 = (-a01 * b11 + a02 * b10 - a03 * b09) * id;
        r.m8 = (a31 * b05 - a32 * b04 + a33 * b03) * id; r.m12 = (-a21 * b05 + a22 * b04 - a23 * b03) * id;
        r.m1 = (-a10 * b11 + a12 * b08 - a13 * b07) * id; r.m5 = (a00 * b11 - a02 * b08 + a03 * b07) * id;
        r.m9 = (-a30 * b05 + a32 * b02 - a33 * b01) * id; r.m13 = (a20 * b05 - a22 * b02 + a23 * b01) * id;
        r.m2 = (a10 * b10 - a11 * b08 + a13 * b06) * id; r.m6 = (-a00 * b10 + a01 * b08 - a03 * b06) * id;
        r.m10 = (a30 * b04 - a31 * b02 + a33 * b00) * id; r.m14 = (-a20 * b04 + a21 * b02 - a23 * b00) * id;
        r.m3 = (-a10 * b09 + a11 * b07 - a12 * b06) * id; r.m7 = (a00 * b09 - a01 * b07 + a02 * b06) * id;
        r.m11 = (-a30 * b03 + a31 * b01 - a32 * b00) * id; r.m15 = (a20 * b03 - a21 * b01 + a22 * b00) * id;
        return r;
    }

    /// <summary>Right-handed perspective, depth range [0,1] (WebGPU / D3D convention).</summary>
    public static Matrix4x4 Perspective(float fovYRadians, float aspect, float near, float far)
    {
        float f = 1f / MathF.Tan(fovYRadians * 0.5f);
        Matrix4x4 r = default;
        r.m0 = f / aspect; r.m5 = f;
        r.m10 = far / (near - far);
        r.m11 = -1f;
        r.m14 = far * near / (near - far);
        return r;
    }

    /// <summary>Right-handed orthographic projection, depth range [0,1].</summary>
    public static Matrix4x4 Ortho(float left, float right, float bottom, float top, float near, float far)
    {
        Matrix4x4 r = identity;
        r.m0 = 2f / (right - left);
        r.m5 = 2f / (top - bottom);
        r.m10 = 1f / (near - far);
        r.m12 = (left + right) / (left - right);
        r.m13 = (bottom + top) / (bottom - top);
        r.m14 = near / (near - far);
        return r;
    }
    public static Matrix4x4 Ortho(float size, float aspect, float near, float far) => Ortho(-size * aspect, size * aspect, -size, size, near, far);

    public static Matrix4x4 LookAt(Vector3 eye, Vector3 target, Vector3 up)
    {
        Vector3 f = (target - eye).normalized;
        Vector3 r = Vector3.Cross(up, f).normalized;
        if (r.sqrMagnitude < 1e-8f) r = Vector3.Cross(MathF.Abs(f.y) > 0.99f ? Vector3.right : Vector3.up, f).normalized;
        Vector3 u = Vector3.Cross(f, r);
        Matrix4x4 m = identity;
        m.m0 = r.x; m.m1 = u.x; m.m2 = -f.x;
        m.m4 = r.y; m.m5 = u.y; m.m6 = -f.y;
        m.m8 = r.z; m.m9 = u.z; m.m10 = -f.z;
        m.m12 = -Vector3.Dot(r, eye); m.m13 = -Vector3.Dot(u, eye); m.m14 = Vector3.Dot(f, eye);
        return m;
    }

    public Vector3 translation => new(m12, m13, m14);
    public Vector3 lossyScale => new(new Vector3(m0, m1, m2).magnitude, new Vector3(m4, m5, m6).magnitude, new Vector3(m8, m9, m10).magnitude);
    public Quaternion rotation => Quaternion.LookRotation(new Vector3(m8, m9, m10), new Vector3(m4, m5, m6));
    public Vector3 forward => new Vector3(m8, m9, m10).normalized;
    public Vector3 up => new Vector3(m4, m5, m6).normalized;
    public Vector3 right => new Vector3(m0, m1, m2).normalized;

    public override string ToString() => $"[[{M11:F2} {M12:F2} {M13:F2} {M14:F2}] [{M21:F2} {M22:F2} {M23:F2} {M24:F2}] [{M31:F2} {M32:F2} {M33:F2} {M34:F2}] [{M41:F2} {M42:F2} {M43:F2} {M44:F2}]]";
}
