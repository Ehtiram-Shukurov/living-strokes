using System.Collections.Generic;
using UnityEngine;

// Grab and shake.
// While the trigger is held, the point of the stroke nearest the hand follows the hand, and the rest of the stroke
// responds like a flexible wire that remembers its drawn shape: it lags, swings, overshoots and springs back.
// After the trigger is released the stroke settles. Every frame is recorded, and Bake() turns the recording into a
// looping animation (one displacement per stroke point per frame) that the shader plays back.
//
// The stroke is simulated with position based dynamics on a fixed number of points along it:
// keep segment lengths (does not stretch), keep the distance to the point after next (keeps the bends), keep its drawn
// shape around its current center (shape matching, so it moves as a whole instead of denting), and a weak pull back to
// where it was drawn (so it comes home). Damping makes it settle.
public class StrokeShaker : MonoBehaviour
{
    public const int Nodes = 32;

    public static float ShapeKeep = 0.06f;     // per substep: keep the drawn shape around the moving center. Higher = stiffer
    public static float ShapeMemory = 0.006f;  // per substep: pull back to where it was drawn. Higher = comes home faster
    public static float BendStiffness = 0.8f;  // 0 = bends freely, 1 = keeps its bends
    public static float Damping = 0.985f;      // per substep. Lower = settles sooner
    public static int Substeps = 6;
    public static float MaxSettleSeconds = 1.5f;

    Vector3[] rest, x, prev;
    Vector3 restCenter;
    float[] segLen, skipLen;
    float closeLen;
    bool closed;
    int grab = -1;
    bool holding;
    Vector3 handStartLocal;
    Vector3 grabFrom;

    readonly List<Vector3[]> frames = new List<Vector3[]>();
    readonly List<float> times = new List<float>();
    float clock;

    // Live display on the stroke mesh (CPU, this stroke only, while recording).
    class Target { public Mesh mesh; public Vector3[] original; public float[] u; public Vector3[] work; }
    readonly List<Target> targets = new List<Target>();
    bool display;
    GameObject marker;

    public int GrabNode { get { return grab; } }
    public float Duration { get { return clock; } }

    // ---------- setup ----------

    public void Begin(Vector3 handWorld, bool showOnMesh = true)
    {
        display = showOnMesh;
        BuildNodes();
        Vector3 handLocal = transform.InverseTransformPoint(handWorld);
        handStartLocal = handLocal;
        float best = float.MaxValue;
        for (int i = 0; i < Nodes; i++)
        {
            float d = (rest[i] - handLocal).sqrMagnitude;
            if (d < best) { best = d; grab = i; }
        }
        holding = true;
        clock = 0f;
        frames.Clear();
        times.Clear();
        Record();

        targets.Clear();
        if (display)
        {
            foreach (var f in GetComponentsInChildren<MeshFilter>())
            {
                Mesh m = f.mesh;
                var verts = m.vertices;
                var uvs = m.uv;
                var t = new Target { mesh = m, original = verts, work = new Vector3[verts.Length], u = new float[verts.Length] };
                for (int i = 0; i < verts.Length; i++) t.u[i] = i < uvs.Length ? uvs[i].x : 0f;
                m.MarkDynamic();
                targets.Add(t);
            }
            marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            marker.name = "GrabMarker";
            var col = marker.GetComponent<Collider>();
            if (col != null) Destroy(col);
            var mat = new Material(Shader.Find("Sprites/Default"));
            mat.color = new Color(0.3f, 0.9f, 1f, 0.9f);
            marker.GetComponent<MeshRenderer>().material = mat;
            marker.transform.localScale = Vector3.one * 0.03f;
            UpdateDisplay();
        }
    }

