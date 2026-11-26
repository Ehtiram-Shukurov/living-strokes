using System.Collections.Generic;
using UnityEngine;

// A copy of how one stroke moves (or that it is still), so a change to it can be undone.
public class MotionState
{
    public GameObject stroke;
    bool animated, anchorAtStart;
    int group;
    StrokeMotionMode mode;
    float duration, speed, phase, takenAt, lag, swing, settle, stretch, amount;
    List<Vector3> path;
    List<Quaternion> turns;

    public static MotionState Capture(GameObject stroke)
    {
        var s = new MotionState { stroke = stroke };
        var info = stroke.GetComponent<StrokeInfo>();
        if (info != null) s.group = info.group;
        var pb = stroke.GetComponent<GesturePlayback>();
        if (pb == null || pb.RawPositions == null) return s;
        s.animated = true;
        s.mode = pb.Mode;
        s.anchorAtStart = pb.AnchorAtStart;
        s.duration = pb.RecordedDuration;
        s.speed = pb.Speed;
        s.phase = pb.PlaybackPhase;
        s.takenAt = Time.time;
        s.lag = pb.Lag; s.swing = pb.Swing; s.settle = pb.Settle; s.stretch = pb.Stretch; s.amount = pb.Amount;
        s.path = new List<Vector3>(pb.RawPositions);
        s.turns = pb.RawRotations != null ? new List<Quaternion>(pb.RawRotations) : null;
        return s;
    }

    public void Restore()
    {
        if (stroke == null) return;
        var info = stroke.GetComponent<StrokeInfo>();
        if (info != null) info.group = group;
        var pb = stroke.GetComponent<GesturePlayback>();
        if (!animated)
        {
            if (pb != null) pb.RemoveMotion();
            return;
        }
        if (pb == null) pb = stroke.AddComponent<GesturePlayback>();
        bool export = GesturePlayback.ExportOnInit;
        GesturePlayback.ExportOnInit = false;   // restoring is not a new take
        pb.Init(path, mode, duration, turns, path[0]);
        pb.SetAnchor(anchorAtStart);
        pb.SetFollow(lag, swing, settle, stretch);
        pb.SetAmount(amount);
        // Carry on where the loop would be by now.
        pb.FollowClock(phase + (Time.time - takenAt) * speed, speed, 0f);
        GesturePlayback.ExportOnInit = export;
    }
}
