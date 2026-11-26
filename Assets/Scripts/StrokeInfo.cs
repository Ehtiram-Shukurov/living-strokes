using System.Collections.Generic;
using UnityEngine;

// Stores the shape of a finished stroke so the animation code knows its length, ends and center.
// Positions are in the local space of the stroke's root object.
public class StrokeInfo : MonoBehaviour
{
    public List<Vector3> centerline = new List<Vector3>();
    public float length;
    public bool closed;
    public int group;                                   // strokes animated together share a number; 0 = on its own
    public List<float> widths = new List<float>();      // half width per centerline point (for saving)
    public List<Vector3> ups = new List<Vector3>();     // brush up direction per point (for saving)

    public static int NewGroup() { return Random.Range(1, int.MaxValue); }

    public Vector3 Center
    {
        get
        {
            if (centerline.Count == 0) return Vector3.zero;
            Vector3 sum = Vector3.zero;
            foreach (var p in centerline) sum += p;
            return sum / centerline.Count;
        }
    }

    public float Radius
    {
        get
        {
            Vector3 c = Center;
            float r = 0f;
            foreach (var p in centerline) r = Mathf.Max(r, Vector3.Distance(p, c));
            return r;
        }
    }

    // Tracking can report invalid numbers for a frame (for example when a headset session starts). Never use those.
    public static bool Finite(Vector3 v)
    {
        return !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));
    }

    // A stroke counts as closed (a loop) when its two ends are closer than 15 percent of its length.
    public static bool IsLoop(List<Vector3> points, float length)
    {
        if (points.Count < 4 || length < 0.1f) return false;
        return Vector3.Distance(points[0], points[points.Count - 1]) < 0.15f * length;
    }
}