    // Points evenly spaced along the stroke's centerline (stroke space).
    void BuildNodes()
    {
        var pts = new List<Vector3>();
        var info = GetComponent<StrokeInfo>();
        if (info != null && info.centerline.Count >= 2)
        {
            pts.AddRange(info.centerline);
            closed = info.closed;
        }
        else
        {
            var mf = GetComponentInChildren<MeshFilter>();
            var v = mf != null ? mf.sharedMesh.vertices : new Vector3[0];
            for (int i = 0; i + 1 < v.Length; i += 2) pts.Add((v[i] + v[i + 1]) * 0.5f);
            if (pts.Count < 2) { pts.Add(Vector3.zero); pts.Add(Vector3.right * 0.1f); }
        }

        var cum = new float[pts.Count];
        for (int i = 1; i < pts.Count; i++) cum[i] = cum[i - 1] + Vector3.Distance(pts[i], pts[i - 1]);
        float total = Mathf.Max(cum[pts.Count - 1], 1e-4f);

        rest = new Vector3[Nodes];
        int seg = 0;
        for (int k = 0; k < Nodes; k++)
        {
            float target = total * k / (Nodes - 1);
            while (seg < pts.Count - 2 && cum[seg + 1] < target) seg++;
            float span = cum[seg + 1] - cum[seg];
            float f = span > 1e-6f ? (target - cum[seg]) / span : 0f;
            rest[k] = Vector3.Lerp(pts[seg], pts[seg + 1], Mathf.Clamp01(f));
        }
        x = (Vector3[])rest.Clone();
        prev = (Vector3[])rest.Clone();
        restCenter = Vector3.zero;
        foreach (var r in rest) restCenter += r;
        restCenter /= Nodes;
        segLen = new float[Nodes - 1];
        for (int i = 0; i < Nodes - 1; i++) segLen[i] = Vector3.Distance(rest[i], rest[i + 1]);
        skipLen = new float[Nodes - 2];
        for (int i = 0; i < Nodes - 2; i++) skipLen[i] = Vector3.Distance(rest[i], rest[i + 2]);
        closeLen = Vector3.Distance(rest[Nodes - 1], rest[0]);
    }

    // ---------- simulation ----------

    // While holding: the grabbed point follows the hand.
    public void Step(Vector3 handWorld, float dt)
    {
        if (!holding || !StrokeInfo.Finite(handWorld)) return;
        Vector3 target = rest[grab] + (transform.InverseTransformPoint(handWorld) - handStartLocal);
        grabFrom = x[grab];
        Simulate(target);
        clock += dt;
        Record();
        if (display) UpdateDisplay();
    }

    public void Release()
    {
        holding = false;
        if (marker != null) Destroy(marker);
    }

    // After release: let it swing out. Returns true once it has settled.
    public bool StepFree(float dt)
    {
        Simulate(Vector3.zero);
        clock += dt;
        Record();
        if (display) UpdateDisplay();
        float maxOff = 0f, maxVel = 0f;
        for (int i = 0; i < Nodes; i++)
        {
            maxOff = Mathf.Max(maxOff, (x[i] - rest[i]).magnitude);
            maxVel = Mathf.Max(maxVel, (x[i] - prev[i]).magnitude);
        }
        return maxOff < 0.002f && maxVel < 0.0003f;
    }

    float InvMass(int i) { return holding && i == grab ? 0f : 1f; }

    void Simulate(Vector3 grabTarget)
    {
        int steps = Mathf.Max(1, Substeps);
        for (int s = 0; s < steps; s++)
        {
            for (int i = 0; i < Nodes; i++)
            {
                if (holding && i == grab) continue;
                Vector3 v = (x[i] - prev[i]) * Damping;
                prev[i] = x[i];
                x[i] += v;
            }
            if (holding)
            {
                prev[grab] = x[grab];
                x[grab] = Vector3.Lerp(grabFrom, grabTarget, (s + 1f) / steps);
            }
            // Shape matching (translation only): each point is pulled toward its drawn place relative to the current center.
            Vector3 center = Vector3.zero;
            for (int i = 0; i < Nodes; i++) center += x[i];
            center /= Nodes;
            Vector3 shift = center - restCenter;
            for (int i = 0; i < Nodes; i++)
            {
                if (InvMass(i) <= 0f) continue;
                x[i] += (rest[i] + shift - x[i]) * ShapeKeep;
                x[i] += (rest[i] - x[i]) * ShapeMemory;
            }
            for (int it = 0; it < 2; it++)
            {
                for (int j = 0; j < Nodes - 1; j++) Keep(j, j + 1, segLen[j], 1f);
                if (closed) Keep(Nodes - 1, 0, closeLen, 1f);
                for (int j = 0; j < Nodes - 2; j++) Keep(j, j + 2, skipLen[j], BendStiffness);
            }
        }
    }

