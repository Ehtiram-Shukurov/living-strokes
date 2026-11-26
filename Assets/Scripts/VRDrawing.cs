using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

// Drawing with the right controller.
// Trigger = draw (press harder = thicker). Thumbstick left/right = color, up/down = brush size. B = undo last stroke.
// Strokes are round, smoothed, tapered tubes (StrokeMeshBuilder).
public class VRDrawing : MonoBehaviour
{
    public Transform brushTransform;
    public Material paintMaterial;
    public Color brushColor = new Color(1f, 0.5f, 0f, 1f);
    [Tooltip("Half the brush width in meters at full trigger press.")]
    public float brushWidth = 0.01f;

    [Header("Brush")]
    [Tooltip("Thumbstick left/right cycles through these colors. The first one should match the starting brush color.")]
    public Color[] palette =
    {
        new Color(1f, 0.5f, 0f, 1f),     // orange
        new Color(0f, 0.85f, 1f, 1f),    // cyan
        new Color(1f, 0.2f, 0.7f, 1f),   // magenta
        new Color(0.55f, 1f, 0.2f, 1f),  // lime
        new Color(1f, 0.9f, 0.1f, 1f),   // yellow
        new Color(0.6f, 0.4f, 1f, 1f),   // violet
        new Color(1f, 1f, 1f, 1f),       // white
    };
    public float minBrushWidth = 0.003f;
    public float maxBrushWidth = 0.03f;
    [Tooltip("How much the trigger press changes the width. 0 = always full width, 1 = light press is very thin.")]
    [Range(0f, 1f)] public float pressureEffect = 0.6f;
    [Tooltip("0 = raw hand position, closer to 1 = smoother lines.")]
    [Range(0f, 0.9f)] public float smoothing = 0.55f;
    [Tooltip("Corners of the round stroke cross-section.")]
    [Range(3, 16)] public int roundness = 8;
    [Tooltip("Strokes shorter than this (meters) are thrown away, so an accidental tap does not start the animation steps.")]
    public float minStrokeLength = 0.04f;    [Tooltip("Small dot at the brush tip that shows the current color and size.")]
    public bool showBrushCursor = true;
    [Tooltip("Lighting while drawing and after.")]
    public bool lit = true;

    public bool isMenuOpen = false;
    public Transform artworkParent;
    public GameObject leftControllerVisual;
    public GameObject rightControllerVisual;

    InputDevice rightController;
    GestureRecorder recorder;

    GameObject currentStrokeObj;
    Mesh currentMesh;
    StrokeMeshBuilder builder;
    bool isDrawing;
    int strokeCount;

    readonly List<GameObject> strokes = new List<GameObject>();
    int paletteIndex;
    bool prevB, prevA, prevTrigger, triggerUsed, prevMenu, prevStickClick, stickXArmed = true;

    [Header("Look")]
    [Tooltip("Soft see-through glow around every stroke, brighter where the travelling light is.")]
    public bool glowShell = true;
    float stickTimer;
    float noControllerTimer;
    bool noControllerShown;
    GameObject cursor;
    Material cursorMat;

    void Start()
    {
        rightController = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        recorder = GetComponent<GestureRecorder>();
        SceneStore.KeepAutosave();
        if (recorder == null || recorder.useGuidePanel)
            GuidePanel.Create();
        RefreshGuide();
    }

    void Update()
    {
        if (!rightController.isValid)
            rightController = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);

