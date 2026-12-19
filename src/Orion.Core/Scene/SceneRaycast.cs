namespace Orion;

public struct SceneRaycastHit
{
    public GameObject GameObject;
    public Vector3 Point;
    public Vector3 Normal;
    public float Distance;
}

/// <summary>
/// Lightweight analytical raycast against active scene colliders (BoxCollider as oriented box, SphereCollider, and
/// CapsuleCollider as its bounding box). It works in edit mode without a physics simulation, which makes it suitable for
/// animation ground probes (see FootGrounderConstraint), editor previews and gameplay queries that do not need full
/// physics fidelity. MeshCollider is ignored.
/// </summary>
public static class SceneRaycast
{
    public static bool Raycast(Scene scene, Vector3 origin, Vector3 direction, float maxDistance, out SceneRaycastHit hit, GameObject ignore = null, int layerMask = ~0)
    {
        hit = default;
        if (scene == null || maxDistance <= 0f) return false;
        float dLen = direction.magnitude;
        if (dLen < 1e-8f) return false;
        Vector3 dir = direction / dLen;
        float bestT = maxDistance;
        bool found = false;
        SceneRaycastHit best = default;

        foreach (var go in scene.AllGameObjects())
        {
            if (go == null || go.IsDestroyed || !go.ActiveInHierarchy) continue;
            if ((layerMask & (1 << go.Layer)) == 0) continue;
            if (ignore != null && IsSelfOrDescendant(go, ignore)) continue;
            if (go.GetComponent<BoxCollider>() == null && go.GetComponent<SphereCollider>() == null && go.GetComponent<CapsuleCollider>() == null) continue;

            var inv = go.Transform.WorldToLocalMatrix;
            Vector3 lo = inv.MultiplyPoint3x4(origin);
            Vector3 ld = inv.MultiplyVector(dir);
            var rot = go.Transform.Rotation;

            foreach (var c in go.Components)
            {
                if (c is not Collider col) continue;
                Vector3 localOrigin = lo - col.Center;
                Vector3 localNormal;
                float t;
                bool hitSomething;
                switch (col)
                {
                    case BoxCollider bc:
                        hitSomething = RayBox(localOrigin, ld, bc.Size * 0.5f, out t, out localNormal);
                        break;
                    case SphereCollider sc:
                        hitSomething = RaySphere(localOrigin, ld, sc.Radius, out t, out localNormal);
                        break;
                    case CapsuleCollider cc:
                        hitSomething = RayBox(localOrigin, ld, new Vector3(cc.Radius, cc.Height * 0.5f, cc.Radius), out t, out localNormal);
                        break;
                    default:
                        continue;
                }
                if (!hitSomething || t < 0f || t > bestT) continue;
                bestT = t;
                found = true;
                best = new SceneRaycastHit
                {
                    GameObject = go,
                    Distance = t,
                    Point = origin + dir * t,
                    Normal = (rot * localNormal).normalized,
                };
            }
        }
        if (found) hit = best;
        return found;
    }

    static bool IsSelfOrDescendant(GameObject go, GameObject ancestor)
    {
        for (var t = go.Transform; t != null; t = t.Parent)
            if (t == ancestor.Transform) return true;
        return false;
    }

    static bool RayBox(Vector3 o, Vector3 d, Vector3 half, out float tHit, out Vector3 normal)
    {
        float tmin = 0f, tmax = float.MaxValue;
        tHit = 0f; normal = new Vector3(0f, 1f, 0f);
        int hitAxis = -1; float hitSign = 0f;
        for (int axis = 0; axis < 3; axis++)
        {
            float oa = axis == 0 ? o.x : axis == 1 ? o.y : o.z;
            float da = axis == 0 ? d.x : axis == 1 ? d.y : d.z;
            float h = axis == 0 ? half.x : axis == 1 ? half.y : half.z;
            if (MathF.Abs(da) < 1e-8f)
            {
                if (oa < -h || oa > h) return false;
                continue;
            }
            float t1 = (-h - oa) / da;
            float t2 = (h - oa) / da;
            float sign = -1f;
            if (t1 > t2) { (t1, t2) = (t2, t1); sign = 1f; }
            if (t1 > tmin) { tmin = t1; hitAxis = axis; hitSign = sign; }
            if (t2 < tmax) tmax = t2;
            if (tmin > tmax) return false;
        }
        if (hitAxis < 0) return false; // ray parallel to all slabs inside the box
        tHit = tmin;
        normal = hitAxis == 0 ? new Vector3(hitSign, 0f, 0f) : hitAxis == 1 ? new Vector3(0f, hitSign, 0f) : new Vector3(0f, 0f, hitSign);
        return true;
    }

    static bool RaySphere(Vector3 o, Vector3 d, float radius, out float tHit, out Vector3 normal)
    {
        tHit = 0f; normal = Vector3.up;
        float a = Vector3.Dot(d, d);
        if (a < 1e-12f) return false;
        float b = Vector3.Dot(o, d);
        float c = Vector3.Dot(o, o) - radius * radius;
        float disc = b * b - a * c;
        if (disc < 0f) return false;
        float sq = MathF.Sqrt(disc);
        float t = (-b - sq) / a;
        if (t < 0f) t = (-b + sq) / a;
        if (t < 0f) return false;
        tHit = t;
        normal = (o + d * t).normalized;
        return true;
    }
}
