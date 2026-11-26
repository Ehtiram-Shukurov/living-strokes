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
