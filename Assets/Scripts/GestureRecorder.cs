using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using TMPro;

// Runs the steps after a stroke is drawn:
//   1. Record        hold the trigger and move your hand, let go to stop. Grip = leave it still, B = delete it,
//                    A = give it the same movement as the last saved stroke
//   2. Style         thumbstick left/right = move the still end to the other side (Rope), up/down = faster/slower,
//                    Trigger = keep, Grip = record again, A = More: style and bounce
// The same buttons mean the same thing everywhere: Trigger = yes, Grip = no or back, thumbstick = choose or adjust,
// A = more, B = delete or undo.
public class GestureRecorder : MonoBehaviour
{
    [Tooltip("Longest recording in seconds. You stop earlier by letting go of the trigger.")]
    public float recordDuration = 8f;
    [Tooltip("Shortest recording in seconds. Anything shorter is treated as a mistake.")]
    public float minRecordSeconds = 0.4f;
    [Tooltip("Old text on the left hand panel. Kept only so existing scenes still load. Hidden while the guide panel is on.")]
    public TMP_Text countdownText;
    public bool IsRecording { get; private set; }
    public enum Stage { Idle, Perform, Recording, Adjust }
    public Stage Now { get; private set; }
    public int GroupsKept { get; private set; }   // how many times several strokes were kept as a group

    [Header("Instructions")]
    public bool useGuidePanel = true;
    public bool hideLegacyText = true;
    public GuidePanel guide;

    [Header("Gesture capture")]
    [Tooltip("Hand to record. Empty = the brush transform of VRDrawing. If it is not active, the tracked right hand is used.")]
    public Transform handTransform;
    [Tooltip("Number of evenly timed samples kept from each recording.")]
    [Min(16)] public int gestureSamples = 120;

    [Header("Stroke motion (tune on the headset)")]
    [Tooltip("Rope: cycles of delay from the still end to the free end. Higher = the movement takes longer to travel down the stroke.")]
    public float ropeDelay = 0.2f;
    [Tooltip("Rope: on = the end where you started drawing stays still. Closed shapes always keep the join still.")]
    public bool ropeAnchorAtStart = true;
    [Tooltip("Pulse: 1 = the front of the stroke moves about as far as your hand did.")]
    public float pulseTiltGain = 1f;
    [Tooltip("Pulse: 1 = the stroke turns as much as you twisted your wrist. 0 = ignore wrist twist.")]
    public float pulseTwistGain = 1f;
    [Tooltip("Wave: off = stroke ends move at three quarters strength. On = ends stay still.")]
    public bool anchoredEnds = false;
    [Tooltip("Simple lighting so strokes look solid. Off = flat color.")]
    public bool lighting = true;
    [Tooltip("On = the stroke moves by the real distance your hand moved and one loop lasts as long as your recording.")]
    public bool faithfulReplay = true;
    [Tooltip("1 = real size. Below 1 shrinks the movement, above 1 exaggerates it.")]
    public float scaleGain = 1f;
    [Tooltip("Only used when Faithful Replay is off.")]
    public float amplitude = 0.1f;
    [Tooltip("0 = every loop identical. About 0.15 = slight drift in size and timing so it does not look like a recording on repeat. Use 0 for measurements.")]
    [Range(0f, 0.5f)] public float loopVariation = 0.15f;
    [Tooltip("Auto = back and forth for a sweep (hand ended far from where it started), loop otherwise.")]
    public LoopShape loopShape = LoopShape.Auto;
    [Header("Follow-through for Rope (0 = off). On by default; change it per stroke under More.")]
    [Tooltip("Extra seconds the free end trails behind your movement.")]
    [Range(0f, 0.5f)] public float feelLag = 0.1f;
    [Tooltip("How far the free end swings past and back. 0 = none, 1 = very springy (goes past your hand).")]
    [Range(0f, 1f)] public float feelSwing = 0.6f;
    [Tooltip("Seconds of stillness added after your movement, so the stroke comes to rest before it repeats.")]
    [Range(0f, 2f)] public float feelSettle = 0f;
    [Tooltip("Fast parts of the stroke get longer and thinner, then come back. Open strokes only.")]
    [Range(0f, 1f)] public float feelStretch = 0f;

    [Header("Travelling light and reuse")]
    [Tooltip("Parts of a stroke brighten while they play a fast part of your movement. Right thumbstick click switches it.")]
    public bool travellingLight = true;
    [Tooltip("Same movement as last: how far behind the source a stroke plays, in loops per meter between them.")]
    public float sameMovementLag = 0.5f;

