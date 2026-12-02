using System.Collections.Generic;
using UnityEngine;

// How a recorded hand movement animates a stroke.
// Rope  = one end stays still (the anchor) and the movement runs down the stroke to the free end, which moves as far as
//         your hand did. Like shaking a rope you hold at one end. On a closed shape the join stays still.
// Pulse = the stroke stays in place and moves as one solid object. It is held at the point nearest your hand when you start
//         recording: that point follows your hand and the stroke turns around its own center. Wrist twist turns it too.
//         It never bends and never leaves its place.
// Wave  = the whole stroke does what your hand did, at about three quarters of its size, with a short lag running along
//         it (WaveRipple.cs).
// Jump  = jump rope: both ends stay still and your movement swings the middle, travelling from one end to the other.
// Lag   = old style, kept only so old data still loads. Not offered in the app.
// Shake = grab and shake: the point you held moved with your hand and the rest of the stroke swung and settled like a
//         flexible wire. Recorded by StrokeShaker and played back from a texture.
// On screen, Pulse is called "Turn" and Wave is called "Follow" (see ModeTitle).
public enum StrokeMotionMode { Wave, Pulse, Lag, Rope, Shake, Jump }    // saved as numbers: only add at the end

// Loop: the movement repeats (a straight drift from start to end is removed so it joins up).
// BackAndForth: the movement plays forward then backward, so a sweep keeps its full path.
// Auto: back and forth when the hand ended far from where it started (a sweep), loop otherwise.
public enum LoopShape { Auto, Loop, BackAndForth }

public class GesturePlayback : MonoBehaviour
{
    // Settings read when Init runs. GestureRecorder copies its inspector values into these before recording.
    public static float LagDelay = 0.03f;
    public static float LagPower = 1.6f;
    public static float RopeDelay = 0.2f;        // Rope: cycles of delay from the anchor to the free end
    public static bool RopeAnchorAtStart = true; // Rope: true = the end where you started drawing stays still
    public static bool RopePinFarEnd = true;     // Rope: the end farthest from the grab point stays still
    public static float TiltGain = 1f;           // Pulse: 1 = the held point moves about as far as your hand did
    public static float TwistGain = 1f;          // Pulse: 1 = the stroke turns as much as you turned your wrist
    public static float MaxTiltDegrees = 70f;
    public static bool AnchoredEnds = false;     // Wave: false = stroke ends move at three quarters strength, true = ends stay still
    public static bool Lighting = false;
    public static bool UseCpuBaseline = false;   // true = same math on the CPU, for the performance comparison
    public static float Amplitude = 0.1f;        // meters, used only when FaithfulScale is off
    public static float DefaultSpeed = 0.2f;     // loops per second, used only when the recording length is unknown
    public static float Variation = 0.15f;       // 0 = every cycle identical. About 0.15 = slight drift in size and timing
    public static LoopShape LoopMode = LoopShape.Auto;
    public static bool ExportOnInit = false;
    public static string ExportLabel = "take";
    // Follow-through for Rope (see FollowThrough.cs). All 0 = plain Rope.
    public static float FollowLag = 0f;     // extra seconds the free end trails behind
    public static float FollowSwing = 0f;   // 0 to 1, how far it swings past and back
    public static float FollowSettle = 0f;  // seconds of stillness after the movement
    public static float FollowStretch = 0f; // 0 to 1, fast parts get longer and thinner (open strokes)

    // Faithful replay: the stroke moves by the real distance your hand moved, and one loop lasts as long as the recording.
    public static bool FaithfulScale = true;
    public static float ScaleGain = 1f;
    public static bool UseRecordedTime = true;
    public const float MinAmplitude = 0.02f;
    public const float MaxAmplitude = 0.6f;

    // The styles the app offers, in the order the thumbstick cycles through them.
    public static readonly StrokeMotionMode[] Styles = { StrokeMotionMode.Rope, StrokeMotionMode.Pulse, StrokeMotionMode.Wave, StrokeMotionMode.Jump };

    // How much of the hand's movement Wave and Jump rope use, so a big movement does not throw the stroke around.
    public const float WaveShare = 0.75f;    // Wave: three quarters of the hand
    public const float WaveReach = 0.8f;     // Wave: and never much more than this part of the stroke's size
    public const float JumpReach = 0.5f;     // Jump rope: the middle swings at most this part of the stroke's size

    public StrokeMotionMode Mode { get; private set; }
    public Vector3[] Offsets { get; private set; }       // detrended gesture divided by MaxDeviation (the motion texture)
    public Quaternion[] Rotations { get; private set; }  // Pulse: rotation of the stroke over one loop (stroke space)
    public List<Vector3> RawPositions { get; private set; }
    public List<Quaternion> RawRotations { get; private set; }   // hand turns for Pulse (null if not recorded)
    public float Speed { get; private set; }
    public float MaxDeviation { get; private set; }      // farthest the hand got from where it started, in meters
    public float RecordedDuration { get; private set; }
    public bool IsClosed { get; private set; }
    public bool PingPong { get; private set; }           // true = plays forward then backward
    public float StrokeLength { get; private set; }
    public Vector3 Pivot { get; private set; }           // center of the stroke, stroke space
    public float Radius { get; private set; }
    public float GrabU { get; private set; } = 1f;       // where along the stroke it was held (0 start, 1 end)
    public bool Paused { get; private set; }             // true while the stroke is being recorded again
    public bool PinFar { get; private set; } = true;     // Rope: far end stays still (copied from RopePinFarEnd at Init)
    // Rope: which end of this stroke stays still. Starts as RopeAnchorAtStart and is kept when the stroke is recorded again.
    public bool AnchorAtStart { get; private set; }
    bool anchorChosen;

    Vector3[] centerline;
    float[] centerlineU;

    // Grab and shake recording (frame-major, StrokeShaker.Nodes per frame).
    Vector3[] shakeData;
    int shakeFrames;
    public bool HasShake { get { return shakeData != null && shakeFrames > 0; } }
    public float ShakeDuration { get; private set; }
    public float GestureSpeed { get; private set; }      // loops per second for Pulse and Wave (from the hand path)
    float speedFactor = 1f;                              // thumbstick faster/slower, applied to every style

    // The loop position is kept as "phase at clockStart, plus time since then", so changing speed does not jump.
    float clockStart, startPhase;
    public float PlaybackPhase { get { return startPhase + (Time.time - clockStart) * Speed; } }

