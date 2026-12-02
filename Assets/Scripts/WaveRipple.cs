using UnityEngine;

// Wave style: the whole stroke does what your hand did, at your hand's size and speed, with a short lag running along
// it so it ripples. No part stays still. What it changes, and why:
//   a little smoothing, only enough to remove hand shake;
//   a movement that ends away from where it began is played forward and then glides back, never backwards;
//   the lag is made shorter (not the movement smaller) when the line would otherwise bend too sharply.
// The result is one loop of displacements in the same layout as follow-through (data[frame * Points + point]), so it is
// drawn and read back the same way.
public static class WaveRipple
{
    public const int Points = FollowThrough.Points;
    public const int Frames = 128;
    public const int Samples = 128;             // of the movement
    public const float SmoothSeconds = 0.05f;
    public const float GlideSeconds = 0.6f;     // the way back after a movement that does not end where it began
    public const float LagSeconds = 0.3f;       // from the first point of the stroke to the last
    public const float MinLagSeconds = 0.08f;
    public const float MaxSlope = 0.84f;        // sharpest bend (about 40 degrees)

    public const float GlideGap = 0.03f;        // meters: ends closer than this to the start need no way back

    // The movement ready to be sent down a stroke.
    public class Movement
    {
        public Vector3[] path;       // one loop, in offset units, starting where the stroke was drawn
        public float recorded;       // seconds the hand moved
        public float seconds;        // length of the loop: the recording, plus the glide back if there is one
        public float fast;           // how fast it usually gets at its quickest, offset units per loop
    }

    // offsets: the hand path from where it started, in stroke space, as recorded (no drift removed).
    // seconds: how long the recording lasted. glides: it ended away from where it began.
    public static Movement Prepare(Vector3[] offsets, bool glides, float seconds)
    {
        const int n = Samples;
        seconds = Mathf.Max(seconds, 0.05f);
        var m = new Movement { path = new Vector3[n], recorded = seconds, seconds = glides ? seconds + GlideSeconds : seconds };

        var raw = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            float t = m.seconds * i / n;
            if (t <= seconds) raw[i] = At(offsets, t / seconds);
            else raw[i] = Vector3.Lerp(offsets[offsets.Length - 1], offsets[0], Mathf.SmoothStep(0f, 1f, (t - seconds) / GlideSeconds));
        }

        float sigma = Mathf.Max(SmoothSeconds / m.seconds * n, 0.01f);
        int reach = Mathf.Min(Mathf.CeilToInt(3f * sigma), n / 2);
        for (int i = 0; i < n; i++)
        {
            Vector3 sum = Vector3.zero;
            float total = 0f;
            for (int j = -reach; j <= reach; j++)
            {
                float w = Mathf.Exp(-0.5f * (j / sigma) * (j / sigma));
                sum += raw[((i + j) % n + n) % n] * w;
                total += w;
            }
            m.path[i] = sum / total;
        }

        var speed = new float[n];
        for (int i = 0; i < n; i++) speed[i] = (m.path[i] - m.path[(i + n - 1) % n]).magnitude * n;
        System.Array.Sort(speed);
        m.fast = speed[n * 9 / 10];
        return m;
    }

    // The recording at part x of its length (0 to 1), without wrapping from the end back to the start.
    static Vector3 At(Vector3[] offsets, float x)
    {
        float p = Mathf.Clamp01(x) * (offsets.Length - 1);
        int i = Mathf.Min(Mathf.FloorToInt(p), offsets.Length - 2);
        return Vector3.Lerp(offsets[i], offsets[i + 1], p - i);
    }

    // How far behind the farthest point plays, in loops. scale: meters per offset unit.
    public static float Spread(Movement m, float scale, float strokeLength, bool closed)
    {
        float run = closed ? 0.5f * strokeLength : strokeLength;     // a closed shape is travelled both ways
        float speed = m.fast * scale / m.seconds;                    // meters per second
        float lag = speed > 1e-5f ? Mathf.Min(LagSeconds, MaxSlope * run / speed) : LagSeconds;
        return Mathf.Max(lag, MinLagSeconds) / m.seconds;
    }

    // How far behind (in loops) the point at u plays. A closed shape runs both ways from the join, so the join meets.
    public static float Delay(float spread, float u, bool closed)
    {
        return spread * (closed ? 1f - Mathf.Abs(2f * u - 1f) : u);
    }

    public static Vector3[] Bake(Movement m, float scale, float spread, bool closed, bool anchoredEnds)
    {
        var data = new Vector3[Frames * Points];
        for (int i = 0; i < Points; i++)
        {
            float u = i / (Points - 1f);
            float envelope = anchoredEnds ? Mathf.Sin(u * Mathf.PI) : 1f;
            for (int k = 0; k < Frames; k++)
                data[k * Points + i] = GesturePlaybackCPU.SampleSequence(m.path, k / (float)Frames - Delay(spread, u, closed), false)
                                       * (scale * envelope);
        }
        return data;
    }
}