    [Header("Recording trail")]
    [Tooltip("Show a thin line where the controller has been while you record, so you can see the movement you are making.")]
    public bool showTrail = true;
    public Color trailColor = new Color(1f, 1f, 1f, 1f);
    [Range(0.001f, 0.01f)] public float trailWidth = 0.003f;
    [Tooltip("Save each recorded gesture and the stroke motion it makes to CSV (for the fidelity test).")]
    public bool exportTakes = false;
    public string exportLabel = "take";

    // For automated tests only (see GestureRecorderSelfTest). Normal play never sets these.
    public static bool DebugInput;
    public static int DebugButtons;          // 1 trigger, 2 grip, 4 A, 8 B, 16 stick left, 32 stick right, 64 stick up, 128 stick down
    public static Vector3 DebugHandPosition;
    public static Quaternion DebugHandRotation = Quaternion.identity;

    [System.Flags]
    enum Btn { None = 0, Trigger = 1, Grip = 2, A = 4, B = 8, Left = 16, Right = 32, Up = 64, Down = 128 }

    // The last saved take, for "Same movement as last".
    List<Vector3> lastPositions;
    List<Quaternion> lastRotations;
    float lastSeconds;
    StrokeMotionMode lastMode;
    float lastLag, lastSwing, lastSettle, lastStretch;
    GesturePlayback lastSource;
    Vector3 lastStart;

    InputDevice rightController;
    List<Vector3> recordedPositions;
    List<Quaternion> recordedRotations;
    float recordedSeconds;
    StrokeMotionMode motionMode = StrokeMotionMode.Rope;
    GameObject currentStroke;
    Btn pressed;

    bool Aborted { get { return currentStroke == null; } }

    GuidePanel G
    {
        get
        {
            if (!useGuidePanel) return null;
            if (guide == null) guide = GuidePanel.Create();
            return guide;
        }
    }

    void ApplyStrokeSettings()
    {
        GesturePlayback.RopeDelay = ropeDelay;
        GesturePlayback.RopeAnchorAtStart = ropeAnchorAtStart;
        GesturePlayback.TiltGain = pulseTiltGain;
        GesturePlayback.TwistGain = pulseTwistGain;
        GesturePlayback.AnchoredEnds = anchoredEnds;
        GesturePlayback.Lighting = lighting;
        GesturePlayback.Amplitude = amplitude;
        GesturePlayback.FaithfulScale = faithfulReplay;
        GesturePlayback.ScaleGain = scaleGain;
        GesturePlayback.UseRecordedTime = faithfulReplay;
        GesturePlayback.Variation = loopVariation;
        GesturePlayback.FollowLag = feelLag;
        GesturePlayback.FollowSwing = feelSwing;
        GesturePlayback.FollowSettle = feelSettle;
        GesturePlayback.FollowStretch = feelStretch;
        GesturePlayback.LoopMode = loopShape;
        GesturePlayback.ExportOnInit = exportTakes;
        GesturePlayback.ExportLabel = exportLabel;
    }

    public void SetLight(bool on)
    {
        travellingLight = on;
        Shader.SetGlobalFloat("_LivingLight", on ? 1f : 0f);
    }

    static Vector3 StartPoint(GameObject stroke)
    {
        var info = stroke.GetComponent<StrokeInfo>();
        return info != null && info.centerline.Count > 0 ? stroke.transform.TransformPoint(info.centerline[0]) : stroke.transform.position;
    }

    // Gives the stroke the last saved movement. Strokes farther from the source play it a little later, so a group
    // moves like one thing rather than in lockstep.
    void ApplyLastMovement(GameObject stroke)
    {
        var playback = stroke.GetComponent<GesturePlayback>();
        if (playback == null) playback = stroke.AddComponent<GesturePlayback>();
        ApplyStrokeSettings();
        GesturePlayback.ExportOnInit = false;   // a copy is not a new take
        GesturePlayback.FollowLag = lastLag;    // and it moves with the same feel as the one it copies
        GesturePlayback.FollowSwing = lastSwing;
        GesturePlayback.FollowSettle = lastSettle;
        GesturePlayback.FollowStretch = lastStretch;
        playback.Init(lastPositions, lastMode, lastSeconds, lastRotations);
        if (lastSource != null)
            playback.FollowClock(lastSource.PlaybackPhase, lastSource.Speed,
                                 Vector3.Distance(StartPoint(stroke), lastStart) * sameMovementLag);
    }

    void Start()
    {
        SetLight(travellingLight);
        rightController = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);

        if (handTransform == null)
        {
            var drawing = GetComponent<VRDrawing>();
            if (drawing != null) handTransform = drawing.brushTransform;
        }