    // Created by this component, so it has to destroy them: Unity does not free them with the stroke.
    // Travelling light (same numbers the shader uses).
    public float LightLow { get; private set; }
    public float LightRange { get; private set; }
    const float LightStep = 0.03f;

    Texture2D motionTex, rotTex, shakeTex, followTex;

    // Follow-through bake for Rope (null = plain Rope).
    Vector3[] followData;
    int followFrames;
    float followLoopSeconds, followLightLow, followLightRange;
    float[] followThin;   // stretch per point per frame (null = no stretch)
    public bool HasFollow { get { return followData != null; } }
    public bool WaveGlides { get { return waveMove != null && waveMove.seconds > waveMove.recorded; } }
    public float Lag { get; private set; }
    public float Swing { get; private set; }
    public float Settle { get; private set; }
    public float Stretch { get; private set; }
    // How strongly this stroke follows its movement (Rope and Wave). 1 = as recorded. Set by painting in a group.
    public float Amount { get; private set; } = 1f;
    bool UsesFollow(StrokeMotionMode mode) { return mode == StrokeMotionMode.Rope && HasFollow; }

    // Wave and Jump rope: one loop each, baked like follow-through (see WaveRipple.cs).
    Texture2D waveTex;
    Vector3[] waveData;
    WaveRipple.Movement waveMove;
    float waveSpread;           // lag of the farthest point, in loops
    float waveLightRange;
    Texture2D jumpTex;
    Vector3[] jumpData;
    float jumpLightRange;
    public float StrokeSize { get; private set; }       // corner to corner of the box around the drawn line, meters
    static bool Travels(StrokeMotionMode mode) { return mode == StrokeMotionMode.Wave || mode == StrokeMotionMode.Jump; }
    Vector3[] TravelData(StrokeMotionMode mode) { return mode == StrokeMotionMode.Jump ? jumpData : waveData; }
    bool UsesWave(StrokeMotionMode mode) { return Travels(mode) && TravelData(mode) != null; }
    bool UsesBake(StrokeMotionMode mode) { return UsesFollow(mode) || UsesWave(mode); }
    Vector3[] BakeData(StrokeMotionMode mode) { return UsesWave(mode) ? TravelData(mode) : (UsesFollow(mode) ? followData : null); }
    int BakeFrames(StrokeMotionMode mode) { return UsesWave(mode) ? WaveRipple.Frames : followFrames; }
    readonly List<Material> ownMaterials = new List<Material>();

    // ---------- style parameters ----------

    public void Parameters(StrokeMotionMode mode, out float density, out float power, out int envelope, out float amplitude, out bool rigid)
    {
        // Shake without a recording falls back to Pulse.
        if (mode == StrokeMotionMode.Shake && !HasShake) mode = StrokeMotionMode.Pulse;
        rigid = mode == StrokeMotionMode.Pulse && FaithfulScale;
        switch (mode)
        {
            case StrokeMotionMode.Pulse: density = 0f; power = 1f; break;
            case StrokeMotionMode.Lag: density = LagDelay; power = LagPower; break;
            case StrokeMotionMode.Rope: density = RopeDelay; power = 1f; break;
            default:
                density = waveSpread;
                power = 1f;
                break;
        }
        envelope = EnvelopeFor(mode);
        amplitude = AmplitudeFor(mode);
        if (mode == StrokeMotionMode.Jump) density = waveSpread;
    }

    public float AmplitudeFor(StrokeMotionMode mode)
    {
        if (Travels(mode) && StrokeSize > 0f)
        {
            float hand = FaithfulScale ? Mathf.Clamp(MaxDeviation * ScaleGain, MinAmplitude, MaxAmplitude) : Amplitude;
            if (mode == StrokeMotionMode.Jump)
            {
                float most = Mathf.Max(JumpReach * StrokeSize, 0.03f);
                return most * (float)System.Math.Tanh(hand / most) * Amount;
            }
            float wanted = WaveShare * hand, limit = Mathf.Max(WaveReach * StrokeSize, 0.03f);
            return wanted / Mathf.Pow(1f + Mathf.Pow(wanted / limit, 4f), 0.25f) * Amount;   // untouched until near the limit
        }
        if (!FaithfulScale) return Amplitude * Amount;
        return Mathf.Clamp(MaxDeviation * ScaleGain, MinAmplitude, MaxAmplitude) * Amount;
    }

    // 0 = ends at three quarters strength, 1 = ends still, 2 = no envelope, 3/4 = rope anchored at start/end, 5 = rope on a loop.
    public int EnvelopeFor(StrokeMotionMode mode)
    {
        if (mode == StrokeMotionMode.Rope) return IsClosed ? 5 : (AnchorAtStart ? 3 : 4);
        if (mode == StrokeMotionMode.Jump) return 1;                                // both ends still
        if (FaithfulScale && mode == StrokeMotionMode.Pulse) return 2;
        if (mode == StrokeMotionMode.Wave && IsClosed && !AnchoredEnds) return 2;   // a ring has no ends to damp
        return AnchoredEnds ? 1 : 0;
    }

    // ---------- setup ----------

    // Original entry point, kept so existing callers still work.
    public void Init(List<Vector3> positions, bool waveMode)
    {
        Init(positions, waveMode ? StrokeMotionMode.Wave : StrokeMotionMode.Pulse);
    }

