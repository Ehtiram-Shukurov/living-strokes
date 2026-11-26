using UnityEngine;

// Follow-through for Rope strokes, worked out once per take (Phase 1 of WOAH_PLAN.md).
// Same model as research/analysis/follow_through.py:
//   Lag    extra seconds the free end trails behind (a pure delay that grows from the still end, nothing is smoothed)
//   Swing  0 = off. Above 0 each point chases its delayed target through a damped spring and swings past it.
//          The free end swings at TipHz; points nearer the still end are stiffer, so the still end stays put.
//   Settle seconds of stillness added after the movement, so the stroke has time to come to rest before it repeats.
// All dials at 0 give exactly today's Rope.
// The result is one loop of displacements: data[frame * points + point], point 0 at the still end.
public static class FollowThrough
{
    public const int Points = 32;
    public static float TipHz = 2.5f;

    public static bool IsOff(float lag, float swing, float settle) { return lag <= 0f && swing <= 0f && settle <= 0f; }

    // offsets: the recording as GesturePlayback stores it (normalized, times amplitude = meters).
    // seconds: length of one cycle as the shader plays it (recording, or there and back for a sweep).
    // ropeDelay: Rope's own delay in loops at the free end. anchorEnd: 3 = still at the start, 4 = at the end, 5 = closed.
    public static Vector3[] Bake(Vector3[] offsets, float amplitude, bool pingPong, float seconds, float ropeDelay,
                                 int anchorEnd, float lag, float swing, float settle,
                                 out int frames, out float loopSeconds)
    {
        int samples = Mathf.Max(offsets.Length, 2);
        int perCycle = pingPong ? 2 * samples : samples;
        int hold = settle > 0f ? Mathf.RoundToInt(perCycle * settle / seconds) : 0;
        frames = perCycle + hold;
        loopSeconds = seconds + hold * seconds / perCycle;
        float delaySeconds = ropeDelay * seconds + lag;

        var target = new Vector3[frames * Points];
        for (int k = 0; k < frames; k++)
            for (int i = 0; i < Points; i++)
            {
                float u = i / (Points - 1f);
                float ua = anchorEnd == 5 ? 1f - Mathf.Abs(2f * u - 1f) : (anchorEnd == 4 ? 1f - u : u);
                // Time in the recording this point plays, in seconds, wrapped over the whole loop (movement + settle).
                float t = Mathf.Repeat(k * loopSeconds / frames - delaySeconds * ua, loopSeconds);
                Vector3 d = t < seconds
                    ? GesturePlaybackCPU.SampleSequence(offsets, t / seconds, pingPong)
                    : GesturePlaybackCPU.SampleSequence(offsets, 0f, pingPong);   // settling: hand back at the start
                target[k * Points + i] = d * (ua * amplitude);
            }
        if (swing <= 0f) return target;
        return Spring(target, frames, loopSeconds, anchorEnd, swing);
    }

    // Stretch: parts of the stroke that move fast get longer. Each stretch is added up from the still end and pushed
    // along the bent curve, so neighbouring points stay in order and the shape is kept. Returns how much each point is
    // stretched (0 to 0.25), which the shader uses to make the tube thinner there. data is changed in place.
    // rest: the stroke's centerline at the Points positions (same space as data). Closed strokes are left alone.
    public static float[] AddStretch(Vector3[] data, int frames, Vector3[] rest, float stretch, int anchorEnd)
    {
        if (stretch <= 0f || anchorEnd == 5 || rest == null || rest.Length != Points) return null;
        int step = Mathf.Max(1, Mathf.RoundToInt(0.03f * frames));
        int free = anchorEnd == 4 ? 0 : Points - 1;
        float reference = 1e-6f;
        for (int k = 0; k < frames; k++)
            reference = Mathf.Max(reference, (data[k * Points + free] - data[((k - step + frames) % frames) * Points + free]).magnitude);

        var e = new float[data.Length];
        var raw = new float[Points];
        var p = new Vector3[Points];
        for (int k = 0; k < frames; k++)
        {
            int before = ((k - step + frames) % frames) * Points;
            for (int i = 0; i < Points; i++)
                raw[i] = 0.25f * stretch * Mathf.Clamp01((data[k * Points + i] - data[before + i]).magnitude / reference);
            for (int i = 0; i < Points; i++)   // a little smoothing along the stroke
                e[k * Points + i] = 0.25f * raw[Mathf.Max(i - 1, 0)] + 0.5f * raw[i] + 0.25f * raw[Mathf.Min(i + 1, Points - 1)];
            for (int i = 0; i < Points; i++) p[i] = rest[i] + data[k * Points + i];

            // Walk from the still end to the free end, adding each segment's extra length along the bent curve.
            float extra = 0f;
            for (int n = 1; n < Points; n++)
            {
                int i = anchorEnd == 4 ? Points - 1 - n : n;
                int prev = anchorEnd == 4 ? i + 1 : i - 1;
                float segment = (rest[i] - rest[prev]).magnitude;
                extra += 0.5f * (e[k * Points + i] + e[k * Points + prev]) * segment;
                Vector3 along = p[Mathf.Min(i + 1, Points - 1)] - p[Mathf.Max(i - 1, 0)];
                if (anchorEnd == 4) along = -along;
                if (along.sqrMagnitude > 1e-12f) data[k * Points + i] += along.normalized * extra;
            }
        }
        return e;
    }

    // Runs the springs over several loops until one loop matches the next, so the stored loop has no seam.
    static Vector3[] Spring(Vector3[] target, int frames, float loopSeconds, int anchorEnd, float swing)
    {
        float zeta = 1f - 0.85f * Mathf.Clamp01(swing);
        var w = new float[Points];
        float wMax = 0f;
        for (int i = 0; i < Points; i++)
        {
            float u = i / (Points - 1f);
            float ua = anchorEnd == 5 ? 1f - Mathf.Abs(2f * u - 1f) : (anchorEnd == 4 ? 1f - u : u);
            w[i] = 2f * Mathf.PI * TipHz / Mathf.Max(ua, 0.5f / Points);
            wMax = Mathf.Max(wMax, w[i]);
        }
        float dt = loopSeconds / frames;
        int sub = Mathf.CeilToInt(dt * wMax / 0.25f);
        float h = dt / sub;
        var x = new Vector3[Points];
        var v = new Vector3[Points];
        for (int i = 0; i < Points; i++) x[i] = target[i];
        var output = new Vector3[target.Length];
        var previous = new Vector3[target.Length];
        for (int loop = 0; loop < 60; loop++)
        {
            for (int k = 0; k < frames; k++)
            {
                int a = k * Points, b = ((k + 1) % frames) * Points;
                for (int s = 0; s < sub; s++)
                {
                    float f = (s + 0.5f) / sub;
                    for (int i = 0; i < Points; i++)
                    {
                        Vector3 r = Vector3.LerpUnclamped(target[a + i], target[b + i], f);
                        Vector3 acc = w[i] * w[i] * (r - x[i]) - 2f * zeta * w[i] * v[i];
                        v[i] += acc * h;
                        x[i] += v[i] * h;
                    }
                }
                for (int i = 0; i < Points; i++) output[b + i] = x[i];
            }
            float change = 0f;
            for (int j = 0; j < output.Length; j++) change = Mathf.Max(change, (output[j] - previous[j]).sqrMagnitude);
            if (loop > 0 && change < 1e-12f) break;
            System.Array.Copy(output, previous, output.Length);
        }
        return output;
    }
}
