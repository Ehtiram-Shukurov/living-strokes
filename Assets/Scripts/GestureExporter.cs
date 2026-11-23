using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

// Saves a recorded gesture and the stroke motion it produces, for the gesture fidelity test.
// Files go to <persistentDataPath>/exports. On Quest that is
// /sdcard/Android/data/<package name>/files/exports  (pull with adb or the Meta Quest Developer Hub).
//
// For each take it writes:
//   <label>_<time>_gesture.csv : raw hand positions and the detrended, normalized offsets (the motion texture)
//   <label>_<time>_motion_<mode>.csv : displacement of 9 points along the stroke over one full loop, for each mode
//   <label>_<time>_meta.txt : settings used
public static class GestureExporter
{
    static readonly float[] USamples = { 0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f, 0.8f, 0.9f };
    const int TimeSteps = 120;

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

            float loopSeconds = 1f / Mathf.Max(pb.Speed, 0.0001f);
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