    // positions: hand path in world space. duration: seconds the recording lasted (one loop takes that long).
    // rotations: hand orientation for each position (optional, used by Pulse for wrist twist).
    // grabPoint: where the hand was when recording started (optional). Pulse holds the stroke at its nearest point.
    //            Without it, Pulse holds the point farthest from the center.
    public void Init(List<Vector3> positions, StrokeMotionMode mode, float duration = 0f,
                     List<Quaternion> rotations = null, Vector3? grabPoint = null)
    {
        if (positions == null || positions.Count < 2) return;

        Mode = mode;
        if (!anchorChosen) { AnchorAtStart = RopeAnchorAtStart; anchorChosen = true; }
        RawPositions = new List<Vector3>(positions);
        RawRotations = rotations != null ? new List<Quaternion>(rotations) : null;
        RecordedDuration = duration;

        int n = positions.Count;
        Vector3 startPos = positions[0];
        Vector3 endPos = positions[n - 1];
        var offsets = new Vector3[n];
        var worldOffsets = new Vector3[n];

        float maxDist = 0.01f;
        foreach (var p in positions) maxDist = Mathf.Max(maxDist, Vector3.Distance(startPos, p));
        MaxDeviation = maxDist;

        float drift = Vector3.Distance(startPos, endPos);
        PingPong = LoopMode == LoopShape.BackAndForth || (LoopMode == LoopShape.Auto && drift > 0.05f && drift > 0.6f * maxDist);
        // One cycle = the recording once (loop) or there and back (back and forth), at the real speed.
        float cycle = PingPong ? 2f * duration : duration;
        GestureSpeed = (UseRecordedTime && duration > 0.05f) ? 1f / cycle : DefaultSpeed;
        shakeData = null;
        shakeFrames = 0;
        speedFactor = 1f;
        Speed = NaturalSpeed(mode);
        clockStart = Time.time;     // a new take plays from its beginning
        startPhase = 0f;

        for (int i = 0; i < n; i++)
        {
            float t = (float)i / (n - 1);
            // Loop: remove the straight drift so the end joins the start. Back and forth: keep the whole path.
            worldOffsets[i] = PingPong ? positions[i] - startPos : positions[i] - Vector3.Lerp(startPos, endPos, t);
        }
        if (!PingPong) SmoothSeam(worldOffsets);
        for (int i = 0; i < n; i++)
            offsets[i] = transform.InverseTransformVector(worldOffsets[i] / maxDist);
        Offsets = offsets;
        MeasureHandSpeed();
        var path = new Vector3[n];      // Wave repeats the hand path as it was
        for (int i = 0; i < n; i++) path[i] = transform.InverseTransformVector((positions[i] - startPos) / maxDist);
        float recorded = duration > 0.05f ? duration : 1f / DefaultSpeed;
        waveMove = WaveRipple.Prepare(path, drift > WaveRipple.GlideGap, recorded);
        waveData = null;      // baked in SetFollow, once the stroke's shape is known

        var filters = GetComponentsInChildren<MeshFilter>();
        ReadStrokeShape(filters);

        Rotations = BuildRotations(worldOffsets, rotations, grabPoint);
        GrabU = FindGrabU(grabPoint);
        PinFar = RopePinFarEnd;
        Paused = false;

        if (motionTex != null) Destroy(motionTex);
        if (rotTex != null) Destroy(rotTex);
        motionTex = new Texture2D(n, 1, TextureFormat.RGBAFloat, false);
        motionTex.wrapMode = TextureWrapMode.Repeat;
        motionTex.filterMode = FilterMode.Bilinear;
        rotTex = new Texture2D(n, 1, TextureFormat.RGBAFloat, false);
        rotTex.wrapMode = TextureWrapMode.Repeat;
        rotTex.filterMode = FilterMode.Bilinear;
        for (int i = 0; i < n; i++)
        {
            motionTex.SetPixel(i, 0, new Color(offsets[i].x, offsets[i].y, offsets[i].z, 1f));
            var q = Rotations[i];
            rotTex.SetPixel(i, 0, new Color(q.x, q.y, q.z, q.w));
        }
        motionTex.Apply();
        rotTex.Apply();

        Parameters(mode, out float density, out float power, out int envelope, out float amplitude, out bool rigid);

        foreach (var r in GetComponentsInChildren<MeshRenderer>())
        {
            Material mat = r.material;     // this renderer's own copy, made once
            if (!ownMaterials.Contains(mat)) ownMaterials.Add(mat);
            mat.SetTexture("_MotionTex", motionTex);
            mat.SetTexture("_RotTex", rotTex);
            mat.SetVector("_Pivot", Pivot);
            SetClock(mat);
            mat.SetFloat("_Length", StrokeLength);
            mat.SetFloat("_Lighting", Lighting ? 1f : 0f);
            mat.SetFloat("_Variation", Variation);
            mat.SetFloat("_GrabU", GrabU);
            mat.SetFloat("_PinFar", PinFar ? 1f : 0f);
            mat.SetFloat("_PingPong", PingPong ? 1f : 0f);
            ApplyToMaterial(mat, density, power, envelope, amplitude, rigid);
        }
        SetMotionBounds();

        var oldCpu = GetComponent<GesturePlaybackCPU>();
        if (oldCpu != null) Destroy(oldCpu);
        if (UseCpuBaseline)
        {
            var cpu = gameObject.AddComponent<GesturePlaybackCPU>();
            cpu.Init(offsets, density, power, envelope, Speed, amplitude, rigid, Rotations, Pivot, PingPong);
            cpu.SetGrab(GrabU, PinFar);
        }
        SetFollow(FollowLag, FollowSwing, FollowSettle, FollowStretch);

        if (ExportOnInit)
            GestureExporter.Export(this, ExportLabel);
    }

    float NaturalSpeed(StrokeMotionMode mode)
    {
        if (mode == StrokeMotionMode.Shake && HasShake) return 1f / Mathf.Max(ShakeDuration, 0.1f);
        if (UsesFollow(mode)) return 1f / Mathf.Max(followLoopSeconds, 0.05f);   // Settle makes the loop longer
        if (Travels(mode) && waveData != null) return 1f / waveMove.seconds;      // forward, and the glide back
        return GestureSpeed;
    }

    // Sets the follow-through dials for Rope and bakes them (a few milliseconds). All 0 = plain Rope again.
    public void SetFollow(float lag, float swing, float settle, float stretch = 0f)
    {
        Lag = Mathf.Max(0f, lag);
        Swing = Mathf.Clamp01(swing);
        Settle = Mathf.Max(0f, settle);
        Stretch = Mathf.Clamp01(stretch);
        if (followTex != null) Destroy(followTex);
        followTex = null;
        followData = null;
        if (Offsets != null && (!FollowThrough.IsOff(Lag, Swing, Settle) || Stretch > 0f))
        {
            followData = FollowThrough.Bake(Offsets, AmplitudeFor(StrokeMotionMode.Rope), PingPong, 1f / Mathf.Max(GestureSpeed, 0.0001f),
                                            RopeDelay, EnvelopeFor(StrokeMotionMode.Rope), Lag, Swing, Settle,
                                            out followFrames, out followLoopSeconds);
            followThin = null;
            if (Stretch > 0f)
            {
                var rest = new Vector3[FollowThrough.Points];
                for (int i = 0; i < rest.Length; i++) rest[i] = CenterlineAt(i / (FollowThrough.Points - 1f));
                followThin = FollowThrough.AddStretch(followData, followFrames, rest, Stretch, EnvelopeFor(StrokeMotionMode.Rope));
            }
            followTex = new Texture2D(FollowThrough.Points, followFrames, TextureFormat.RGBAFloat, false);
            followTex.wrapMode = TextureWrapMode.Clamp;
            followTex.wrapModeV = TextureWrapMode.Repeat;
            followTex.filterMode = FilterMode.Bilinear;
            var pixels = new Color[followData.Length];
            for (int i = 0; i < followData.Length; i++)
                pixels[i] = new Color(followData[i].x, followData[i].y, followData[i].z, followThin != null ? followThin[i] : 0f);
            followTex.SetPixels(pixels);
            followTex.Apply();
            MeasureFollowSpeed();
        }
        BakeWave();
        SetMotionBounds();
        SetMode(Mode);
    }

