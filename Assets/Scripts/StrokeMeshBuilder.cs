using System.Collections.Generic;
using UnityEngine;

// Builds a round, tapered tube along a smoothed centerline. Used for live drawing and for generated test strokes.
// Each vertex gets uv.x = position along the stroke from 0 (start) to 1 (end), which the animation shader uses.
public class StrokeMeshBuilder
{
    public int sides = 8;                // corners of the round cross-section
    public float minSpacing = 0.004f;    // meters between centerline points (removes the uneven spacing of frame-by-frame input)
    public float smoothing = 0.55f;      // 0 = raw hand position, closer to 1 = smoother line (removes hand jitter)
    public float taperLength = 0.035f;   // meters over which each end narrows
    public float tipScale = 0.15f;       // width at the very tip, as a share of the full width

    readonly List<Vector3> points = new List<Vector3>();
    readonly List<float> widths = new List<float>();
    readonly List<Vector3> ups = new List<Vector3>();
    Vector3 smoothed;
    bool started;

    public List<Vector3> Points { get { return points; } }
    public List<float> Widths { get { return widths; } }
    public List<Vector3> Ups { get { return ups; } }
    public float Length { get; private set; }
    public int Count { get { return points.Count; } }

    // Adds a brush sample (local space). Returns true when a new centerline point was added.
    public bool AddSample(Vector3 position, Vector3 up, float halfWidth)
    {
        if (!StrokeInfo.Finite(position) || float.IsNaN(halfWidth)) return false;
        if (!StrokeInfo.Finite(up)) up = Vector3.up;
        if (!started)
        {
            smoothed = position;
            started = true;
        }
        else
        {
            smoothed = Vector3.Lerp(smoothed, position, 1f - Mathf.Clamp01(smoothing));
        }
        if (points.Count > 0 && Vector3.Distance(smoothed, points[points.Count - 1]) < minSpacing) return false;
        if (points.Count > 0) Length += Vector3.Distance(smoothed, points[points.Count - 1]);
        points.Add(smoothed);
        widths.Add(halfWidth);
        ups.Add(up);
        return true;
    }

    // Adds a point exactly as given (no smoothing). For generated strokes.
    public void AddExact(Vector3 position, Vector3 up, float halfWidth)
    {
        if (points.Count > 0) Length += Vector3.Distance(position, points[points.Count - 1]);
        points.Add(position);
        widths.Add(halfWidth);
        ups.Add(up);
        started = true;
        smoothed = position;
    }

    // closedLoop = the stroke ends where it started: no taper, so the join does not get a narrow neck.
    public void Build(Mesh mesh, bool closedLoop = false)
    {
        mesh.Clear();
        int n = points.Count;
        if (n < 2) return;

        int ringCount = n;
        int vertCount = ringCount * sides + 2;
        var verts = new Vector3[vertCount];
        var norms = new Vector3[vertCount];
        var uvs = new Vector2[vertCount];
        // For bending in the shader: each vertex's offset from the centerline, and the centerline direction there.
        var fromCenter = new Vector3[vertCount];
        var tangents = new Vector3[vertCount];
        var tris = new List<int>((ringCount - 1) * sides * 6 + sides * 6);

        // Distance along the stroke for each point.
        var dist = new float[n];
        for (int i = 1; i < n; i++) dist[i] = dist[i - 1] + Vector3.Distance(points[i], points[i - 1]);
        float total = Mathf.Max(dist[n - 1], 1e-5f);

        // Rotation-minimizing frames so the tube does not twist.
        Vector3 prevNormal = Vector3.zero;
        for (int i = 0; i < n; i++)
        {
            Vector3 a = points[Mathf.Max(i - 1, 0)];
            Vector3 b = points[Mathf.Min(i + 1, n - 1)];
            Vector3 t = (b - a);
            if (t.sqrMagnitude < 1e-10f) t = Vector3.forward;
            t.Normalize();

            Vector3 nrm;
            if (i == 0)
            {
                nrm = ups[0] - t * Vector3.Dot(ups[0], t);
                if (nrm.sqrMagnitude < 1e-8f) nrm = Vector3.Cross(t, Mathf.Abs(t.y) < 0.9f ? Vector3.up : Vector3.right);
            }
            else
            {
                nrm = prevNormal - t * Vector3.Dot(prevNormal, t);
                if (nrm.sqrMagnitude < 1e-8f) nrm = Vector3.Cross(t, Mathf.Abs(t.y) < 0.9f ? Vector3.up : Vector3.right);
            }
            nrm.Normalize();
            prevNormal = nrm;
            Vector3 bin = Vector3.Cross(t, nrm);

            float endDist = Mathf.Min(dist[i], total - dist[i]);
            float taper = closedLoop ? 1f : Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(endDist / Mathf.Max(taperLength, 1e-4f)));
            float r = widths[i] * Mathf.Lerp(tipScale, 1f, taper);
            float u = dist[i] / total;

            for (int s = 0; s < sides; s++)
            {
                float ang = s * Mathf.PI * 2f / sides;
                Vector3 dir = nrm * Mathf.Cos(ang) + bin * Mathf.Sin(ang);
                int vi = i * sides + s;
                verts[vi] = points[i] + dir * r;
                norms[vi] = dir;
                uvs[vi] = new Vector2(u, (float)s / sides);
                fromCenter[vi] = dir * r;
                tangents[vi] = t;
            }
        }

        for (int i = 0; i < ringCount - 1; i++)
            for (int s = 0; s < sides; s++)
            {
                int a0 = i * sides + s, a1 = i * sides + (s + 1) % sides;
                int b0 = (i + 1) * sides + s, b1 = (i + 1) * sides + (s + 1) % sides;
                tris.Add(a0); tris.Add(b0); tris.Add(a1);
                tris.Add(a1); tris.Add(b0); tris.Add(b1);
            }

        // End caps.
        int capStart = ringCount * sides, capEnd = capStart + 1;
        Vector3 t0 = (points[1] - points[0]).normalized;
        Vector3 t1 = (points[n - 1] - points[n - 2]).normalized;
        verts[capStart] = points[0];
        norms[capStart] = -t0;
        uvs[capStart] = new Vector2(0f, 0f);
        verts[capEnd] = points[n - 1];
        norms[capEnd] = t1;
        uvs[capEnd] = new Vector2(1f, 0f);
        tangents[capStart] = t0;     // the cap centers sit on the centerline, so their offset stays zero
        tangents[capEnd] = t1;
        int last = (ringCount - 1) * sides;
        for (int s = 0; s < sides; s++)
        {
            int s1 = (s + 1) % sides;
            // Wound the same way as the sides, so the caps are visible from outside.
            tris.Add(capStart); tris.Add(s); tris.Add(s1);
            tris.Add(capEnd); tris.Add(last + s1); tris.Add(last + s);
        }

        mesh.indexFormat = vertCount > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
        mesh.vertices = verts;
        mesh.normals = norms;
        mesh.uv = uvs;
        mesh.SetUVs(1, fromCenter);
        mesh.SetUVs(2, tangents);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
    }
}
