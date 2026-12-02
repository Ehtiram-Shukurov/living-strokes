using System.Collections.Generic;
using UnityEngine;

// CPU baseline for the performance comparison.
// Does exactly what LivingStroke_GPU.shader does in its vertex stage, but in C# every frame,
// then uploads the vertices with Mesh.SetVertices. Used only for measurements, never in the normal app.
public class GesturePlaybackCPU : MonoBehaviour
{
    public float Speed;

    class Target
    {
        public Mesh mesh;
        public Vector3[] original;
        public float[] u;
        public Vector3[] work;
        public Vector3[] normals, workNormals, fromCenter, tangents;
    }

    float length;
    Vector3[] offsets;
    Quaternion[] rotations;
    Vector3 pivot;
    float density, power, amplitude;
    int envelopeMode;
    bool rigid;
    bool pingPong;
    float grabU = 1f;
    bool pinFar = true;
    Vector3[] shake;   // frame-major, StrokeShaker.Nodes per frame
    int shakeFrames;
    Vector3[] follow;  // follow-through, frame-major, FollowThrough.Points per frame (null = plain Rope)
    int followFrames;
    float[] thin;      // stretch per point per frame (null = none)
    readonly List<Target> targets = new List<Target>();

    public void Init(Vector3[] gestureOffsets, float density, float power, int envelopeMode, float speed, float amplitude,
                     bool rigid = false, Quaternion[] rotations = null, Vector3 pivot = default, bool pingPong = false)
    {
        this.pingPong = pingPong;
        offsets = gestureOffsets;
        this.density = density;
        this.power = power;
        this.envelopeMode = envelopeMode;
        this.amplitude = amplitude;
        this.rigid = rigid;
        this.rotations = rotations;
        this.pivot = pivot;
        Speed = speed;
        Rebind();
    }

    public void SetGrab(float u, bool pin)
    {
        grabU = u;
        pinFar = pin;
    }

    public void SetShake(Vector3[] data, int frames)
    {
        shake = data;
        shakeFrames = frames;
    }

    public void SetFollow(Vector3[] data, int frames, float[] stretchThin = null)
    {
        follow = data;
        followFrames = frames;
        thin = data != null ? stretchThin : null;
    }

    // Same as the shader's StretchAt: bilinear in the stretch values.
    public static float StretchAt(float[] thin, int frames, float u, float time)
    {
        if (thin == null) return 0f;
        int points = FollowThrough.Points;
        float px = Mathf.Clamp01(u) * (points - 1);
        int x0 = Mathf.Min(Mathf.FloorToInt(px), points - 2);
        float fx = px - x0;
        float py = (time - Mathf.Floor(time)) * frames;
        int y0 = Mathf.FloorToInt(py);
        float fy = py - y0;
        int ya = ((y0 % frames) + frames) % frames;
        int yb = (ya + 1) % frames;
        float a = Mathf.Lerp(thin[ya * points + x0], thin[ya * points + x0 + 1], fx);
        float b = Mathf.Lerp(thin[yb * points + x0], thin[yb * points + x0 + 1], fx);
        return Mathf.Lerp(a, b, fy);
    }

    public void SetShape(float newDensity, float newPower, int newEnvelopeMode, float newAmplitude, bool newRigid = false)
    {
        density = newDensity;
        power = newPower;
        envelopeMode = newEnvelopeMode;
        amplitude = newAmplitude;
        rigid = newRigid;
    }

    // Call again if the meshes were replaced (for example after cloning a stroke).
    public void Rebind()
    {
        targets.Clear();
        var playback = GetComponent<GesturePlayback>();
        length = playback != null ? playback.StrokeLength : 0f;
        foreach (var filter in GetComponentsInChildren<MeshFilter>())
        {
            Mesh mesh = filter.mesh;
            Vector3[] verts = mesh.vertices;
            Vector2[] uvs = mesh.uv;
            var t = new Target { mesh = mesh, original = verts, work = new Vector3[verts.Length], u = new float[verts.Length] };
            for (int i = 0; i < verts.Length; i++)
                t.u[i] = i < uvs.Length ? uvs[i].x : 0f;
            var fromCenter = new List<Vector3>();
            var tangents = new List<Vector3>();
            mesh.GetUVs(1, fromCenter);
            mesh.GetUVs(2, tangents);
            t.normals = mesh.normals;
            t.workNormals = new Vector3[verts.Length];
            bool canBend = fromCenter.Count == verts.Length && tangents.Count == verts.Length && t.normals.Length == verts.Length;
            t.fromCenter = canBend ? fromCenter.ToArray() : null;
            t.tangents = canBend ? tangents.ToArray() : null;
            mesh.MarkDynamic();
            targets.Add(t);
        }
    }

