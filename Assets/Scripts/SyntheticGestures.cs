using System.Collections.Generic;
using UnityEngine;

// Fake arm gestures with known shapes. Used for editor checks and for the performance test,
// so neither needs a person to record anything. Real gestures for the fidelity test come from the headset.
public static class SyntheticGestures
{
    public static readonly string[] Names = { "Circle", "Zigzag", "Shake", "FigureEight", "Sway", "Spiral" };
    public static int Count { get { return Names.Length; } }

    // A hand path of 'samples' points, about 'size' meters across, with a small drift from start to end for some shapes.
    public static List<Vector3> Generate(int index, int samples = 200, float size = 0.3f)
    {
        index = ((index % Count) + Count) % Count;
        var p = new List<Vector3>(samples);
        for (int i = 0; i < samples; i++)
        {
            float t = (float)i / (samples - 1);
            float a = t * Mathf.PI * 2f;
            Vector3 v;
            switch (index)
            {
                case 0: // circle: start and end meet, so nothing is removed by the baseline
                    v = new Vector3(Mathf.Cos(a) - 1f, Mathf.Sin(a), 0f) * (size * 0.5f);
                    break;
                case 1: // zigzag while sweeping forward
                    v = new Vector3(t * size, Tri(t * 4f) * size * 0.25f, 0f);
                    break;
                case 2: // fast shake
                    v = new Vector3(t * size * 0.1f, Mathf.Sin(a * 8f) * size * 0.15f, 0f);
                    break;
                case 3: // figure eight
                    v = new Vector3(Mathf.Sin(a), Mathf.Sin(a) * Mathf.Cos(a), 0f) * (size * 0.5f);
                    break;
                case 4: // slow sway side to side with some depth
                    v = new Vector3(Mathf.Sin(a) * size * 0.5f, 0f, Mathf.Sin(a * 2f) * size * 0.2f);
                    break;
                default: // spiral that grows outward
                    v = new Vector3(Mathf.Cos(a * 3f) * t, Mathf.Sin(a * 3f) * t, 0f) * (size * 0.5f);
                    break;
            }
            p.Add(v);
        }
        return p;
    }

    // Triangle wave from -1 to 1 with period 1.
    static float Tri(float x)
    {
        float f = x - Mathf.Floor(x);
        return f < 0.5f ? (f * 4f - 1f) : (3f - f * 4f);
    }
}