        rightController.TryGetFeatureValue(CommonUsages.triggerButton, out bool triggerPressed);
        rightController.TryGetFeatureValue(CommonUsages.trigger, out float triggerValue);
        rightController.TryGetFeatureValue(CommonUsages.secondaryButton, out bool b);
        rightController.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 stick);

        bool busy = recorder != null && recorder.IsRecording;

        UpdateLightSwitch();
        UpdateSaveLoad(busy);
        UpdateControllerMessage(busy);

        if (isMenuOpen != prevMenu)
        {
            prevMenu = isMenuOpen;
            if (!busy) RefreshGuide();
        }

        rightController.TryGetFeatureValue(CommonUsages.gripButton, out bool grip);
        rightController.TryGetFeatureValue(CommonUsages.primaryButton, out bool a);

        // A trigger press that was used to move strokes must not turn into a new stroke when grip is let go.
        if (!triggerPressed) triggerUsed = false;
        else if (grip && !isDrawing) triggerUsed = true;

        if (triggerPressed && !isDrawing && !busy && !isMenuOpen && !grip && !triggerUsed && selected.Count == 0) StartStroke();
        else if (!triggerPressed && isDrawing) EndStroke();

        if (grip && !isDrawing && !busy && !isMenuOpen && brushTransform != null && StrokeInfo.Finite(brushTransform.position))
            HandleGrip(triggerPressed, a, brushTransform.position, brushTransform.rotation);
        else if (selected.Count > 0 && !busy && !grip) EndSelection();

        if (isDrawing) UpdateStroke(triggerValue);
        else if (!busy && !isMenuOpen && selected.Count == 0) HandleIdleControls(b, stick);
        else stickXArmed = false;

        prevB = b;
        prevA = a;
        prevTrigger = triggerPressed;
        UpdateCursor(busy);
    }

    // ---------- selecting several strokes (hold grip and touch them) ----------

    public float selectRadius = 0.04f;

    // Grip held: touch strokes to pick them; hold the trigger to move what is picked, A while moving leaves a copy.
    void HandleGrip(bool trigger, bool a, Vector3 hand, Quaternion turn)
    {
        if (!IsMoving)
        {
            if (!grabbed) SelectNear(hand);   // once moved, copies under the hand must not join the selection
            if (trigger && !prevTrigger && selected.Count > 0) BeginMove(hand, turn);
        }
        else if (!trigger) EndMove();
        else
        {
            MoveTo(hand, turn);
            if (a && !prevA) LeaveCopy();
        }
    }

    // ---------- moving and copying ----------

    struct Pose { public GameObject stroke; public Vector3 position; public Quaternion rotation; }

    List<Pose> moving;       // where each stroke being moved was, and its recorded path still is
    List<Pose> moveStart;    // where they were when the trigger went down, for undo
    Vector3 handStart, handBase, handNow;
    Quaternion turnStart, turnBase, turnNow;
    bool moveCounts;         // moved far enough, or a copy was left
    bool grabbed;            // something was moved since grip went down: letting go does not start a recording

    public bool IsMoving { get { return moving != null; } }

    static List<Pose> Poses(List<GameObject> list)
    {
        var poses = new List<Pose>();
        foreach (var s in list)
            if (s != null) poses.Add(new Pose { stroke = s, position = s.transform.position, rotation = s.transform.rotation });
        return poses;
    }

    public void BeginMove(Vector3 hand, Quaternion turn)
    {
        if (IsMoving || selected.Count == 0) return;
        moving = Poses(selected);
        moveStart = Poses(selected);
        handStart = handBase = handNow = hand;
        turnStart = turnBase = turnNow = turn;
        moveCounts = false;
        rightController.SendHapticImpulse(0, 0.3f, 0.04f);
        if (GuidePanel.Instance != null)
            GuidePanel.Instance.Show("MOVE", "Moving", "Let go of the trigger to drop.", GuideHint.Trigger("Hold"), GuideHint.A("Leave a copy"));
    }

    // The strokes follow the hand as if held: they shift with it and turn around it.
    public void MoveTo(Vector3 hand, Quaternion turn)
    {
        if (!IsMoving) return;
        handNow = hand;
        turnNow = turn;
        Quaternion delta = turn * Quaternion.Inverse(turnBase);
        foreach (var p in moving)
            if (p.stroke != null)
                p.stroke.transform.SetPositionAndRotation(hand + delta * (p.position - handBase), delta * p.rotation);
        if (Vector3.Distance(hand, handStart) > 0.01f || Quaternion.Angle(turn, turnStart) > 5f) moveCounts = true;
    }

    // Brings the recorded paths up to where the strokes are now.
    void Commit()
    {
        for (int i = 0; i < moving.Count; i++)
        {
            var p = moving[i];
            if (p.stroke == null) continue;
            var t = p.stroke.transform;
            var pb = p.stroke.GetComponent<GesturePlayback>();
            if (pb != null) pb.Relocate(p.position, t.position, t.rotation * Quaternion.Inverse(p.rotation));
            moving[i] = new Pose { stroke = p.stroke, position = t.position, rotation = t.rotation };
        }
        handBase = handNow;
        turnBase = turnNow;
    }

    // Leaves a copy of everything being moved where it is now. Copies farther from the start play a little later.
    public void LeaveCopy()
    {
        if (!IsMoving) return;
        Commit();
        var made = new List<GameObject>();
        float behind = Vector3.Distance(handNow, handStart) * (recorder != null ? recorder.sameMovementLag : 0.5f);
        foreach (var p in moving)
        {
            if (p.stroke == null) continue;
            var copy = SceneStore.Copy(p.stroke, artworkParent, paintMaterial);
            if (copy == null) continue;
            var source = p.stroke.GetComponent<GesturePlayback>();
            var pb = copy.GetComponent<GesturePlayback>();
            if (source != null && pb != null) pb.FollowClock(source.PlaybackPhase, source.Speed, behind);
            made.Add(copy);
        }
        if (made.Count == 0) return;
        Prune();
        strokes.AddRange(made);
        strokeCount += made.Count;
        AddChange(new Change { created = made });
        moveCounts = true;
        rightController.SendHapticImpulse(0, 0.5f, 0.05f);
        Toast(made.Count == 1 ? "Left a copy" : "Left " + made.Count + " copies");
    }

    public void EndMove()
    {
        if (!IsMoving) return;
        if (moveCounts)
        {
            Commit();
            Prune();
            AddChange(new Change { poses = moveStart });
            grabbed = true;
        }
        else
        {
            foreach (var p in moving)   // a trigger tap: nothing moves
                if (p.stroke != null) p.stroke.transform.SetPositionAndRotation(p.position, p.rotation);
        }
        moving = null;
        moveStart = null;
    }

    static void PutBack(Pose pose)
    {
        if (pose.stroke == null) return;
        var t = pose.stroke.transform;
        var pb = pose.stroke.GetComponent<GesturePlayback>();
        if (pb != null) pb.Relocate(t.position, pose.position, pose.rotation * Quaternion.Inverse(t.rotation));
        t.SetPositionAndRotation(pose.position, pose.rotation);
    }
    readonly List<GameObject> selected = new List<GameObject>();
    public int SelectedCount { get { return selected.Count; } }

    // Adds every stroke whose line passes within selectRadius of the point. Returns how many are selected.
    public int SelectNear(Vector3 point)
    {
        int before = selected.Count;
        foreach (var info in FindObjectsByType<StrokeInfo>(FindObjectsSortMode.None))
        {
            if (selected.Contains(info.gameObject)) continue;
            Vector3 local = info.transform.InverseTransformPoint(point);
            float r = selectRadius / Mathf.Max(info.transform.lossyScale.x, 1e-4f);
            foreach (var p in info.centerline)
                if ((p - local).sqrMagnitude < r * r)
                {
                    selected.Add(info.gameObject);
                    SetHighlight(info.gameObject, true);
                    break;
                }
        }
        if (selected.Count != before)
        {
            rightController.SendHapticImpulse(0, 0.25f, 0.03f);
            if (GuidePanel.Instance != null)
                GuidePanel.Instance.Show("PICKED", selected.Count + (selected.Count == 1 ? " stroke selected" : " strokes selected"),
                    "Touch more, or hold the trigger to move.\nLet go of grip to animate.", GuideHint.Grip("Hold and touch"), GuideHint.Trigger("Hold to move"));
        }
        return selected.Count;
    }

    // Grip released: the selected strokes get one movement together.
    public void EndSelection()
    {
        EndMove();
        if (grabbed)
        {
            ClearSelection();
            RefreshGuide();
            return;
        }
        var list = new List<GameObject>(selected);
        if (recorder != null && list.Count > 0) recorder.StartGroup(list);
        else ClearSelection();
    }

    public void ClearSelection()
    {
        foreach (var s in selected) if (s != null) SetHighlight(s, false);
        selected.Clear();
        grabbed = false;
    }

    static void SetHighlight(GameObject stroke, bool on)
    {
        foreach (var r in stroke.GetComponentsInChildren<MeshRenderer>())
            r.material.SetFloat("_Highlight", on ? 1f : 0f);
    }

    // Right thumbstick click switches the travelling light. Ignored with the left one (both start the benchmark).
    void UpdateLightSwitch()
    {
        rightController.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out bool click);
        InputDevices.GetDeviceAtXRNode(XRNode.LeftHand).TryGetFeatureValue(CommonUsages.primary2DAxisClick, out bool left);
        if (click && !prevStickClick && !left && recorder != null)
        {
            recorder.SetLight(!recorder.travellingLight);
            Toast(recorder.travellingLight ? "Travelling light on" : "Travelling light off");
        }
        prevStickClick = click;
    }

    // ---------- controller missing ----------

    bool ControllerTracked()
    {
        if (!rightController.isValid) return false;
        if (rightController.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked)) return tracked;
        return true;
    }

    void UpdateControllerMessage(bool busy)
    {
        if (GestureRecorder.DebugInput || ControllerTracked())
        {
            noControllerTimer = 0f;
            if (noControllerShown)
            {
                noControllerShown = false;
                if (!busy) RefreshGuide();
            }
            return;
        }
        noControllerTimer += Time.unscaledDeltaTime;
        if (!noControllerShown && noControllerTimer > 1.5f && !busy && !isDrawing)
        {
            noControllerShown = true;
            if (recorder == null || recorder.useGuidePanel) GuidePanel.Create().ShowNoController();
        }
    }

    // ---------- idle controls: color, size, undo ----------

    void HandleIdleControls(bool b, Vector2 stick)
    {
        if (b && !prevB) UndoLast();
        // Left/right: one color step per flick. Re-arms when the stick comes back to the middle.
        if (Mathf.Abs(stick.x) < 0.3f) stickXArmed = true;
        if (stickXArmed && Mathf.Abs(stick.x) > 0.7f && Mathf.Abs(stick.x) > Mathf.Abs(stick.y))
        {
            stickXArmed = false;
            StepColor(stick.x > 0f ? 1 : -1);
        }

        // Up/down: brush size, repeats while held.
        stickTimer -= Time.unscaledDeltaTime;
        if (Mathf.Abs(stick.y) > 0.6f && Mathf.Abs(stick.y) > Mathf.Abs(stick.x) && stickTimer <= 0f)
        {
            brushWidth = Mathf.Clamp(brushWidth + Mathf.Sign(stick.y) * 0.001f, minBrushWidth, maxBrushWidth);
            stickTimer = 0.1f;
            RefreshGuide();
        }
    }

    void StepColor(int dir)
    {
        if (palette == null || palette.Length == 0) return;
        paletteIndex = (paletteIndex + dir + palette.Length) % palette.Length;
        brushColor = palette[paletteIndex];
        rightController.SendHapticImpulse(0, 0.2f, 0.04f);
        RefreshGuide();
    }

    // What B can undo, newest last: a motion change to strokes that already existed, or strokes deleted by picking them
    // (hidden until the undo list forgets them). Each remembers how many strokes had been drawn, so B undoes things in
    // the order they happened. Delete All and Load keep the replaced drawing in a file, which B brings back once nothing
    // newer is left to undo.
    class Change
    {
        public int drawn;
        public List<MotionState> before;
        public List<GameObject> deleted;
        public List<int> at;             // where each deleted stroke was in the list (-1 = not in it)
        public List<GameObject> created; // copies
        public List<Pose> poses;          // where moved strokes were
    }
    readonly List<Change> changes = new List<Change>();
    readonly HashSet<GameObject> fromReplace = new HashSet<GameObject>();   // strokes the last Load brought in
    bool canRestore;
    int drawn;

    public IReadOnlyList<GameObject> Strokes { get { Prune(); return strokes; } }

    // Forgets strokes destroyed elsewhere (B right after drawing), so they do not count as still drawn.
    void Prune() { drawn -= strokes.RemoveAll(s => s == null); }

    void AddChange(Change change)
    {
        change.drawn = drawn;
        changes.Add(change);
        if (changes.Count <= 20) return;
        Discard(changes[0]);
        changes.RemoveAt(0);
    }

    static void Discard(Change change)
    {
        if (change.deleted == null) return;
        foreach (var s in change.deleted) if (s != null) Destroy(s);
    }

    void ForgetChanges()
    {
        foreach (var c in changes) Discard(c);
        changes.Clear();
        drawn = 0;
    }

    public void RememberMotion(List<MotionState> before)
    {
        Prune();
        AddChange(new Change { before = before });
    }

    // Deletes picked strokes. 'before' is how they moved when they were picked, so undo brings that back too.
    public void DeleteStrokes(List<GameObject> list, List<MotionState> before)
    {
        Prune();
        if (before != null) foreach (var state in before) state.Restore();
        var change = new Change { deleted = new List<GameObject>(), at = new List<int>() };
        foreach (var s in list)
            if (s != null) change.deleted.Add(s);
        change.deleted.Sort((x, y) => strokes.IndexOf(x).CompareTo(strokes.IndexOf(y)));
        foreach (var s in change.deleted) change.at.Add(strokes.IndexOf(s));
        foreach (var s in change.deleted)
        {
            strokes.Remove(s);
            s.SetActive(false);
        }
        AddChange(change);
        Toast(change.deleted.Count == 1 ? "Deleted. B brings it back" : "Deleted " + change.deleted.Count + ". B brings them back");
        RefreshGuide();
    }

    public void UndoLast()
    {
        Prune();
        int top = changes.Count - 1;
        if (top >= 0 && changes[top].drawn >= drawn)
        {
            var change = changes[top];
            changes.RemoveAt(top);
            if (change.created != null)
            {
                foreach (var s in change.created)
                {
                    if (s == null) continue;
                    strokes.Remove(s);
                    Destroy(s);
                }
                Toast("Removed the copy");
            }
            else if (change.poses != null)
            {
                foreach (var pose in change.poses) PutBack(pose);
                Toast("Moved back");
            }
            else if (change.deleted != null)
            {
                for (int i = 0; i < change.deleted.Count; i++)
                {
                    var s = change.deleted[i];
                    if (s == null) continue;
                    s.SetActive(true);
                    if (change.at[i] >= 0) strokes.Insert(Mathf.Min(change.at[i], strokes.Count), s);
                }
                Toast("Brought back");
            }
            else
            {
                foreach (var state in change.before) state.Restore();
                Toast("Undid the last motion change");
            }
            RefreshGuide();
            return;
        }
        if (canRestore && strokes.TrueForAll(fromReplace.Contains))
        {
            RestoreReplaced();
            return;
        }
        if (strokes.Count == 0)
        {
            Toast("Nothing to undo");
            return;
        }
        var last = strokes[strokes.Count - 1];
        strokes.RemoveAt(strokes.Count - 1);
        Destroy(last);
        drawn--;
        rightController.SendHapticImpulse(0, 0.5f, 0.08f);
        Toast("Undid last stroke");
        RefreshGuide();
    }

    // Writes the current drawing aside before it is thrown away. Nothing is destroyed if the write fails.
    void KeepForUndo()
    {
        Prune();
        if (strokes.Count == 0) return;
        SceneStore.Save(strokes, artworkParent, SceneStore.UndoPath);
        canRestore = true;
    }

    void RestoreReplaced()
    {
        canRestore = false;
        foreach (var s in strokes) if (s != null) Destroy(s);
        strokes.Clear();
        fromReplace.Clear();
        ForgetChanges();
        strokes.AddRange(SceneStore.Load(SceneStore.UndoPath, artworkParent, paintMaterial));
        strokeCount = strokes.Count;
        Toast("Brought your drawing back");
        RefreshGuide();
    }

    // Shows the idle screen (color, size, stroke count, what the buttons do).
    public void RefreshGuide()
    {
        if (recorder != null && !recorder.useGuidePanel) return;
        var g = GuidePanel.Create();
        Prune();
        g.ShowIdle(brushColor, brushWidth, strokes.Count, isMenuOpen);
    }

    void Toast(string message)
    {
        if (GuidePanel.Instance != null) GuidePanel.Instance.Toast(message);
    }

    // ---------- brush cursor ----------

    void UpdateCursor(bool hide)
    {
        if (!showBrushCursor || brushTransform == null)
        {
            if (cursor != null) cursor.SetActive(false);
            return;
        }
        bool photoMode = GuidePanel.Instance != null && GuidePanel.Instance.HiddenByUser;
        bool visible = !hide && !isMenuOpen && !photoMode && brushTransform.gameObject.activeInHierarchy
                       && StrokeInfo.Finite(brushTransform.position);
        if (cursor == null)
        {
            if (!visible) return;
            cursor = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            cursor.name = "BrushCursor";
            var col = cursor.GetComponent<Collider>();
            if (col != null) Destroy(col);
            cursorMat = new Material(Shader.Find("Sprites/Default"));
            cursor.GetComponent<MeshRenderer>().material = cursorMat;
        }
        cursor.SetActive(visible);
        if (!visible) return;
        cursor.transform.position = brushTransform.position;
        cursor.transform.localScale = Vector3.one * (brushWidth * 2f);
        cursorMat.color = brushColor;
    }

    // ---------- drawing ----------

    float PressureWidth(float triggerValue)
    {
        // The trigger counts as pressed from about half way, so map 0.4..1 to thin..full.
        float p = Mathf.Clamp01((triggerValue - 0.4f) / 0.6f);
        return brushWidth * Mathf.Lerp(1f - pressureEffect, 1f, p);
    }

    void StartStroke()
    {
        isDrawing = true;
        currentStrokeObj = new GameObject("Stroke " + strokeCount);
        if (artworkParent != null)
            currentStrokeObj.transform.SetParent(artworkParent, false);
        strokes.Add(currentStrokeObj);
        Prune();

        var body = new GameObject("Body", typeof(MeshFilter), typeof(MeshRenderer));
        body.transform.SetParent(currentStrokeObj.transform, false);
        var mat = new Material(paintMaterial);
        mat.color = brushColor;
        mat.SetColor("_BaseColor", brushColor);
        mat.SetFloat("_Lighting", lit ? 1f : 0f);
        mat.SetFloat("_Shell", glowShell ? 1f : 0f);
        body.GetComponent<MeshRenderer>().material = mat;
        currentMesh = body.GetComponent<MeshFilter>().mesh;
        currentMesh.MarkDynamic();

        builder = new StrokeMeshBuilder { smoothing = smoothing, sides = roundness };
    }

    void UpdateStroke(float triggerValue)
    {
        var root = currentStrokeObj.transform;
        if (!StrokeInfo.Finite(brushTransform.position)) return;
        Vector3 local = root.InverseTransformPoint(brushTransform.position);
        Vector3 up = root.InverseTransformDirection(brushTransform.up);
        if (builder.AddSample(local, up, PressureWidth(triggerValue)) && builder.Count >= 2)
            builder.Build(currentMesh);
    }

    void EndStroke()
    {
        isDrawing = false;

        // An accidental tap makes a tiny stroke. Throw it away instead of asking the user to animate it.
        if (builder == null || builder.Length < minStrokeLength || builder.Count < 4)
        {
            strokes.Remove(currentStrokeObj);
            Destroy(currentStrokeObj);
            Toast("Too short. Hold the trigger and draw a longer line.");
            return;
        }

        var info = currentStrokeObj.AddComponent<StrokeInfo>();
        info.centerline = new List<Vector3>(builder.Points);
        info.length = builder.Length;
        info.closed = StrokeInfo.IsLoop(info.centerline, info.length);
        info.widths = new List<float>(builder.Widths);
        info.ups = new List<Vector3>(builder.Ups);
        builder.Build(currentMesh, info.closed);

        strokeCount++;
        drawn++;
        if (recorder != null) recorder.StartRecording(currentStrokeObj);
    }

    // ---------- save and load (left controller: X saves, Y twice loads the latest save) ----------

    bool prevX, prevY;
    float loadAskedAt = -10f;

    void UpdateSaveLoad(bool busy)
    {
        var left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
        left.TryGetFeatureValue(CommonUsages.primaryButton, out bool x);
        left.TryGetFeatureValue(CommonUsages.secondaryButton, out bool y);
        if (!busy && !isDrawing && !IsMoving)
        {
            if (x && !prevX) SaveScene();
            if (y && !prevY)
            {
                if (Time.unscaledTime - loadAskedAt < 2f) { LoadLatest(); loadAskedAt = -10f; }
                else
                {
                    loadAskedAt = Time.unscaledTime;
                    Toast(SceneStore.Latest() == null ? "No saved scene yet" : "Press Y again to load your last save");
                }
            }
        }
        prevX = x;
        prevY = y;
    }

    public string SaveScene(string path = null)
    {
        Prune();
        path = path ?? SceneStore.NewPath();
        int n = SceneStore.Save(strokes, artworkParent, path);
        Toast("Saved " + n + (n == 1 ? " stroke" : " strokes"));
        return path;
    }

    // Replaces the drawing with a saved one. B brings the replaced drawing back.
    public int LoadScene(string path)
    {
        if (path == null) { Toast("No saved scene yet"); return 0; }
        KeepForUndo();
        var loaded = SceneStore.Load(path, artworkParent, paintMaterial);
        foreach (var s in strokes) if (s != null) Destroy(s);
        strokes.Clear();
        ForgetChanges();
        fromReplace.Clear();
        fromReplace.UnionWith(loaded);
        strokes.AddRange(loaded);
        strokeCount = strokes.Count;
        Toast("Loaded " + loaded.Count + (loaded.Count == 1 ? " stroke" : " strokes"));
        RefreshGuide();
        return loaded.Count;
    }

    public void LoadLatest() { LoadScene(SceneStore.Latest()); }

    // Keeps the drawing if the app is closed or the headset is taken off.
    void OnApplicationPause(bool paused)
    {
        if (paused) EndMove();
        Prune();
        if (paused && strokes.Count > 0) SceneStore.Save(strokes, artworkParent, SceneStore.AutosavePath);
    }

    void OnApplicationQuit() { OnApplicationPause(true); }

    public void DeleteAll()
    {
        if (artworkParent == null) return;
        KeepForUndo();
        foreach (Transform child in artworkParent)
            Destroy(child.gameObject);
        foreach (var s in strokes) if (s != null) Destroy(s);
        strokes.Clear();
        strokeCount = 0;
        ForgetChanges();
        fromReplace.Clear();
        Toast(canRestore ? "Cleared. B brings it back" : "Cleared all strokes");
        RefreshGuide();
    }

    // Hooked to the passthrough toggle in the hand menu. Keep this method and its name.
    public void OnPassthroughToggled(bool passthroughOn)
    {
        if (leftControllerVisual != null) leftControllerVisual.SetActive(!passthroughOn);
        if (rightControllerVisual != null) rightControllerVisual.SetActive(!passthroughOn);
        Toast(passthroughOn ? "Passthrough on" : "Passthrough off");
    }
}