        if (useGuidePanel)
        {
            if (hideLegacyText && countdownText != null)
            {
                var legacyCanvas = countdownText.GetComponentInParent<Canvas>();
                if (legacyCanvas != null) legacyCanvas.gameObject.SetActive(false);
            }
        }
        else if (countdownText != null)
        {
            countdownText.text = "Draw with right trigger";
        }
    }

    // ---------- small helpers ----------

    void EnsureController()
    {
        if (!rightController.isValid)
            rightController = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
    }

    void Haptic(float strength, float duration)
    {
        if (DebugInput) return;
        EnsureController();
        rightController.SendHapticImpulse(0, strength, duration);
    }

    IEnumerator DoubleHaptic()
    {
        Haptic(0.8f, 0.08f);
        yield return new WaitForSeconds(0.1f);
        Haptic(0.8f, 0.08f);
    }

    // The style screen: all styles side by side.
    void SayStyles(string body, params GuideHint[] hints)
    {
        var names = new string[GesturePlayback.Styles.Length];
        for (int i = 0; i < names.Length; i++) names[i] = GesturePlayback.ModeTitle(GesturePlayback.Styles[i]);
        int at = Mathf.Max(0, System.Array.IndexOf(GesturePlayback.Styles, motionMode));
        var g = G;
        if (g != null) g.ShowStyles("How should it move?", names, at, body, hints);
        else Say("KEEP", "Style: " + names[at], body, hints);
    }

    void Say(string step, string title, string body, params GuideHint[] hints)
    {
        var g = G;
        if (g != null)
        {
            g.Show(step, title, body, hints);
            return;
        }
        if (countdownText == null) return;
        string line = title + "\n" + body;
        foreach (var h in hints) line += "\n" + h.key + ": " + h.label;
        countdownText.text = line;
    }

    void Toast(string message)
    {
        var g = G;
        if (g != null) g.Toast(message);
    }

    float TriggerValue()
    {
        if (DebugInput) return (DebugButtons & 1) != 0 ? 1f : 0f;
        EnsureController();
        rightController.TryGetFeatureValue(CommonUsages.trigger, out float t);
        return t;
    }

    Btn ReadButtons()
    {
        if (DebugInput) return (Btn)DebugButtons;
        EnsureController();
        rightController.TryGetFeatureValue(CommonUsages.trigger, out float t);
        rightController.TryGetFeatureValue(CommonUsages.grip, out float gr);
        rightController.TryGetFeatureValue(CommonUsages.primaryButton, out bool a);
        rightController.TryGetFeatureValue(CommonUsages.secondaryButton, out bool b);
        rightController.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 stick);
        Btn r = Btn.None;
        if (t > 0.8f) r |= Btn.Trigger;
        if (gr > 0.8f) r |= Btn.Grip;
        if (a) r |= Btn.A;
        if (b) r |= Btn.B;
        if (stick.x < -0.7f) r |= Btn.Left;
        if (stick.x > 0.7f) r |= Btn.Right;
        if (stick.y > 0.7f) r |= Btn.Up;
        if (stick.y < -0.7f) r |= Btn.Down;
        return r;
    }

    bool AnyHeld()
    {
        if (DebugInput) return DebugButtons != 0;
        EnsureController();
        rightController.TryGetFeatureValue(CommonUsages.trigger, out float t);
        rightController.TryGetFeatureValue(CommonUsages.grip, out float gr);
        rightController.TryGetFeatureValue(CommonUsages.primaryButton, out bool a);
        rightController.TryGetFeatureValue(CommonUsages.secondaryButton, out bool b);
        rightController.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 stick);
        return t > 0.15f || gr > 0.15f || a || b || stick.magnitude > 0.35f;
    }

    IEnumerator WaitReleased()
    {
        while (AnyHeld())
        {
            if (Aborted) yield break;
            yield return null;
        }
    }

    // Waits until every button is released, then for one of the allowed inputs. The result is in 'pressed'.
    IEnumerator WaitFor(Btn allowed)
    {
        yield return WaitReleased();
        yield return new WaitForSeconds(0.08f);
        while (true)
        {
            if (Aborted) yield break;
            Btn p = ReadButtons() & allowed;
            if (p != Btn.None)
            {
                Btn[] order = { Btn.Trigger, Btn.Left, Btn.Right, Btn.Up, Btn.Down, Btn.B, Btn.A, Btn.Grip };
                foreach (var o in order)
                    if ((p & o) != 0) { pressed = o; break; }
                break;
            }
            yield return null;
        }
        Haptic(0.3f, 0.05f);
    }

    bool TryReadHand(out Vector3 position, out Quaternion rotation)
    {
        if (DebugInput)
        {
            position = DebugHandPosition;
            rotation = DebugHandRotation;
            return true;
        }
        if (handTransform != null && handTransform.gameObject.activeInHierarchy)
        {
            position = handTransform.position;
            rotation = handTransform.rotation;
            return StrokeInfo.Finite(position);
        }
        var rightHand = UnityEngine.InputSystem.XR.XRController.rightHand;
        if (rightHand != null)
        {
            position = rightHand.devicePosition.ReadValue();
            rotation = rightHand.deviceRotation.ReadValue();
            return StrokeInfo.Finite(position);
        }
        position = Vector3.zero;
        rotation = Quaternion.identity;
        return false;
    }

    // ---------- the workflow ----------

    public void StartRecording(GameObject stroke)
    {
        StartCoroutine(Run(stroke));
    }

    // A white dot on the end of the stroke that Rope keeps still, so you know which end will not move.
    GameObject stillDot;
    Material stillDotMat;
    HandPathGhost handPath;

    // While choosing how a stroke moves, draws the path your hand took, with a dot going along it. null = hide.
    void ShowHandPath(GesturePlayback playback)
    {
        if (playback != null && playback.RawPositions == null) playback = null;
        if (handPath != null && playback != null && handPath.Shows(playback)) return;
        if (handPath != null) Destroy(handPath.gameObject);
        handPath = null;
        if (playback == null) return;
        var line = new RecordingTrail(playback.gameObject, new Color(0.55f, 0.58f, 0.62f), 0.5f * trailWidth, "HandPathLine");
        foreach (var p in playback.RawPositions) line.Add(p);
        handPath = HandPathGhost.Create(playback, line.Destroy);
    }

    void ShowStillDot(bool on)
    {
        var info = currentStroke != null ? currentStroke.GetComponent<StrokeInfo>() : null;
        on = on && info != null && info.centerline.Count > 1;
        if (!on)
        {
            if (stillDot != null) stillDot.SetActive(false);
            return;
        }
        if (stillDot == null)
        {
            stillDot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            stillDot.name = "StillEndDot";
            var col = stillDot.GetComponent<Collider>();
            if (col != null) Destroy(col);
            stillDotMat = new Material(Shader.Find("Sprites/Default"));
            stillDotMat.color = Color.white;
            stillDot.GetComponent<MeshRenderer>().sharedMaterial = stillDotMat;
            stillDot.transform.localScale = Vector3.one * 0.022f;
        }
        // On a closed shape the still point is the join, which is the start of the stroke.
        var playback = currentStroke.GetComponent<GesturePlayback>();
        bool atStart = playback != null ? playback.AnchorAtStart : ropeAnchorAtStart;
        int i = (atStart || info.closed) ? 0 : info.centerline.Count - 1;
        stillDot.transform.position = currentStroke.transform.TransformPoint(info.centerline[i]);
        stillDot.SetActive(true);
    }

    void RemoveStillDot()
    {
        if (stillDot != null) Destroy(stillDot);
        if (stillDotMat != null) Destroy(stillDotMat);
        stillDot = null;
        stillDotMat = null;
    }

    void Finish()
    {
        Now = Stage.Idle;
        RemoveStillDot();
        ShowHandPath(null);
        IsRecording = false;
        currentStroke = null;
        var drawing = GetComponent<VRDrawing>();
        if (drawing != null) drawing.RefreshGuide();
        else if (countdownText != null) countdownText.text = "Draw with right trigger";
    }

    IEnumerator Run(GameObject stroke)
    {
        IsRecording = true;
        currentStroke = stroke;

        // Step 1: record right away. Grip keeps the stroke still, B deletes it.
        yield return RecordHold(true);

        if (!Aborted && recordedPositions == null)
        {
            if (pressed == Btn.A)
            {
                ApplyLastMovement(stroke);
                Haptic(0.4f, 0.2f);
                Toast("Moves like the last one");
            }
            else if (pressed == Btn.B)
            {
                yield return DoubleHaptic();
                Destroy(stroke);
                currentStroke = null;
                Sfx.Remove();
                Toast("Stroke deleted");
            }
            else Toast("Kept as a still drawing");
        }
        else if (!Aborted)
        {
            var strokes = new List<GameObject> { stroke };
            var group = ApplyTake(strokes);
            yield return StyleLoop(strokes, group);
        }

        // Wait until all buttons are released so a held trigger does not start a new stroke right away.
        while (AnyHeld()) yield return null;
        Finish();
    }

    // ---------- applying a take to one stroke or a group ----------

    List<Quaternion> takeRotations;
    bool groupMode;   // true while several strokes share one movement
    bool picked;      // true while changing strokes picked with grip: B deletes them
    bool newMovement; // a movement was recorded during this change
    bool deleteAsked;

    // Gives every stroke the recorded movement. In a group, strokes farther from where the hand started play it later,
    // so the movement travels through the group like a wave.
    List<GesturePlayback> ApplyTake(List<GameObject> strokes)
    {
        var group = new List<GesturePlayback>();
        Vector3 start = recordedPositions[0];
        bool export = exportTakes;
        for (int i = 0; i < strokes.Count; i++)
        {
            if (strokes[i] == null) continue;
            var pb = strokes[i].GetComponent<GesturePlayback>();
            if (pb == null) pb = strokes[i].AddComponent<GesturePlayback>();
            ApplyStrokeSettings();
            GesturePlayback.ExportOnInit = export && group.Count == 0;   // one export per take
            pb.Init(recordedPositions, motionMode, recordedSeconds, recordedRotations, recordedPositions[0]);
            group.Add(pb);
        }
        if (group.Count > 1)
        {
            float phase = group[0].PlaybackPhase;
            for (int i = 0; i < group.Count; i++)
                group[i].FollowClock(phase, group[i].Speed, Vector3.Distance(StartPoint(group[i].gameObject), start) * sameMovementLag);
        }
        takeRotations = recordedRotations;
        return group;
    }

    // Style screen for one stroke or a group: flip the still end, speed, record again, save, and More.
    IEnumerator StyleLoop(List<GameObject> strokes, List<GesturePlayback> group)
    {
        string step = "KEEP";
        while (!Aborted && group.Count > 0)
        {
            Now = Stage.Adjust;
            var first = group[0];
            ShowStillDot(!groupMode && motionMode == StrokeMotionMode.Rope);
            ShowHandPath(first);
            bool rope = motionMode == StrokeMotionMode.Rope;
            var hints = new List<GuideHint> { GuideHint.StickLR("Style"), GuideHint.StickUD("Speed " + (1f / Mathf.Max(first.Speed, 0.001f)).ToString("0.0") + " s") };
            if (rope) hints.Add(GuideHint.A("Options"));
            if (picked) hints.Add(GuideHint.B("Delete"));
            hints.Add(GuideHint.Grip("Redo"));
            hints.Add(GuideHint.Trigger("Keep"));
            SayStyles(GesturePlayback.ModeDescription(motionMode) + "\nTeal dot: your hand.", hints.ToArray());
            yield return WaitFor(Btn.Trigger | Btn.Grip | Btn.Up | Btn.Down | Btn.Left | Btn.Right | (rope ? Btn.A : Btn.None) |
                                 (picked ? Btn.B : Btn.None));
            if (Aborted) break;
            if (pressed == Btn.B)
            {
                deleteAsked = true;
                break;
            }
            if (pressed == Btn.A)
            {
                yield return RopeOptions(group);
            }
            else if (pressed == Btn.Left || pressed == Btn.Right)
            {
                motionMode = pressed == Btn.Right ? GesturePlayback.NextMode(motionMode) : GesturePlayback.PreviousMode(motionMode);
                foreach (var pb in group) if (pb != null) pb.SetMode(motionMode);
            }
            else if (pressed == Btn.Up || pressed == Btn.Down)
            {
                foreach (var pb in group)
                    if (pb != null) pb.SetSpeed(Mathf.Clamp(pb.Speed * (pressed == Btn.Up ? 1.25f : 0.8f), 0.05f, 2f));
            }
            else if (pressed == Btn.Grip)
            {
                // Stop the old movement so only the new one is visible while recording again.
                foreach (var pb in group) if (pb != null) pb.PauseMotion();
                yield return RecordHold(false);
                if (Aborted) break;
                if (recordedPositions != null)
                {
                    newMovement = true;
                    ShowHandPath(null);
                    group = ApplyTake(strokes);
                }
                else foreach (var pb in group) if (pb != null) pb.ResumeMotion();   // went back: keep the previous movement
            }
            else
            {
                Haptic(0.4f, 0.4f);
                Sfx.Keep();
                Toast(groupMode ? "Kept. They stay a group." : "Kept. Draw your next stroke.");
                RememberGroup(strokes);
                lastPositions = new List<Vector3>(first.RawPositions);
                lastRotations = takeRotations != null ? new List<Quaternion>(takeRotations) : null;
                lastSeconds = first.RecordedDuration;
                lastMode = first.Mode;
                lastLag = first.Lag;
                lastSwing = first.Swing;
                lastSettle = first.Settle;
                lastStretch = first.Stretch;
                lastSource = first;
                lastStart = StartPoint(first.gameObject);
                break;
            }
        }
    }

    // Strokes animated together stay a group. A stroke given a movement of its own leaves its group.
    void RememberGroup(List<GameObject> strokes)
    {
        int id = strokes.Count > 1 ? StrokeInfo.NewGroup() : 0;
        if (strokes.Count == 1 && !newMovement) return;
        if (strokes.Count > 1) GroupsKept++;
        foreach (var s in strokes)
        {
            var info = s != null ? s.GetComponent<StrokeInfo>() : null;
            if (info != null) info.group = id;
        }
    }

    // True when every stroke already moves and they are one group: A then changes their motion without recording.
    static bool AlreadyAGroup(List<GameObject> strokes)
    {
        int id = 0;
        foreach (var s in strokes)
        {
            var info = s.GetComponent<StrokeInfo>();
            var pb = s.GetComponent<GesturePlayback>();
            if (info == null || pb == null || pb.RawPositions == null || info.group == 0 || (id != 0 && info.group != id)) return false;
            id = info.group;
        }
        return true;
    }

    // Several strokes, one movement: record once, the movement travels through the group from where your hand starts.
    public void StartGroup(List<GameObject> strokes)
    {
        strokes = strokes.FindAll(x => x != null);
        if (strokes.Count == 0 || IsRecording) return;
        StartCoroutine(RunGroup(strokes));
    }

    IEnumerator RunGroup(List<GameObject> strokes)
    {
        IsRecording = true;
        currentStroke = strokes[0];
        var before = strokes.ConvertAll(MotionState.Capture);
        bool changed = false;
        picked = true;
        deleteAsked = false;

        newMovement = false;
        bool reopen = strokes.Count == 1 || AlreadyAGroup(strokes);
        var single = reopen ? strokes[0].GetComponent<GesturePlayback>() : null;
        float keptLag = feelLag, keptSwing = feelSwing, keptSettle = feelSettle, keptStretch = feelStretch;
        if (single != null && single.RawPositions != null)
        {
            // Already moving (one stroke, or a group): change it where it is. Grip records a new movement.
            groupMode = strokes.Count > 1;
            motionMode = single.Mode;
            feelLag = single.Lag;
            feelSwing = single.Swing;
            feelSettle = single.Settle;
            feelStretch = single.Stretch;
            takeRotations = single.RawRotations;
            recordedPositions = new List<Vector3>(single.RawPositions);
            recordedRotations = single.RawRotations;
            recordedSeconds = single.RecordedDuration;
            changed = true;
            yield return StyleLoop(strokes, strokes.ConvertAll(s => s.GetComponent<GesturePlayback>()));
            // Those were this stroke's own dials. New strokes keep the ones from before.
            feelLag = keptLag; feelSwing = keptSwing; feelSettle = keptSettle; feelStretch = keptStretch;
        }
        else
        {
            groupMode = true;
            yield return RecordHold(false, true);
            if (!Aborted && recordedPositions == null && pressed == Btn.B) deleteAsked = true;
            else if (!Aborted && recordedPositions != null)
            {
                var group = ApplyTake(strokes);
                changed = true;
                newMovement = true;
                yield return StyleLoop(strokes, group);
            }
            else if (!Aborted) Toast("Group cancelled");
        }
        var drawingForUndo = GetComponent<VRDrawing>();
        if (deleteAsked && !Aborted && drawingForUndo != null)
        {
            yield return DoubleHaptic();
            drawingForUndo.ClearSelection();
            drawingForUndo.DeleteStrokes(strokes, before);
            Sfx.Remove();
        }
        else if (changed && drawingForUndo != null) drawingForUndo.RememberMotion(before);
        picked = false;
        while (AnyHeld()) yield return null;
        groupMode = false;
        var drawing = GetComponent<VRDrawing>();
        if (drawing != null) drawing.ClearSelection();
        Finish();
    }

    // More menu (A on the style screen): the style and, for Rope, how much it bounces. Changes show live and the
    // choice stays for the next strokes.
    public static readonly string[] BounceNames = { "Off", "Soft", "Medium", "Strong" };
    static readonly float[] BounceLag = { 0f, 0.05f, 0.1f, 0.15f };
    static readonly float[] BounceSwing = { 0f, 0.3f, 0.6f, 0.85f };

    // The preset closest to the current follow-through values.
    public int Bounce
    {
        get
        {
            int best = 0;
            float bestError = float.MaxValue;
            for (int i = 0; i < BounceNames.Length; i++)
            {
                float error = Mathf.Abs(feelSwing - BounceSwing[i]) + Mathf.Abs(feelLag - BounceLag[i]);
                if (error < bestError) { bestError = error; best = i; }
            }
            return best;
        }
        set
        {
            int i = Mathf.Clamp(value, 0, BounceNames.Length - 1);
            feelLag = BounceLag[i];
            feelSwing = BounceSwing[i];
        }
    }

    // A on the style screen with Rope: how much it bounces, and which end stays still.
    IEnumerator RopeOptions(List<GesturePlayback> group)
    {
        int row = 0;
        while (!Aborted && group.Count > 0)
        {
            ShowStillDot(!groupMode);
            ShowHandPath(group[0]);
            bool canFlip = group.Exists(p => p != null && !p.IsClosed);   // a ring has no ends to swap
            if (!canFlip) row = 0;
            var labels = canFlip ? new[] { "Bounce", "Still end" } : new[] { "Bounce" };
            var values = canFlip ? new[] { BounceNames[Bounce], group[0].AnchorAtStart ? "Where you began" : "Other end" } : new[] { BounceNames[Bounce] };
            var g = G;
            if (g != null)
                g.ShowList("Rope options", labels, values, row, "", GuideHint.StickUD("Pick"), GuideHint.StickLR("Change"), GuideHint.Grip("Back"));
            yield return WaitFor(Btn.Trigger | Btn.Grip | Btn.A | Btn.Up | Btn.Down | Btn.Left | Btn.Right);
            if (Aborted) yield break;
            if (pressed == Btn.Up || pressed == Btn.Down)
            {
                if (canFlip) row = 1 - row;
            }
            else if (pressed == Btn.Left || pressed == Btn.Right)
            {
                if (row == 0)
                {
                    Bounce = Bounce + (pressed == Btn.Right ? 1 : -1);
                    foreach (var pb in group) if (pb != null) pb.SetFollow(feelLag, feelSwing, feelSettle, feelStretch);
                }
                else foreach (var pb in group) if (pb != null) pb.SetAnchor(!pb.AnchorAtStart);
            }
            else yield break;
        }
    }

    // Record the movement: hold the trigger, move, let go. The stroke stays still meanwhile, so you only see your own
    // movement. Pulse holds the stroke at the point nearest your hand when you start.
    // firstTake: Grip keeps the stroke still, B deletes it, A reuses the last saved movement. Otherwise Grip goes back to the style screen.
    // Sets recordedPositions and recordedRotations; recordedPositions is null if no movement was recorded.
    IEnumerator RecordHold(bool firstTake, bool canDelete = false)
    {
        recordedPositions = null;
        recordedRotations = null;
        while (!Aborted)
        {
            Now = Stage.Perform;
            ShowStillDot(!groupMode && motionMode == StrokeMotionMode.Rope);
            ShowHandPath(null);
            bool canReuse = firstTake && lastPositions != null;
            if (canDelete)
                Say("PERFORM", "Hold the trigger and move", "One movement for what you picked, starting where you begin.",
                    GuideHint.Trigger("Hold and move"), GuideHint.Grip("Cancel"), GuideHint.B("Delete"));
            else if (groupMode)
                Say("PERFORM", "Hold the trigger and move", "One movement for all of them, starting where you begin.",
                    GuideHint.Trigger("Hold and move"), GuideHint.Grip("Back"));
            else if (canReuse)
                Say("PERFORM", "Hold the trigger and move", "Show the stroke how to move.",
                    GuideHint.Trigger("Hold and move"), GuideHint.A("Same as last"), GuideHint.Grip("Keep still"), GuideHint.B("Delete"));
            else if (firstTake)
                Say("PERFORM", "Hold the trigger and move", "Show the stroke how to move.",
                    GuideHint.Trigger("Hold and move"), GuideHint.Grip("Keep still"), GuideHint.B("Delete"));
            else
                Say("PERFORM", "Hold the trigger and move", "Show the stroke its new movement.",
                    GuideHint.Trigger("Hold and move"), GuideHint.Grip("Back"));
            Btn allowed = firstTake || canDelete ? Btn.Trigger | Btn.Grip | Btn.B : Btn.Trigger | Btn.Grip;
            if (canReuse) allowed |= Btn.A;
            yield return WaitFor(allowed);
            if (Aborted || pressed != Btn.Trigger) yield break;

            var rawPos = new List<Vector3>();
            var rawRot = new List<Quaternion>();
            var rawTimes = new List<float>();
            // Each sample is stamped with the time of the frame it was read in, so a dropped frame does not bend the timing.
            Now = Stage.Recording;
            Sfx.RecordStart();
            float started = Time.time, elapsed = 0f;
            var trail = showTrail ? new RecordingTrail(currentStroke, trailColor, trailWidth) : null;

            while (TriggerValue() > 0.3f && elapsed < recordDuration)
            {
                if (Aborted) { if (trail != null) trail.Destroy(); yield break; }
                if (TryReadHand(out Vector3 p, out Quaternion q))
                {
                    rawPos.Add(p);
                    rawRot.Add(q);
                    rawTimes.Add(elapsed);
                    if (trail != null) trail.Add(p);
                }
                var g = G;
                if (g != null)
                    g.ShowRecording("PERFORM", "Recording", "Let go to finish.",
                        elapsed / recordDuration, recordDuration - elapsed);
                yield return null;
                elapsed = Time.time - started;
            }
            Haptic(0.6f, 0.08f);
            Sfx.RecordStop();
            if (trail != null) trail.Destroy();

            if (elapsed < minRecordSeconds || rawPos.Count < 4)
            {
                Toast("Too short. Hold the trigger while you move.");
                continue;
            }

            recordedSeconds = elapsed;
            GestureExporter.RawPositions = rawPos;     // used only if this take is exported
            GestureExporter.RawTimes = rawTimes;
            Resample(rawPos, rawRot, rawTimes, gestureSamples, out recordedPositions, out recordedRotations);
            yield break;
        }
    }

    // Turns samples taken at uneven frame times into evenly spaced samples, so the result does not depend on frame rate.
    static void Resample(List<Vector3> points, List<Quaternion> rots, List<float> times, int count,
                         out List<Vector3> outPoints, out List<Quaternion> outRots)
    {
        outPoints = new List<Vector3>(count);
        outRots = new List<Quaternion>(count);
        float total = times[times.Count - 1];
        if (total <= 0f)
        {
            outPoints.AddRange(points);
            outRots.AddRange(rots);
            return;
        }
        int seg = 0;
        for (int k = 0; k < count; k++)
        {
            float t = total * k / (count - 1);
            while (seg < times.Count - 2 && times[seg + 1] < t) seg++;
            float t0 = times[seg], t1 = times[seg + 1];
            float f = t1 > t0 ? Mathf.Clamp01((t - t0) / (t1 - t0)) : 0f;
            outPoints.Add(Vector3.Lerp(points[seg], points[seg + 1], f));
            outRots.Add(Quaternion.Slerp(rots[seg], rots[seg + 1], f));
        }
    }
}

