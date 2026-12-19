namespace Orion;

/// <summary>Unity-style scalar math helpers.</summary>
public static class Mathf
{
    public const float PI = MathF.PI;
    public const float Deg2Rad = MathF.PI / 180f;
    public const float Rad2Deg = 180f / MathF.PI;
    public const float Epsilon = 1e-6f;

    public static float Clamp(float v, float min, float max) => v < min ? min : (v > max ? max : v);
    public static int Clamp(int v, int min, int max) => v < min ? min : (v > max ? max : v);
    public static float Clamp01(float v) => v < 0 ? 0 : (v > 1 ? 1 : v);
    public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
    public static float LerpUnclamped(float a, float b, float t) => a + (b - a) * t;
    public static float InverseLerp(float a, float b, float v) => MathF.Abs(b - a) < Epsilon ? 0 : Clamp01((v - a) / (b - a));
    public static float SmoothStep(float from, float to, float t) { t = Clamp01(t); t = t * t * (3f - 2f * t); return from + (to - from) * t; }
    public static float Repeat(float t, float length) => Clamp(t - MathF.Floor(t / length) * length, 0, length);
    public static float PingPong(float t, float length) { t = Repeat(t, length * 2f); return length - MathF.Abs(t - length); }
    public static float MoveTowards(float cur, float target, float maxDelta) => MathF.Abs(target - cur) <= maxDelta ? target : cur + MathF.Sign(target - cur) * maxDelta;
    public static float Sign(float v) => v >= 0 ? 1f : -1f;
    public static bool Approximately(float a, float b) => MathF.Abs(b - a) < MathF.Max(1e-6f * MathF.Max(MathF.Abs(a), MathF.Abs(b)), Epsilon * 8f);
    public static float LerpAngle(float a, float b, float t) { float d = Repeat(b - a + 180f, 360f) - 180f; return a + d * Clamp01(t); }
    public static float Rad(float deg) => deg * Deg2Rad;
    public static float Deg(float rad) => rad * Rad2Deg;
    public static float Sqrt(float v) => MathF.Sqrt(v);
    public static float Abs(float v) => MathF.Abs(v);
    public static float Min(float a, float b) => a < b ? a : b;
    public static float Max(float a, float b) => a > b ? a : b;
    public static int Min(int a, int b) => a < b ? a : b;
    public static int Max(int a, int b) => a > b ? a : b;
    public static int FloorToInt(float v) => (int)MathF.Floor(v);
    public static int CeilToInt(float v) => (int)MathF.Ceiling(v);
    public static int RoundToInt(float v) => (int)MathF.Round(v, MidpointRounding.AwayFromZero);
    public static float Floor(float v) => MathF.Floor(v);
    public static float Ceil(float v) => MathF.Ceiling(v);
    public static float Round(float v) => MathF.Round(v, MidpointRounding.AwayFromZero);
    public static float Pow(float a, float b) => MathF.Pow(a, b);
    public static float Exp(float v) => MathF.Exp(v);
    public static float Log(float v) => MathF.Log(v);
    public static float Sin(float v) => MathF.Sin(v);
    public static float Cos(float v) => MathF.Cos(v);
    public static float Tan(float v) => MathF.Tan(v);
    public static float Atan2(float y, float x) => MathF.Atan2(y, x);
    public static float Asin(float v) => MathF.Asin(Clamp(v, -1f, 1f));
    public static float Acos(float v) => MathF.Acos(Clamp(v, -1f, 1f));
    public static float Atan(float v) => MathF.Atan(v);
}
