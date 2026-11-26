using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

// Saves a recorded gesture and the stroke motion it produces, for the gesture fidelity test.
// Files go to <persistentDataPath>/exports. On Quest that is
// /sdcard/Android/data/<package name>/files/exports  (pull with adb or the Meta Quest Developer Hub).
//
// For each take it writes:
//   <label>_<time>_raw.csv : hand positions exactly as tracked, with their times (when the recorder provides them)
//   <label>_<time>_tip.csv : how the free end of the stroke moves, at those times, with Rope's travel delay removed
//   <label>_<time>_motion_rigid.csv : the same movement applied to the whole stroke at once (baseline)
//   <label>_<time>_gesture.csv : resampled hand positions and the detrended, normalized offsets (the motion texture)
//   <label>_<time>_motion_<mode>.csv : displacement of 9 points along the stroke over one full loop, for each mode
//   <label>_<time>_meta.txt : settings used
public static class GestureExporter
{
    static readonly float[] USamples = { 0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f, 0.8f, 0.9f };
    const int TimeSteps = 120;

    // Set by the recorder just before a take is applied: what the controller tracked, before any processing.
    public static List<Vector3> RawPositions;
    public static List<float> RawTimes;

    public static string Export(GesturePlayback pb, string label)
    {
        if (pb == null || pb.Offsets == null) return null;
        try
        {
            string dir = Path.Combine(Application.persistentDataPath, "exports");
            Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
            string baseName = Path.Combine(dir, label + "_" + stamp);
            var ci = CultureInfo.InvariantCulture;

            var g = new StringBuilder("i,raw_x,raw_y,raw_z,off_x,off_y,off_z\n");
            for (int i = 0; i < pb.Offsets.Length; i++)
            {
                Vector3 r = pb.RawPositions[i];
                Vector3 o = pb.Offsets[i];
                g.AppendFormat(ci, "{0},{1:R},{2:R},{3:R},{4:R},{5:R},{6:R}\n", i, r.x, r.y, r.z, o.x, o.y, o.z);
            }
            File.WriteAllText(baseName + "_gesture.csv", g.ToString());

            float loopSeconds = 1f / Mathf.Max(pb.GestureSpeed, 0.0001f);

            // The free end of a Rope stroke, and when it plays what the hand did at time t: t plus the travel delay.
            float freeU = pb.IsClosed ? 0.5f : (pb.AnchorAtStart ? 1f : 0f);
            pb.Parameters(StrokeMotionMode.Rope, out float density, out float power, out int envelope, out float amplitude, out bool rigid);
            GesturePlaybackCPU.Timing(freeU, density, power, envelope, pb.GrabU, pb.PinFar, out float delay, out float strength);
            if (RawPositions != null && RawTimes != null && RawPositions.Count == RawTimes.Count && RawPositions.Count > 1)
            {
                var raw = new StringBuilder("time_s,x,y,z\n");
                var tip = new StringBuilder("time_s,dx,dy,dz\n");
                for (int i = 0; i < RawPositions.Count; i++)
                {
                    Vector3 p = RawPositions[i];
                    raw.AppendFormat(ci, "{0:R},{1:R},{2:R},{3:R}\n", RawTimes[i], p.x, p.y, p.z);
                    // The plain Rope formula, without follow-through: this file measures how well the recording is kept.
                    Vector3 d = GesturePlaybackCPU.Displacement(pb.Offsets, freeU, RawTimes[i] / loopSeconds + delay,
                                                                density, power, envelope, amplitude, pb.PingPong, pb.GrabU, pb.PinFar);
                    d = pb.transform.TransformVector(d);   // back to world directions, like the hand positions
                    tip.AppendFormat(ci, "{0:R},{1:R},{2:R},{3:R}\n", RawTimes[i], d.x, d.y, d.z);
                }
                File.WriteAllText(baseName + "_raw.csv", raw.ToString());
                File.WriteAllText(baseName + "_tip.csv", tip.ToString());
            }
            RawPositions = null;
            RawTimes = null;

            var whole = new StringBuilder("time_s,u,dx,dy,dz\n");
            for (int k = 0; k < TimeSteps; k++)
            {
                float seconds = loopSeconds * k / TimeSteps;
                Vector3 d = GesturePlaybackCPU.SampleSequence(pb.Offsets, seconds * pb.Speed, pb.PingPong) * amplitude;
                foreach (float u in USamples)
                    whole.AppendFormat(ci, "{0:R},{1:R},{2:R},{3:R},{4:R}\n", seconds, u, d.x, d.y, d.z);
            }
            File.WriteAllText(baseName + "_motion_rigid.csv", whole.ToString());
            foreach (StrokeMotionMode mode in GesturePlayback.Styles)
            {
                var m = new StringBuilder("time_s,u,dx,dy,dz\n");
                for (int k = 0; k < TimeSteps; k++)
                {
                    float seconds = loopSeconds * k / TimeSteps;
                    float timeOffset = seconds * pb.Speed;
                    foreach (float u in USamples)
                    {
                        Vector3 d = pb.MotionAt(mode, u, timeOffset);
                        m.AppendFormat(ci, "{0:R},{1:R},{2:R},{3:R},{4:R}\n", seconds, u, d.x, d.y, d.z);
                    }
                }
                File.WriteAllText(baseName + "_motion_" + mode.ToString().ToLowerInvariant() + ".csv", m.ToString());
            }

            File.WriteAllText(baseName + "_meta.txt",
                "label=" + label + "\n" +
                "samples=" + pb.Offsets.Length + "\n" +
                "speed=" + pb.Speed.ToString("R", ci) + "\n" +
                "faithful_scale=" + GesturePlayback.FaithfulScale + "\n" +
                "scale_gain=" + GesturePlayback.ScaleGain.ToString("R", ci) + "\n" +
                "max_deviation_m=" + pb.MaxDeviation.ToString("R", ci) + "\n" +
                "recorded_duration_s=" + pb.RecordedDuration.ToString("R", ci) + "\n" +
                "back_and_forth=" + pb.PingPong + "\n" +
                "follow_lag_s=" + pb.Lag.ToString("R", ci) + "\nfollow_swing=" + pb.Swing.ToString("R", ci) +
                "\nfollow_settle_s=" + pb.Settle.ToString("R", ci) +
                "\nfollow_stretch=" + pb.Stretch.ToString("R", ci) + "\n" +
                "variation=" + GesturePlayback.Variation.ToString("R", ci) + "\n" +
                "rope_delay_at_free_end=" + delay.ToString("R", ci) + "\n" +
                "amplitude_pulse_m=" + pb.AmplitudeFor(StrokeMotionMode.Pulse).ToString("R", ci) + "\n" +
                "amplitude_unfaithful_m=" + GesturePlayback.Amplitude.ToString("R", ci) + "\n" +
                "lag_delay=" + GesturePlayback.LagDelay.ToString("R", ci) + "\n" +
                "lag_power=" + GesturePlayback.LagPower.ToString("R", ci) + "\n" +
                "anchored_ends=" + GesturePlayback.AnchoredEnds + "\n" +
                "mode_when_recorded=" + pb.Mode + "\n");

            Debug.Log("GestureExporter: wrote " + baseName + "_*");
            return baseName;
        }
        catch (Exception e)
        {
            Debug.LogError("GestureExporter failed: " + e.Message);
            return null;
        }
    }
}
