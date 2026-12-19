using System.Text;

namespace Orion.AnimationCore;

/// <summary>
/// Binary serialization of a compressed <see cref="Animation"/> (the on-disk artifact format, like baked .ozz clips).
/// Layout (little-endian): magic "ORAC", version, caller stamps (source stamp + skeleton stamp) used for cache
/// validation, clip header, then the packed key/metadata arrays. Loader validates counts and returns false on any
/// mismatch/corruption instead of throwing.
/// </summary>
public static class AnimationBinary
{
    static readonly byte[] Magic = { (byte)'O', (byte)'R', (byte)'A', (byte)'C' };
    public const int Version = 1;
    const int MaxTracks = 1 << 20;

    public static byte[] ToBytes(Animation animation, ulong sourceStamp, ulong skeletonStamp)
    {
        if (animation == null) throw new ArgumentNullException(nameof(animation));
        using var ms = new MemoryStream(1024);
        using var w = new BinaryWriter(ms, Encoding.UTF8, true);
        w.Write(Magic);
        w.Write(Version);
        w.Write(sourceStamp);
        w.Write(skeletonStamp);
        w.Write(animation.Name ?? "");
        w.Write(animation.Duration);
        w.Write(animation.FrameCount);
        w.Write(animation.MaxJoint);
        w.Write(animation.RawSizeBytes);
        int tc = animation.TrackCount;
        w.Write(tc);
        WriteInts(w, animation.TrackJoint, tc);
        for (int i = 0; i < tc; i++) w.Write((byte)animation.TrackFlags[i]);
        WriteInts(w, animation.TransOffset, tc); WriteInts(w, animation.TransFirst, tc); WriteInts(w, animation.TransLast, tc);
        WriteVec3s(w, animation.TransMin, tc); WriteVec3s(w, animation.TransScale, tc);
        WriteInts(w, animation.RotOffset, tc); WriteInts(w, animation.RotFirst, tc); WriteInts(w, animation.RotLast, tc);
        WriteUInts(w, animation.RotData);
        WriteInts(w, animation.ScaleOffset, tc); WriteInts(w, animation.ScaleFirst, tc); WriteInts(w, animation.ScaleLast, tc);
        WriteVec3s(w, animation.ScaleMin, tc); WriteVec3s(w, animation.ScaleScale, tc);
        WriteUShorts(w, animation.TransData);
        WriteUShorts(w, animation.ScaleData);
        w.Flush();
        return ms.ToArray();
    }

    public static bool TryFromBytes(byte[] data, out Animation animation, out ulong sourceStamp, out ulong skeletonStamp)
    {
        animation = null; sourceStamp = 0; skeletonStamp = 0;
        if (data == null || data.Length < 40) return false;
        try
        {
            using var ms = new MemoryStream(data, false);
            using var r = new BinaryReader(ms, Encoding.UTF8, true);
            var magic = r.ReadBytes(4);
            for (int i = 0; i < 4; i++) if (magic[i] != Magic[i]) return false;
            if (r.ReadInt32() != Version) return false;
            ulong src = r.ReadUInt64();
            ulong skel = r.ReadUInt64();
            string name = r.ReadString();
            float duration = r.ReadSingle();
            int frameCount = r.ReadInt32();
            int maxJoint = r.ReadInt32();
            long rawSize = r.ReadInt64();
            if (frameCount < 1 || frameCount > 10_000_000 || maxJoint < -1 || duration < 0f) return false;
            int tc = r.ReadInt32();
            if (tc < 0 || tc > MaxTracks) return false;
            int[] trackJoint = ReadInts(r, tc);
            var flags = new AnimationTrackFlags[tc];
            for (int i = 0; i < tc; i++) flags[i] = (AnimationTrackFlags)r.ReadByte();
            int[] transOffset = ReadInts(r, tc), transFirst = ReadInts(r, tc), transLast = ReadInts(r, tc);
            Vector3[] transMin = ReadVec3s(r, tc), transScale = ReadVec3s(r, tc);
            int[] rotOffset = ReadInts(r, tc), rotFirst = ReadInts(r, tc), rotLast = ReadInts(r, tc);
            uint[] rotData = ReadUInts(r);
            int[] scaleOffset = ReadInts(r, tc), scaleFirst = ReadInts(r, tc), scaleLast = ReadInts(r, tc);
            Vector3[] scaleMin = ReadVec3s(r, tc), scaleScale = ReadVec3s(r, tc);
            ushort[] transData = ReadUShorts(r);
            ushort[] scaleData = ReadUShorts(r);
            if (ms.Position > data.Length) return false;
            for (int i = 0; i < tc; i++)
            {
                if (trackJoint[i] < 0 || trackJoint[i] > maxJoint) return false;
                if (transOffset[i] < 0 || rotOffset[i] < 0 || scaleOffset[i] < 0) return false;
            }
            if ((transData.Length % 3) != 0 || (scaleData.Length % 3) != 0) return false;

            var anim = new Animation(name ?? "", duration, frameCount, maxJoint, rawSize,
                trackJoint, flags,
                transOffset, transFirst, transLast, transMin, transScale, transData,
                rotOffset, rotFirst, rotLast, rotData,
                scaleOffset, scaleFirst, scaleLast, scaleMin, scaleScale, scaleData);
            animation = anim; sourceStamp = src; skeletonStamp = skel;
            return true;
        }
        catch
        {
            return false;
        }
    }

    static void WriteInts(BinaryWriter w, int[] a, int count)
    {
        for (int i = 0; i < count; i++) w.Write(a != null && i < a.Length ? a[i] : 0);
    }
    static void WriteUInts(BinaryWriter w, uint[] a)
    {
        w.Write(a?.Length ?? 0);
        if (a != null) for (int i = 0; i < a.Length; i++) w.Write(a[i]);
    }
    static void WriteUShorts(BinaryWriter w, ushort[] a)
    {
        w.Write(a?.Length ?? 0);
        if (a != null) for (int i = 0; i < a.Length; i++) w.Write(a[i]);
    }
    static void WriteVec3s(BinaryWriter w, Vector3[] a, int count)
    {
        for (int i = 0; i < count; i++)
        {
            Vector3 v = a != null && i < a.Length ? a[i] : default;
            w.Write(v.x); w.Write(v.y); w.Write(v.z);
        }
    }

    static int[] ReadInts(BinaryReader r, int count)
    {
        if (count < 0 || count > MaxTracks) throw new InvalidDataException();
        var a = new int[count];
        for (int i = 0; i < count; i++) a[i] = r.ReadInt32();
        return a;
    }
    static uint[] ReadUInts(BinaryReader r)
    {
        int n = r.ReadInt32();
        if (n < 0 || n > 50_000_000) throw new InvalidDataException();
        var a = new uint[n];
        for (int i = 0; i < n; i++) a[i] = r.ReadUInt32();
        return a;
    }
    static ushort[] ReadUShorts(BinaryReader r)
    {
        int n = r.ReadInt32();
        if (n < 0 || n > 100_000_000) throw new InvalidDataException();
        var a = new ushort[n];
        for (int i = 0; i < n; i++) a[i] = r.ReadUInt16();
        return a;
    }
    static Vector3[] ReadVec3s(BinaryReader r, int count)
    {
        if (count < 0 || count > MaxTracks) throw new InvalidDataException();
        var a = new Vector3[count];
        for (int i = 0; i < count; i++) a[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        return a;
    }
}