    void BakeWave()
    {
        if (waveTex != null) Destroy(waveTex);
        if (jumpTex != null) Destroy(jumpTex);
        waveTex = jumpTex = null;
        waveData = jumpData = null;
        if (waveMove == null || StrokeLength <= 0f) return;

        float scale = AmplitudeFor(StrokeMotionMode.Wave);
        waveSpread = WaveRipple.Spread(waveMove, scale, StrokeLength, IsClosed);
        waveData = WaveRipple.Bake(waveMove, scale, waveSpread, IsClosed, AnchoredEnds);
        waveLightRange = Mathf.Max(1.6f * scale * waveMove.fast, 0.001f);    // a soft glow where it moves fastest
        waveTex = TravelTexture(waveData);

        float swing = AmplitudeFor(StrokeMotionMode.Jump);
        jumpData = WaveRipple.Bake(waveMove, swing, waveSpread, false, true);
        jumpLightRange = Mathf.Max(1.6f * swing * waveMove.fast, 0.001f);
        jumpTex = TravelTexture(jumpData);
    }

    static Texture2D TravelTexture(Vector3[] data)
    {
        var tex = new Texture2D(WaveRipple.Points, WaveRipple.Frames, TextureFormat.RGBAFloat, false);
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.wrapModeV = TextureWrapMode.Repeat;
        tex.filterMode = FilterMode.Bilinear;
        var pixels = new Color[data.Length];
        for (int i = 0; i < data.Length; i++) pixels[i] = new Color(data[i].x, data[i].y, data[i].z, 0f);
        tex.SetPixels(pixels);
        tex.Apply();
        return tex;
    }

    // Call after the stroke was moved from oldPosition to newPosition and turned by 'turn'. The drawn motion is stored in
    // stroke space and follows by itself; this moves the recorded hand path too, so saving, copying and undo agree.
    public void Relocate(Vector3 oldPosition, Vector3 newPosition, Quaternion turn)
    {
        if (RawPositions != null)
            for (int i = 0; i < RawPositions.Count; i++)
                RawPositions[i] = newPosition + turn * (RawPositions[i] - oldPosition);
        if (RawRotations != null)
            for (int i = 0; i < RawRotations.Count; i++)
                RawRotations[i] = turn * RawRotations[i];
    }

    // Puts the still end of a Rope stroke where drawing started, or at the other end. No effect on closed shapes.
    public void SetAnchor(bool atStart)
    {
        AnchorAtStart = atStart;
        anchorChosen = true;
        if (Offsets != null) SetFollow(Lag, Swing, Settle, Stretch);   // re-bakes for the new end and updates the materials
    }

    // Changes how strongly this stroke follows its movement, keeping its dials. 0.25 = stiff, 2 = loose.
    public void SetAmount(float amount)
    {
        Amount = Mathf.Clamp(amount, 0.1f, 2f);
        SetFollow(Lag, Swing, Settle, Stretch);   // re-bakes in meters and updates the materials
    }

    // Light for follow-through: from how fast the free end moves over the loop (same rule as MeasureHandSpeed).
    void MeasureFollowSpeed()
    {
        const int n = 240;
        float sum = 0f, peak = 0f;
        for (int i = 0; i < n; i++)
        {
            float s = FollowSpeed(1f, i / (float)n) / Mathf.Max(AmplitudeFor(StrokeMotionMode.Rope), 1e-5f);
            sum += s;
            peak = Mathf.Max(peak, s);
        }
        followLightLow = sum / n;
        followLightRange = peak > 0.01f ? Mathf.Max(peak - followLightLow, 0.5f * peak) : 0f;
        // The shader works in meters, so scale back.
        float amp = AmplitudeFor(StrokeMotionMode.Rope);
        followLightLow *= amp;
        followLightRange *= amp;

    }

    float FollowSpeed(float u, float x)
    {
        return (GesturePlaybackCPU.SampleFollow(followData, followFrames, u, x)
              - GesturePlaybackCPU.SampleFollow(followData, followFrames, u, x - LightStep)).magnitude / LightStep;
    }

    // Stores a grab-and-shake recording and makes it available as the Shake style.
    public void SetShake(Vector3[] data, int frames, float duration)
    {
        shakeData = data;
        shakeFrames = frames;
        ShakeDuration = duration;
        if (shakeTex != null) Destroy(shakeTex);
        var tex = shakeTex = new Texture2D(StrokeShaker.Nodes, frames, TextureFormat.RGBAFloat, false);
        tex.wrapMode = TextureWrapMode.Repeat;
        tex.filterMode = FilterMode.Bilinear;
        for (int f = 0; f < frames; f++)
            for (int i = 0; i < StrokeShaker.Nodes; i++)
            {
                Vector3 d = data[f * StrokeShaker.Nodes + i];
                tex.SetPixel(i, f, new Color(d.x, d.y, d.z, 1f));
            }
        tex.Apply();
        foreach (var r in GetComponentsInChildren<MeshRenderer>())
        {
            r.material.SetTexture("_ShakeTex", tex);
            r.material.SetFloat("_ShakeNodes", StrokeShaker.Nodes);
        }
        var cpu = GetComponent<GesturePlaybackCPU>();
        if (cpu != null) cpu.SetShake(data, frames);
        SetMotionBounds();
        SetMode(Mode);
    }

    void SetClock(Material mat)
    {
        mat.SetFloat("_ClockStart", clockStart);
        mat.SetFloat("_StartPhase", startPhase);
        mat.SetFloat("_Speed", Speed);
    }

    float HandSpeedAt(float x)
    {
        return (GesturePlaybackCPU.SampleSequence(Offsets, x, PingPong)
              - GesturePlaybackCPU.SampleSequence(Offsets, x - LightStep, PingPong)).magnitude / LightStep;
    }