    void Keep(int a, int b, float length, float k)
    {
        Vector3 d = x[b] - x[a];
        float len = d.magnitude;
        if (len < 1e-7f) return;
        float wa = InvMass(a), wb = InvMass(b);
        float sum = wa + wb;
        if (sum <= 0f) return;
        Vector3 corr = d * ((len - length) / len * k);
        x[a] += corr * (wa / sum);
        x[b] -= corr * (wb / sum);
    }

    void Record()
    {
        var f = new Vector3[Nodes];
        for (int i = 0; i < Nodes; i++) f[i] = x[i] - rest[i];
        frames.Add(f);
        times.Add(clock);
    }

    // ---------- display ----------

    static Vector3 NodeDisplacement(Vector3[] disp, float u)
    {
        float p = Mathf.Clamp01(u) * (Nodes - 1);
        int i0 = Mathf.Min(Mathf.FloorToInt(p), Nodes - 2);
        return Vector3.Lerp(disp[i0], disp[i0 + 1], p - i0);
    }

    void UpdateDisplay()
    {
        var disp = frames[frames.Count - 1];
        foreach (var t in targets)
        {
            for (int i = 0; i < t.original.Length; i++) t.work[i] = t.original[i] + NodeDisplacement(disp, t.u[i]);
            t.mesh.SetVertices(t.work);
        }
        if (marker != null) marker.transform.position = transform.TransformPoint(x[grab]);
    }

    // Puts the mesh back the way it was drawn.
    public void End()
    {
        foreach (var t in targets)
        {
            if (t.mesh == null) continue;
            t.mesh.SetVertices(t.original);
            t.mesh.RecalculateBounds();
        }
        targets.Clear();
        if (marker != null) Destroy(marker);
    }

    void OnDestroy() { End(); }

    // ---------- bake ----------

    // Evenly timed frames of point displacements (stroke space), frame-major: data[frame * Nodes + node].
    // The last frames are blended into the first so the loop joins without a jump.
    public Vector3[] Bake(int frameCount, out float duration)
    {
        duration = Mathf.Max(clock, 0.1f);
        var data = new Vector3[frameCount * Nodes];
        int seg = 0;
        for (int f = 0; f < frameCount; f++)
        {
            float t = duration * f / frameCount;
            while (seg < times.Count - 2 && times[seg + 1] < t) seg++;
            int b = Mathf.Min(seg + 1, times.Count - 1);
            float span = times[b] - times[seg];
            float a = span > 1e-6f ? Mathf.Clamp01((t - times[seg]) / span) : 0f;
            for (int i = 0; i < Nodes; i++)
                data[f * Nodes + i] = Vector3.Lerp(frames[seg][i], frames[b][i], a);
        }
        int k = Mathf.Max(2, frameCount / 8);
        for (int f = frameCount - k; f < frameCount; f++)
        {
            float w = Mathf.SmoothStep(0f, 1f, (f - (frameCount - k) + 1f) / (k + 1f));
            for (int i = 0; i < Nodes; i++)
                data[f * Nodes + i] = Vector3.Lerp(data[f * Nodes + i], data[i], w);
        }
        return data;
    }

    // Runs a whole grab and shake without a headset (for the benchmark, the preview and tests).
    // handPath: hand positions in world space, evenly spaced over 'seconds'.
    public static Vector3[] SimulateOffline(GameObject stroke, List<Vector3> handPath, float seconds, int frameCount, out float duration)
    {
        var shaker = stroke.AddComponent<StrokeShaker>();
        shaker.Begin(handPath[0], false);
        float dt = seconds / Mathf.Max(handPath.Count - 1, 1);
        for (int i = 1; i < handPath.Count; i++) shaker.Step(handPath[i], dt);
        shaker.Release();
        float settle = 0f;
        while (settle < MaxSettleSeconds)
        {
            settle += 1f / 72f;
            if (shaker.StepFree(1f / 72f)) break;
        }
        var data = shaker.Bake(frameCount, out duration);
        if (Application.isPlaying) Destroy(shaker); else DestroyImmediate(shaker);
        return data;
    }
}