    void Update()
    {
        if (offsets == null) return;
        // Same clock as the shader.
        var playback = GetComponent<GesturePlayback>();
        float time = playback != null ? playback.PlaybackPhase : Time.time * Speed;
        if (shake != null && shakeFrames > 0)
        {
            foreach (var t in targets)
            {
                for (int i = 0; i < t.original.Length; i++)
                    t.work[i] = t.original[i] + SampleShake(shake, shakeFrames, t.u[i], time);
                t.mesh.SetVertices(t.work);
            }
            return;
        }
        if (rigid && rotations != null && rotations.Length > 0)
        {
            Quaternion q = SampleQuat(rotations, time, pingPong);
            foreach (var t in targets)
            {
                for (int i = 0; i < t.original.Length; i++)
                    t.work[i] = pivot + q * (t.original[i] - pivot);
                t.mesh.SetVertices(t.work);
                if (t.tangents != null)
                {
                    for (int i = 0; i < t.normals.Length; i++) t.workNormals[i] = q * t.normals[i];
                    t.mesh.SetNormals(t.workNormals);
                }
            }
            return;
        }
        foreach (var t in targets)
        {
            if (t.tangents == null || length <= 0f)
            {
                for (int i = 0; i < t.original.Length; i++)
                    t.work[i] = t.original[i] + (follow != null ? SampleFollow(follow, followFrames, t.u[i], time)
                        : Displacement(offsets, t.u[i], time, density, power, envelopeMode, amplitude, pingPong, grabU, pinFar));
                t.mesh.SetVertices(t.work);
                continue;
            }
            // The motion and tilt are the same for a whole ring, so work them out once per ring (the shader does it
            // per vertex). This keeps the CPU side a fair baseline rather than a slow one.
            float lastU = -1f;
            Vector3 d = Vector3.zero, k = Vector3.zero;
            float c = 1f, e = 0f;
            for (int i = 0; i < t.original.Length; i++)
            {
                if (t.u[i] != lastU)
                {
                    lastU = t.u[i];
                    RingMotion(offsets, lastU, time, density, power, envelopeMode, amplitude, pingPong, grabU, pinFar,
                               length, t.tangents[i], out d, out k, out c, follow, followFrames);
                    e = StretchAt(thin, followFrames, lastU, time);
                }
                Vector3 center = t.original[i] - t.fromCenter[i] + d;
                t.work[i] = center + Tilt(t.fromCenter[i], k, c) / Mathf.Sqrt(1f + e);
                t.workNormals[i] = Tilt(t.normals[i], k, c);
            }
            t.mesh.SetVertices(t.work);
            t.mesh.SetNormals(t.workNormals);
        }
    }

    // Same as the shader: where the centerline point at u moves, and the tilt (axis * sin = k, cos = c) of its ring.
    public static void RingMotion(Vector3[] offsets, float u, float time, float density, float power, int envelopeMode,
                                  float amplitude, bool pingPong, float grabU, bool pinFar, float length, Vector3 tangent,
                                  out Vector3 d, out Vector3 k, out float c, Vector3[] follow = null, int followFrames = 0)
    {
        System.Func<float, Vector3> at = uu => follow != null ? SampleFollow(follow, followFrames, uu, time)
            : Displacement(offsets, uu, time, density, power, envelopeMode, amplitude, pingPong, grabU, pinFar);
        d = at(u);
        k = Vector3.zero;
        c = 1f;
        if (length <= 0f || tangent.sqrMagnitude <= 0.5f) return;
        float u0 = Mathf.Max(u - 0.02f, 0f), u1 = Mathf.Min(u + 0.02f, 1f);
        Vector3 slope = (at(u1) - at(u0)) / ((u1 - u0) * length);
        float along = Vector3.Dot(slope, tangent);
        Vector3 bent = (tangent * Mathf.Max(1f + along, 0.25f) + (slope - tangent * along)).normalized;
        k = Vector3.Cross(tangent, bent);
        c = Vector3.Dot(tangent, bent);
    }

    // Same as the shader's FollowAt: bilinear between points (clamped) and moments (wrapping), meters.
    public static Vector3 SampleFollow(Vector3[] data, int frames, float u, float time)
    {
        int points = FollowThrough.Points;
        float px = Mathf.Clamp01(u) * (points - 1);
        int x0 = Mathf.Min(Mathf.FloorToInt(px), points - 2);
        float fx = px - x0;
        float py = (time - Mathf.Floor(time)) * frames;
        int y0 = Mathf.FloorToInt(py);
        float fy = py - y0;
        int ya = ((y0 % frames) + frames) % frames;
        int yb = (ya + 1) % frames;
        Vector3 a = Vector3.Lerp(data[ya * points + x0], data[ya * points + x0 + 1], fx);
        Vector3 b = Vector3.Lerp(data[yb * points + x0], data[yb * points + x0 + 1], fx);
        return Vector3.Lerp(a, b, fy);
    }

    public static Vector3 Tilt(Vector3 v, Vector3 k, float c)
    {
        return v * c + Vector3.Cross(k, v) + k * (Vector3.Dot(k, v) / (1f + c));
    }

    // Same formula as the vertex shader (non rigid styles). timeOffset = time * speed. Also used by the exporter.
    public static Vector3 Displacement(Vector3[] offsets, float u, float timeOffset, float density, float power, int envelopeMode, float amplitude,
                                       bool pingPong = false, float grabU = 1f, bool pinFar = true)
    {
        Timing(u, density, power, envelopeMode, grabU, pinFar, out float delay, out float envelope);
        return SampleSequence(offsets, timeOffset - delay, pingPong) * (envelope * amplitude);
    }