    // Light starts above the average speed, so a steady movement leaves the stroke its own color and only the fast
    // parts of the recording light up.
    void MeasureHandSpeed()
    {
        const int n = 240;
        float sum = 0f, peak = 0f;
        for (int i = 0; i < n; i++)
        {
            float s = HandSpeedAt(i / (float)n);
            sum += s;
            peak = Mathf.Max(peak, s);
        }
        LightLow = sum / n;
        LightRange = peak > 0.01f ? Mathf.Max(peak - LightLow, 0.5f * peak) : 0f;
    }

    // How much light the point at u shows at loop phase timeOffset, 0 to 1 (without the cycle-to-cycle variation).
    public float LightAt(StrokeMotionMode mode, float u, float timeOffset)
    {
        if (LightRange <= 0f || mode == StrokeMotionMode.Shake) return 0f;
        if (UsesWave(mode))
        {
            var data = TravelData(mode);
            float moved = (GesturePlaybackCPU.SampleFollow(data, WaveRipple.Frames, u, timeOffset)
                         - GesturePlaybackCPU.SampleFollow(data, WaveRipple.Frames, u, timeOffset - LightStep)).magnitude / LightStep;
            return Mathf.Clamp01(moved / (mode == StrokeMotionMode.Jump ? jumpLightRange : waveLightRange));
        }
        if (UsesFollow(mode))
        {
            GesturePlaybackCPU.Timing(u, RopeDelay, 1f, EnvelopeFor(mode), GrabU, PinFar, out float unused, out float ua);
            return followLightRange > 0f ? Mathf.Clamp01((FollowSpeed(u, timeOffset) - followLightLow * ua) / followLightRange) : 0f;
        }
        Parameters(mode, out float density, out float power, out int envelope, out float amplitude, out bool rigid);
        float time = timeOffset, strength = 1f;
        if (!rigid)
        {
            GesturePlaybackCPU.Timing(u, density, power, envelope, GrabU, PinFar, out float delay, out strength);
            time = timeOffset - delay;
        }
        return Mathf.Clamp01((HandSpeedAt(time) - LightLow) / LightRange) * Mathf.Clamp01(strength);
    }

    // Where the hand was (world space) at the moment of the recording the stroke is showing now: for Wave its first
    // point, for Rope its free end (which runs behind by the Rope delay and bounce lag), for Pulse the whole stroke.
    public bool TryHandPoint(float phase, out Vector3 point)
    {
        point = Vector3.zero;
        if (RawPositions == null || RawPositions.Count < 2 || Offsets == null) return false;
        if (Travels(Mode) && waveMove != null)
        {
            float seconds = Mathf.Repeat(phase, 1f) * waveMove.seconds;
            if (seconds <= waveMove.recorded || !WaveGlides) point = HandAt(seconds / waveMove.recorded);
            else point = Vector3.Lerp(HandAt(1f), HandAt(0f), Mathf.SmoothStep(0f, 1f, (seconds - waveMove.recorded) / WaveRipple.GlideSeconds));
            return true;
        }
        float cycle = 1f / Mathf.Max(GestureSpeed, 0.0001f);
        float x = phase;
        if (UsesFollow(Mode))
        {
            float t = Mathf.Repeat(phase * followLoopSeconds - (RopeDelay * cycle + Lag), followLoopSeconds);
            x = t < cycle ? t / cycle : 0f;        // settling: the hand is back at the start
        }
        else if (Mode == StrokeMotionMode.Rope) x = phase - RopeDelay;
        x = Mathf.Repeat(x, 1f);
        if (PingPong) x = 1f - Mathf.Abs(2f * x - 1f);
        point = HandAt(x);
        return true;
    }

    // The recorded hand position at part x of the recording (0 to 1).
    Vector3 HandAt(float x)
    {
        int last = RawPositions.Count - 1;
        float p = Mathf.Clamp01(x) * last;
        int i = Mathf.Min(Mathf.FloorToInt(p), last - 1);
        return Vector3.Lerp(RawPositions[i], RawPositions[i + 1], p - i);
    }

    // Plays in step with another stroke, a given part of a loop behind it.
    public void FollowClock(float sourcePhase, float sourceSpeed, float lag)
    {
        SetSpeed(sourceSpeed);
        startPhase = sourcePhase - lag;
        clockStart = Time.time;
        foreach (var r in GetComponentsInChildren<MeshRenderer>())
            SetClock(r.material);
    }