// Thin line along the controller path while recording. Built with the same tube builder and stroke shader as the brush,
// unlit and without motion, so it renders on the headset without extra shaders. Removed when recording ends.
class RecordingTrail
{
    readonly GameObject go;
    readonly Mesh mesh;
    readonly StrokeMeshBuilder builder = new StrokeMeshBuilder { sides = 6, smoothing = 0.3f, minSpacing = 0.004f, taperLength = 0.02f };
    readonly float width;

    public RecordingTrail(GameObject stroke, Color color, float width, string name = "RecordingTrail")
    {
        this.width = width;
        go = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
        mesh = new Mesh { name = name };
        mesh.MarkDynamic();
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        var source = stroke != null ? stroke.GetComponentInChildren<MeshRenderer>() : null;
        if (source != null)
        {
            var mat = new Material(source.sharedMaterial);
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Lighting", 0f);
            mat.SetFloat("_Amplitude", 0f);
            mat.SetFloat("_RigidMode", 0f);
            mat.SetFloat("_ShakeMode", 0f);
            mat.SetFloat("_Shell", 0f);
            mat.SetFloat("_Gradient", 0f);
            mat.SetFloat("_LightRange", 0f);
            go.GetComponent<MeshRenderer>().sharedMaterial = mat;
        }
    }

    public void Add(Vector3 worldPoint)
    {
        if (!StrokeInfo.Finite(worldPoint)) return;
        if (builder.AddSample(worldPoint, Vector3.up, width) && builder.Count >= 2)
            builder.Build(mesh);
    }

    public void Destroy()
    {
        if (go != null)
        {
            var mat = go.GetComponent<MeshRenderer>().sharedMaterial;
            if (mat != null) Object.Destroy(mat);
            Object.Destroy(go);
        }
        if (mesh != null) Object.Destroy(mesh);
    }
}