    // For the point at u: how far behind (in loops) it plays the recording, and how strongly.
    public static void Timing(float u, float density, float power, int envelopeMode, float grabU, bool pinFar,
                              out float delay, out float envelope)
    {
        float ua;   // distance from the anchor or grab point, 0 to 1
        if (envelopeMode >= 7)
        {
            float dd = Mathf.Abs(u - grabU);
            ua = Mathf.Clamp01(Mathf.Min(dd, 1f - dd) * 2f);
        }
        else if (envelopeMode == 6)
        {
            ua = Mathf.Clamp01(Mathf.Abs(u - grabU) / Mathf.Max(Mathf.Max(grabU, 1f - grabU), 0.0001f));
        }
        else
        {
            ua = envelopeMode >= 5 ? 1f - Mathf.Abs(2f * u - 1f) : (envelopeMode == 4 ? 1f - u : u);
        }
        delay = Mathf.Pow(Mathf.Max(ua, 0.00001f), power) * density;
        float half = 0.75f + Mathf.Sin(u * 3.14159f) * 0.25f;
        float anchored = Mathf.Sin(u * 3.14159f);
        envelope = envelopeMode >= 6 ? (pinFar ? 1f - ua : 1f)
                       : (envelopeMode >= 3 ? ua : (envelopeMode == 2 ? 1f : (envelopeMode == 1 ? anchored : half)));
    }

    static float Frac(float x) { return x - Mathf.Floor(x); }

    // Same as the shader's shake lookup: bilinear between stroke points (clamped) and frames (wrapping).
    public static Vector3 SampleShake(Vector3[] data, int frames, float u, float time)
    {
        int nodes = StrokeShaker.Nodes;
        float px = Mathf.Clamp01(u) * (nodes - 1);
        int x0 = Mathf.Min(Mathf.FloorToInt(px), nodes - 2);
        float fx = px - x0;
        float py = Frac(time) * frames - 0.5f;
        int y0 = Mathf.FloorToInt(py);
        float fy = py - y0;
        int ya = ((y0 % frames) + frames) % frames;
        int yb = (ya + 1) % frames;
        Vector3 a = Vector3.Lerp(data[ya * nodes + x0], data[ya * nodes + x0 + 1], fx);
        Vector3 b = Vector3.Lerp(data[yb * nodes + x0], data[yb * nodes + x0 + 1], fx);
        return Vector3.Lerp(a, b, fy);
    }

    // Matches a 1D texture with Repeat wrap and Bilinear filtering (texel centers at (i + 0.5) / n).
    static Vector3 SampleRepeatBilinear(Vector3[] data, float s)
    {
        int n = data.Length;
        float x = s * n - 0.5f;
        int i0 = Mathf.FloorToInt(x);
        float f = x - i0;
        int a = ((i0 % n) + n) % n;
        int b = (a + 1) % n;
        return Vector3.Lerp(data[a], data[b], f);
    }

    // Loop: wrap around. Back and forth: 0 to 1 then 1 to 0, between the first and last sample (same as the shader).
    public static Vector3 SampleSequence(Vector3[] data, float x, bool pingPong)
    {
        if (!pingPong) return SampleRepeatBilinear(data, Frac(x));
        int n = data.Length;
        float s = 1f - Mathf.Abs(2f * Frac(x) - 1f);
        float xi = s * (n - 1);
        int i0 = Mathf.Clamp(Mathf.FloorToInt(xi), 0, n - 1);
        int i1 = Mathf.Min(i0 + 1, n - 1);
        return Vector3.Lerp(data[i0], data[i1], xi - i0);
    }

    // Same as the shader: blend the two nearest stored rotations component by component, then normalize.
    // x is loop time (any value); it is wrapped or bounced depending on pingPong.
    public static Quaternion SampleQuat(Quaternion[] data, float x, bool pingPong = false)
    {
        int n = data.Length;
        if (n == 0) return Quaternion.identity;
        int a, b;
        float f;
        if (pingPong)
        {
            float s = 1f - Mathf.Abs(2f * Frac(x) - 1f);
            float xi = s * (n - 1);
            a = Mathf.Clamp(Mathf.FloorToInt(xi), 0, n - 1);
            b = Mathf.Min(a + 1, n - 1);
            f = xi - a;
        }
        else
        {
            float xs = Frac(x) * n - 0.5f;
            int i0 = Mathf.FloorToInt(xs);
            f = xs - i0;
            a = ((i0 % n) + n) % n;
            b = (a + 1) % n;
        }
        Quaternion qa = data[a], qb = data[b];
        var q = new Quaternion(Mathf.Lerp(qa.x, qb.x, f), Mathf.Lerp(qa.y, qb.y, f), Mathf.Lerp(qa.z, qb.z, f), Mathf.Lerp(qa.w, qb.w, f));
        float len = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
        return len > 1e-6f ? new Quaternion(q.x / len, q.y / len, q.z / len, q.w / len) : Quaternion.identity;
    }
}
