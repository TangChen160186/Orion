namespace Orion.AnimationCore;

/// <summary>
/// Packs a unit quaternion into 32 bits using the classic smallest-three encoding: the largest component is omitted
/// (reconstructed from the unit length constraint) and the other three are stored as 10-bit fixed point values in
/// [-1/sqrt(2), +1/sqrt(2)]. 2 bits select which component was omitted. Max component error is ~0.0007 (~0.08 degrees
/// of rotation error), and a rotation key costs 4 bytes instead of 16.
/// </summary>
public static class QuaternionCodec
{
    public const int BitsPerComponent = 10;
    const int MaxQ = (1 << BitsPerComponent) - 1;
    const float R = 0.70710678118654752f;       // 1 / sqrt(2)
    const float InvTwoR = 0.70710678118654752f;  // 1 / (2 * R)
    const float DecodeStep = (2f * R) / MaxQ;

    public static uint Encode(Quaternion q)
    {
        q = q.normalized;
        float x = q.x, y = q.y, z = q.z, w = q.w;
        int idx = 0; float max = MathF.Abs(x);
        float ay = MathF.Abs(y); if (ay > max) { max = ay; idx = 1; }
        float az = MathF.Abs(z); if (az > max) { max = az; idx = 2; }
        float aw = MathF.Abs(w); if (aw > max) { idx = 3; }
        float largest = idx == 0 ? x : idx == 1 ? y : idx == 2 ? z : w;
        if (largest < 0f) { x = -x; y = -y; z = -z; w = -w; }
        float c0, c1, c2;
        switch (idx)
        {
            case 0: c0 = y; c1 = z; c2 = w; break;
            case 1: c0 = x; c1 = z; c2 = w; break;
            case 2: c0 = x; c1 = y; c2 = w; break;
            default: c0 = x; c1 = y; c2 = z; break;
        }
        uint a = Quantize(c0), b = Quantize(c1), c = Quantize(c2);
        return a | (b << BitsPerComponent) | (c << (BitsPerComponent * 2)) | ((uint)idx << 30);
    }

    static uint Quantize(float v)
    {
        int i = (int)MathF.Round((v + R) * InvTwoR * MaxQ);
        if (i < 0) i = 0; else if (i > MaxQ) i = MaxQ;
        return (uint)i;
    }

    public static Quaternion Decode(uint bits)
    {
        int idx = (int)(bits >> 30);
        float c0 = ((bits & MaxQ) * DecodeStep) - R;
        float c1 = (((bits >> BitsPerComponent) & MaxQ) * DecodeStep) - R;
        float c2 = (((bits >> (BitsPerComponent * 2)) & MaxQ) * DecodeStep) - R;
        float sum = c0 * c0 + c1 * c1 + c2 * c2;
        float c3 = sum < 1f ? MathF.Sqrt(1f - sum) : 0f;
        Quaternion q = idx switch
        {
            0 => new Quaternion(c3, c0, c1, c2),
            1 => new Quaternion(c0, c3, c1, c2),
            2 => new Quaternion(c0, c1, c3, c2),
            _ => new Quaternion(c0, c1, c2, c3),
        };
        return q.normalized;
    }
}