    // The shader moves vertices outside the resting mesh. Unity skips drawing a stroke whose box is off screen, so the
    // box has to cover everywhere any style can take it.
    void SetMotionBounds()
    {
        float reach = 0f;
        foreach (var o in Offsets) reach = Mathf.Max(reach, o.magnitude);
        float amplitude = 0f;
        foreach (var style in Styles) amplitude = Mathf.Max(amplitude, AmplitudeFor(style));
        reach *= amplitude;
        if (HasShake)
            foreach (var d in shakeData) reach = Mathf.Max(reach, d.magnitude);
        if (HasFollow)
            foreach (var d in followData) reach = Mathf.Max(reach, d.magnitude);   // Swing can go past the hand
        if (waveData != null)
            foreach (var d in waveData) reach = Mathf.Max(reach, d.magnitude);
        if (jumpData != null)
            foreach (var d in jumpData) reach = Mathf.Max(reach, d.magnitude);

        reach *= 1f + Variation;

        foreach (var r in GetComponentsInChildren<MeshRenderer>())
        {
            var filter = r.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) continue;
            Mesh mesh = filter.sharedMesh;
            Bounds box = mesh.bounds;
            var fromCenter = new List<Vector3>();
            mesh.GetUVs(1, fromCenter);
            float thickness = 0f;
            foreach (var a in fromCenter) thickness = Mathf.Max(thickness, a.magnitude);
            box.Expand(2f * (reach + thickness));         // Rope, Wave, Shake: points are displaced and rings tilt
            float radius = 0f;                            // Pulse: the stroke turns around its pivot
            foreach (var v in mesh.vertices) radius = Mathf.Max(radius, (v - Pivot).magnitude);
            box.Encapsulate(new Bounds(Pivot, Vector3.one * (2f * radius)));
            r.localBounds = box;
        }
    }

    void ApplyToMaterial(Material mat, float density, float power, int envelope, float amplitude, bool rigid)
    {
        bool shake = Mode == StrokeMotionMode.Shake && HasShake;
        mat.SetFloat("_ShakeMode", (shake && !UseCpuBaseline) ? 1f : 0f);
        bool follow = UsesFollow(Mode);
        bool wave = UsesWave(Mode);
        mat.SetTexture("_FollowTex", wave ? (Mode == StrokeMotionMode.Jump ? jumpTex : waveTex) : followTex);
        mat.SetFloat("_Variation", Travels(Mode) ? 0f : Variation);
        mat.SetFloat("_FollowMode", ((follow || wave) && !UseCpuBaseline) ? 1f : 0f);
        mat.SetFloat("_Stretch", follow && followThin != null ? 1f : 0f);
        mat.SetFloat("_LightLow", wave ? 0f : (follow ? followLightLow : LightLow));
        float travelLight = Mode == StrokeMotionMode.Jump ? jumpLightRange : waveLightRange;
        mat.SetFloat("_LightRange", wave ? (LightRange > 0f ? travelLight : 0f) : (follow ? followLightRange : LightRange));
        mat.SetFloat("_WaveDensity", density);
        mat.SetFloat("_DelayPower", power);
        mat.SetFloat("_EnvelopeMode", envelope);
        // CPU baseline does the motion itself, so the shader must not add it a second time.
        mat.SetFloat("_RigidMode", (rigid && !UseCpuBaseline) ? 1f : 0f);
        mat.SetFloat("_Amplitude", UseCpuBaseline ? 0f : amplitude);
    }

    // Position along the stroke (0 to 1) nearest the grab point. Without one: the end of the stroke.
    float FindGrabU(Vector3? grabPoint)
    {
        if (!grabPoint.HasValue || centerline == null || centerline.Length == 0) return 1f;
        Vector3 local = transform.InverseTransformPoint(grabPoint.Value);
        float best = float.MaxValue, u = 1f;
        for (int i = 0; i < centerline.Length; i++)
        {
            float d = (centerline[i] - local).sqrMagnitude;
            if (d < best) { best = d; u = centerlineU[i]; }
        }
        return u;
    }

    // Stops the motion while the stroke is recorded again, so only the new movement is visible.
    public void PauseMotion()
    {
        Paused = true;
        foreach (var r in GetComponentsInChildren<MeshRenderer>())
        {
            r.material.SetFloat("_Amplitude", 0f);
            r.material.SetFloat("_RigidMode", 0f);
            r.material.SetFloat("_ShakeMode", 0f);
            r.material.SetFloat("_LightRange", 0f);
        }
        var cpu = GetComponent<GesturePlaybackCPU>();
        if (cpu != null) cpu.enabled = false;
    }

    public void ResumeMotion()
    {
        Paused = false;
        var cpu = GetComponent<GesturePlaybackCPU>();
        if (cpu != null) cpu.enabled = true;
        SetMode(Mode);
    }

    // The motion at one point right now, the same as the shader draws it (used by attached strokes).
    // displacement: offset of that point in stroke space. rotation: Pulse turns the whole stroke around Pivot.
    public bool CurrentMotion(float u, out Vector3 displacement, out Quaternion rotation)
    {
        displacement = Vector3.zero;
        rotation = Quaternion.identity;
        if (Paused || Offsets == null) return false;
        float t = PlaybackPhase;
        float variation = Travels(Mode) ? 0f : Variation;
        float vary = 1f + variation * Mathf.Sin(t * 6.2831853f * 0.37f + 1.3f);
        t += variation * 0.04f * Mathf.Sin(t * 6.2831853f * 0.23f);
        if (Mode == StrokeMotionMode.Shake && HasShake)
        {
            displacement = GesturePlaybackCPU.SampleShake(shakeData, shakeFrames, u, t) * vary;
            return true;
        }
        Parameters(Mode, out float density, out float power, out int envelope, out float amplitude, out bool rigid);
        if (rigid)
        {
            Quaternion q = GesturePlaybackCPU.SampleQuat(Rotations, t, PingPong);
            rotation = Quaternion.SlerpUnclamped(Quaternion.identity, q, vary);
            return true;
        }
        displacement = MotionAt(Mode, u, t) * vary;
        return true;
    }

    // Softens the join where the loop wraps from the end back to the start, so the motion does not jerk once per cycle.
    static void SmoothSeam(Vector3[] v)
    {
        int n = v.Length;
        if (n < 12) return;
        int k = Mathf.Max(3, n / 20);      // samples on each side of the join that get smoothed
        int m = Mathf.Max(1, k / 2);       // averaging half width
        var copy = (Vector3[])v.Clone();
        for (int d = -k; d < k; d++)
        {
            int i = ((d % n) + n) % n;
            Vector3 sum = Vector3.zero;
            for (int j = -m; j <= m; j++) sum += copy[((i + j) % n + n) % n];
            float w = 1f - Mathf.Abs(d + 0.5f) / k;   // strongest right at the join
            v[i] = Vector3.Lerp(copy[i], sum / (2 * m + 1), Mathf.Clamp01(w));
        }
    }

    // Finds the stroke's centerline, length, center and whether it is a loop.
    void ReadStrokeShape(MeshFilter[] filters)
    {
        var info = GetComponent<StrokeInfo>();
        var pts = new List<Vector3>();
        if (info != null && info.centerline.Count >= 2)
        {
            pts.AddRange(info.centerline);
        }
        else if (filters.Length > 0)
        {
            // Older flat ribbon strokes: pairs of left/right vertices. Also give them the uv the shader needs.
            Mesh mesh = filters[0].mesh;
            Vector3[] v = mesh.vertices;
            int pairs = v.Length / 2;
            for (int i = 0; i < pairs; i++) pts.Add((v[2 * i] + v[2 * i + 1]) * 0.5f);
            foreach (var f in filters)
            {
                Mesh m = f.mesh;
                Vector3[] verts = m.vertices;
                var uvs = new Vector2[verts.Length];
                int pc = verts.Length / 2;
                for (int i = 0; i < verts.Length; i++)
                    uvs[i] = new Vector2((float)(i / 2) / (pc > 0 ? pc : 1), 0f);
                m.uv = uvs;
            }
        }

        centerline = pts.ToArray();
        centerlineU = new float[centerline.Length];
        float len = 0f;
        for (int i = 1; i < centerline.Length; i++)
        {
            len += Vector3.Distance(centerline[i], centerline[i - 1]);
            centerlineU[i] = len;
        }
        for (int i = 0; i < centerlineU.Length; i++) centerlineU[i] = len > 0f ? centerlineU[i] / len : 0f;
        StrokeLength = len;
        if (centerline.Length > 0)
        {
            var around = new Bounds(centerline[0], Vector3.zero);
            foreach (var p in centerline) around.Encapsulate(p);
            StrokeSize = around.size.magnitude;
        }
        IsClosed = info != null ? info.closed : StrokeInfo.IsLoop(pts, len);

        Vector3 c = Vector3.zero;
        foreach (var p in centerline) c += p;
        Pivot = centerline.Length > 0 ? c / centerline.Length : Vector3.zero;
        float rad = 0f;
        foreach (var p in centerline) rad = Mathf.Max(rad, Vector3.Distance(p, Pivot));
        Radius = rad;
    }

    // Pulse: turns the hand path into rotations of the stroke around its own center.
    // The stroke is held at one point (the handle). The handle follows the hand, so the stroke swings or tilts around its
    // center by the angle that moves the handle about as far as the hand moved. Wrist twist turns it around the handle line.
    public Vector3 HandleLocal { get; private set; }

    Quaternion[] BuildRotations(Vector3[] worldOffsets, List<Quaternion> handRotations, Vector3? grabPoint)
    {
        int n = worldOffsets.Length;
        var q = new Quaternion[n];

        // Choose the handle: the centerline point nearest the grab point, or the point farthest from the center.
        Vector3 handle = Pivot;
        float best = float.MaxValue, far = -1f;
        Vector3 grabLocal = grabPoint.HasValue ? transform.InverseTransformPoint(grabPoint.Value) : Vector3.zero;
        foreach (var p in centerline)
        {
            if (grabPoint.HasValue)
            {
                float dd = (p - grabLocal).sqrMagnitude;
                if (dd < best) { best = dd; handle = p; }
            }
            else
            {
                float dd = (p - Pivot).sqrMagnitude;
                if (dd > far) { far = dd; handle = p; }
            }
        }
        // A handle right at the center cannot turn anything. Use the farthest point instead.
        if ((handle - Pivot).magnitude < 0.3f * Mathf.Max(Radius, 0.01f))
        {
            far = -1f;
            foreach (var p in centerline)
            {
                float dd = (p - Pivot).sqrMagnitude;
                if (dd > far) { far = dd; handle = p; }
            }
        }
        HandleLocal = handle;

        Vector3 arm = transform.TransformVector(handle - Pivot);
        float armLength = Mathf.Max(arm.magnitude, 0.05f);
        Vector3 armDir = arm.sqrMagnitude > 1e-8f ? arm.normalized : Vector3.right;

        bool useWrist = handRotations != null && handRotations.Count == n && TwistGain > 0f;
        Quaternion endTurn = useWrist ? handRotations[n - 1] * Quaternion.Inverse(handRotations[0]) : Quaternion.identity;
        Quaternion toLocal = Quaternion.Inverse(transform.rotation);
        Quaternion prev = Quaternion.identity;

        for (int i = 0; i < n; i++)
        {
            Vector3 d = worldOffsets[i] * ScaleGain;
            Vector3 side = d - armDir * Vector3.Dot(d, armDir);   // pulling along the arm cannot turn it
            float mag = side.magnitude;
            Quaternion swing = Quaternion.identity;
            if (mag > 1e-5f)
            {
                float angle = Mathf.Min(mag / armLength * Mathf.Rad2Deg * TiltGain, MaxTiltDegrees);
                swing = Quaternion.AngleAxis(angle, Vector3.Cross(armDir, side / mag).normalized);
            }

            Quaternion twist = Quaternion.identity;
            if (useWrist)
            {
                float t = (float)i / (n - 1);
                Quaternion rel = handRotations[i] * Quaternion.Inverse(handRotations[0]);
                rel = Quaternion.Slerp(Quaternion.identity, Quaternion.Inverse(endTurn), t) * rel;  // loop closes smoothly
                Vector3 axisPart = new Vector3(rel.x, rel.y, rel.z);
                Vector3 proj = armDir * Vector3.Dot(axisPart, armDir);
                var tw = new Quaternion(proj.x, proj.y, proj.z, rel.w);
                float len = Mathf.Sqrt(tw.x * tw.x + tw.y * tw.y + tw.z * tw.z + tw.w * tw.w);
                if (len > 1e-6f)
                {
                    tw = new Quaternion(tw.x / len, tw.y / len, tw.z / len, tw.w / len);
                    twist = Quaternion.SlerpUnclamped(Quaternion.identity, tw, TwistGain);
                }
            }

            Quaternion local = toLocal * (swing * twist) * transform.rotation;
            if (Quaternion.Dot(local, prev) < 0f) local = new Quaternion(-local.x, -local.y, -local.z, -local.w);
            q[i] = local;
            prev = local;
        }
        return q;
    }

    // ---------- runtime changes ----------

    // Switch style on an existing stroke without recording again.
    public void SetMode(StrokeMotionMode mode)
    {
        Mode = mode;
        Parameters(mode, out float density, out float power, out int envelope, out float amplitude, out bool rigid);
        foreach (var r in GetComponentsInChildren<MeshRenderer>())
            ApplyToMaterial(r.material, density, power, envelope, amplitude, rigid);
        var cpu = GetComponent<GesturePlaybackCPU>();
        if (cpu != null)
        {
            cpu.SetShape(density, power, envelope, amplitude, rigid);
            cpu.SetShake(mode == StrokeMotionMode.Shake && HasShake ? shakeData : null, shakeFrames);
            cpu.SetFollow(BakeData(mode), BakeFrames(mode), UsesFollow(mode) ? followThin : null);
        }
        ApplySpeed();
    }

    void ApplySpeed()
    {
        startPhase = PlaybackPhase;     // where the loop is now, at the old speed
        clockStart = Time.time;
        Speed = NaturalSpeed(Mode) * speedFactor;
        foreach (var r in GetComponentsInChildren<MeshRenderer>())
            SetClock(r.material);
        var cpu = GetComponent<GesturePlaybackCPU>();
        if (cpu != null) cpu.Speed = Speed;
    }

    public static StrokeMotionMode NextMode(StrokeMotionMode mode) { return Step(mode, 1); }
    public static StrokeMotionMode PreviousMode(StrokeMotionMode mode) { return Step(mode, -1); }

    static StrokeMotionMode Step(StrokeMotionMode mode, int dir)
    {
        int i = System.Array.IndexOf(Styles, mode);
        if (i < 0) return Styles[0];
        return Styles[(i + dir + Styles.Length) % Styles.Length];
    }

    public static string ModeTitle(StrokeMotionMode mode)
    {
        switch (mode)
        {
            case StrokeMotionMode.Pulse: return "Turn";
            case StrokeMotionMode.Lag: return "Lag";
            case StrokeMotionMode.Rope: return "Rope";
            case StrokeMotionMode.Jump: return "Jump rope";
            case StrokeMotionMode.Shake: return "Shake";
            default: return "Follow";
        }
    }

    public static string ModeDescription(StrokeMotionMode mode)
    {
        switch (mode)
        {
            case StrokeMotionMode.Pulse: return "Turns in place, held where your hand started.";
            case StrokeMotionMode.Lag: return "Like your hand, but the end of the stroke follows a moment later.";
            case StrokeMotionMode.Rope: return "The white end stays still. Your movement runs along it.";
            case StrokeMotionMode.Jump: return "Both ends stay still. Your movement swings the middle.";
            case StrokeMotionMode.Shake: return "Your shake, played back: the part you held moves like your hand and the rest swings and settles.";
            default: return "The whole stroke follows your hand.";
        }
    }

    // Sets the speed in loops per second. Kept as a factor, so switching style keeps "faster" or "slower".
    public void SetSpeed(float speed)
    {
        speedFactor = speed / Mathf.Max(NaturalSpeed(Mode), 0.0001f);
        ApplySpeed();
    }

    // Back to one loop per recording length (or the default speed if the length is unknown).
    public void ResetSpeed()
    {
        speedFactor = 1f;
        ApplySpeed();
    }

    // Makes the stroke still again (used by undo). The stroke keeps its material; only the motion goes.
    public void RemoveMotion()
    {
        foreach (var r in GetComponentsInChildren<MeshRenderer>())
        {
            var mat = r.material;
            mat.SetFloat("_Amplitude", 0f);
            mat.SetFloat("_RigidMode", 0f);
            mat.SetFloat("_ShakeMode", 0f);
            mat.SetFloat("_FollowMode", 0f);
            mat.SetFloat("_LightRange", 0f);
            mat.SetFloat("_Stretch", 0f);
            r.ResetLocalBounds();
        }
        ownMaterials.Clear();
        Destroy(this);
    }

    void OnDestroy()
    {
        var cpu = GetComponent<GesturePlaybackCPU>();
        if (cpu != null) Destroy(cpu);
        if (motionTex != null) Destroy(motionTex);
        if (rotTex != null) Destroy(rotTex);
        if (shakeTex != null) Destroy(shakeTex);
        if (followTex != null) Destroy(followTex);
        if (waveTex != null) Destroy(waveTex);
        if (jumpTex != null) Destroy(jumpTex);
        foreach (var m in ownMaterials)
            if (m != null) Destroy(m);
    }

    // ---------- for export and analysis ----------

    // Displacement (stroke space) of the point at position u along the stroke, at loop phase timeOffset (0 to 1).
    public Vector3 MotionAt(StrokeMotionMode mode, float u, float timeOffset)
    {
        if (mode == StrokeMotionMode.Shake && HasShake)
            return GesturePlaybackCPU.SampleShake(shakeData, shakeFrames, u, timeOffset);
        if (UsesBake(mode))
            return GesturePlaybackCPU.SampleFollow(BakeData(mode), BakeFrames(mode), u, timeOffset);
        Parameters(mode, out float density, out float power, out int envelope, out float amplitude, out bool rigid);
        if (rigid)
        {
            Vector3 rel = CenterlineAt(u) - Pivot;
            Quaternion q = GesturePlaybackCPU.SampleQuat(Rotations, timeOffset, PingPong);
            return q * rel - rel;
        }
        return GesturePlaybackCPU.Displacement(Offsets, u, timeOffset, density, power, envelope, amplitude, PingPong, GrabU, PinFar);
    }

    // Where one mesh vertex and its normal are drawn at loop phase timeOffset (without the cycle-to-cycle variation).
    // fromCenter and tangent come from the mesh (see StrokeMeshBuilder).
    public void DeformVertex(StrokeMotionMode mode, float u, float timeOffset, Vector3 vertex, Vector3 normal,
                             Vector3 fromCenter, Vector3 tangent, out Vector3 position, out Vector3 deformedNormal)
    {
        Parameters(mode, out float density, out float power, out int envelope, out float amplitude, out bool rigid);
        if (rigid)
        {
            Quaternion q = GesturePlaybackCPU.SampleQuat(Rotations, timeOffset, PingPong);
            position = Pivot + q * (vertex - Pivot);
            deformedNormal = q * normal;
            return;
        }
        if (mode == StrokeMotionMode.Shake && HasShake)
        {
            position = vertex + MotionAt(mode, u, timeOffset);
            deformedNormal = normal;
            return;
        }
        GesturePlaybackCPU.RingMotion(Offsets, u, timeOffset, density, power, envelope, amplitude, PingPong, GrabU, PinFar,
                                      StrokeLength, tangent, out Vector3 d, out Vector3 k, out float c,
                                      BakeData(mode), BakeFrames(mode));
        position = vertex - fromCenter + d + GesturePlaybackCPU.Tilt(fromCenter, k, c);
        deformedNormal = GesturePlaybackCPU.Tilt(normal, k, c);
        float e = StretchAt(mode, u, timeOffset);
        if (e > 0f) position = vertex - fromCenter + d + GesturePlaybackCPU.Tilt(fromCenter, k, c) / Mathf.Sqrt(1f + e);
    }

    // How much the point at u is stretched at loop phase timeOffset (0 = not at all, 0.25 = most).
    public float StretchAt(StrokeMotionMode mode, float u, float timeOffset)
    {
        if (!UsesFollow(mode) || followThin == null) return 0f;
        return GesturePlaybackCPU.StretchAt(followThin, followFrames, u, timeOffset);
    }

    public Vector3 CenterlineAt(float u)
    {
        if (centerline == null || centerline.Length == 0) return Vector3.zero;
        if (centerline.Length == 1) return centerline[0];
        for (int i = 1; i < centerline.Length; i++)
        {
            if (centerlineU[i] >= u)
            {
                float span = centerlineU[i] - centerlineU[i - 1];
                float f = span > 1e-6f ? (u - centerlineU[i - 1]) / span : 0f;
                return Vector3.Lerp(centerline[i - 1], centerline[i], f);
            }
        }
        return centerline[centerline.Length - 1];
    }
}
