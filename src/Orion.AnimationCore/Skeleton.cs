namespace Orion.AnimationCore;

/// <summary>
/// Immutable skeleton description: joint names, parent indices and the rest (bind) local pose. Joints are stored in
/// depth-first pre-order; every parent index is lower than its child index, which lets model-space jobs run as a single
/// linear pass without any recursion or dependency sorting.
/// </summary>
public sealed class Skeleton
{
    public string Name { get; }
    public int JointCount { get; }
    public string[] JointNames { get; }
    public int[] Parents { get; }
    public LocalPose RestPose { get; }

    public Skeleton(string name, string[] jointNames, int[] parents, LocalPose restPose)
    {
        if (jointNames == null) throw new ArgumentNullException(nameof(jointNames));
        if (parents == null) throw new ArgumentNullException(nameof(parents));
        if (restPose == null) throw new ArgumentNullException(nameof(restPose));
        int n = jointNames.Length;
        if (parents.Length != n) throw new ArgumentException("parents length must equal jointNames length.", nameof(parents));
        if (restPose.JointCount != n) throw new ArgumentException("rest pose joint count must equal joint count.", nameof(restPose));
        for (int i = 0; i < n; i++)
        {
            if (string.IsNullOrEmpty(jointNames[i])) jointNames[i] = "Joint" + i;
            if (parents[i] < -1 || parents[i] >= i)
                throw new ArgumentException($"Parent index of joint {i} ({parents[i]}) must be -1 or an earlier joint index (pre-order skeleton).", nameof(parents));
        }
        Name = name ?? "";
        JointCount = n;
        JointNames = (string[])jointNames.Clone();
        Parents = (int[])parents.Clone();
        RestPose = new LocalPose(n);
        RestPose.CopyFrom(restPose);
    }

    public bool IsRoot(int joint) => Parents[joint] < 0;

    /// <summary>Returns the index of the first joint with the given name, or -1.</summary>
    public int FindJoint(string name)
    {
        if (string.IsNullOrEmpty(name)) return -1;
        for (int i = 0; i < JointCount; i++) if (JointNames[i] == name) return i;
        return -1;
    }

    /// <summary>Slash separated path from the skeleton root to the joint (e.g. "RootNode/RobotArmature/Bone/Body").</summary>
    public string GetJointPath(int joint)
    {
        if (joint < 0 || joint >= JointCount) throw new ArgumentOutOfRangeException(nameof(joint));
        var parts = new List<string>();
        for (int j = joint; j >= 0; j = Parents[j]) parts.Add(JointNames[j]);
        parts.Reverse();
        return string.Join("/", parts);
    }
}
