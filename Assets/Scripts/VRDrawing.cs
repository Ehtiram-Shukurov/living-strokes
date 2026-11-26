using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

// Drawing with the right controller.
// Trigger = draw (press harder = thicker). Thumbstick left/right = color, up/down = brush size. B = undo.
// Grip on a stroke: a squeeze picks it (or lets it go), holding and moving drags it. With strokes picked:
// A = give them movement, B = delete, Trigger = done.
// Strokes are round, smoothed, tapered tubes (StrokeMeshBuilder).
public class VRDrawing : MonoBehaviour
{
    public Transform brushTransform;
    public Material paintMaterial;
    public Color brushColor = new Color(0.96f, 0.70f, 0.36f, 1f);
    [Tooltip("Half the brush width in meters at full trigger press.")]
    public float brushWidth = 0.01f;

    [Header("Brush")]
    [Tooltip("Thumbstick left/right cycles through these colors. Drawing starts with the first one.")]
    public Color[] colors =
    {
        new Color(0.96f, 0.70f, 0.36f, 1f),   // amber
        new Color(0.94f, 0.47f, 0.42f, 1f),   // coral
        new Color(0.17f, 0.77f, 0.71f, 1f),   // teal
        new Color(0.47f, 0.64f, 0.95f, 1f),   // blue
        new Color(0.93f, 0.94f, 0.96f, 1f),   // white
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
    AppGuide guide;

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
        if (colors != null && colors.Length > 0) brushColor = colors[0];
        if (recorder == null || recorder.useGuidePanel)
        {
            GuidePanel.Create();
            guide = gameObject.AddComponent<AppGuide>();
            guide.Setup(this, recorder);
        }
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
        bool card = guide != null && guide.Blocking;   // welcome or help is up: the controller does nothing else

        UpdateSaveLoad(busy || card || (guide != null && guide.TutorialRunning));
        UpdateControllerMessage(busy || card);

        if (isMenuOpen != prevMenu)
        {
            prevMenu = isMenuOpen;
            if (!busy) RefreshGuide();
        }

        rightController.TryGetFeatureValue(CommonUsages.gripButton, out bool grip);
        rightController.TryGetFeatureValue(CommonUsages.primaryButton, out bool a);

        // A trigger press that did something else (dropped a selection) must not turn into a new stroke.
        if (!triggerPressed) triggerUsed = false;

        bool handOk = brushTransform != null && StrokeInfo.Finite(brushTransform.position);
        bool free = !busy && !card && !isMenuOpen && !isDrawing && handOk;

        // Grip: pick, drag, copy.
        if (gripHeld && (!grip || !free))
        {
            gripHeld = false;
            GripUp();
        }
        else if (free && grip)
        {
            if (!gripHeld)
            {
                gripHeld = true;
                GripDown(brushTransform.position, brushTransform.rotation);
            }
            else
            {
                GripMove(brushTransform.position, brushTransform.rotation);
                if (IsMoving && a && !prevA) LeaveCopy();
            }
        }
        else if (free && picked.Count > 0)
        {
            if (a && !prevA) AnimatePicked();
            else if (b && !prevB) DeletePicked();
            else if (triggerPressed && !prevTrigger)
            {
                triggerUsed = true;
                ClearSelection();
                RefreshGuide();
            }
        }

        if (triggerPressed && !isDrawing && !busy && !card && !isMenuOpen && !gripHeld && !triggerUsed && picked.Count == 0) StartStroke();
        else if (!triggerPressed && isDrawing) EndStroke();

        if (isDrawing) UpdateStroke(triggerValue);
        else if (!busy && !card && !isMenuOpen && !gripHeld && picked.Count == 0) HandleIdleControls(b, stick);
        else stickXArmed = false;

        UpdateHover(free);

        prevB = b;
        prevA = a;
        prevTrigger = triggerPressed;
        UpdateCursor(busy || card);
    }

    // ---------- picking strokes ----------

    [Tooltip("How close the controller tip has to be to a stroke to grab it (meters).")]
    public float pickRadius = 0.05f;
    readonly List<GameObject> picked = new List<GameObject>();
    public int PickedCount { get { picked.RemoveAll(s => s == null || !s.activeSelf); return picked.Count; } }
    public int MovesMade { get; private set; }
    public int UndosMade { get; private set; }
    public bool IsPicked(GameObject stroke) { return picked.Contains(stroke); }

    GameObject hover, gripTarget;
    bool gripHeld;
    Vector3 gripAt;
    Quaternion gripTurn;

    // The stroke under the controller: the nearest one within pickRadius, measured both where it is drawn right now
    // (a moving stroke can be far from where it was drawn) and where it rests.
    public GameObject FindStroke(Vector3 point)
    {
        GameObject best = null;
        float bestDistance = pickRadius;
        foreach (var info in FindObjectsByType<StrokeInfo>(FindObjectsSortMode.None))
        {
            float d = Distance(info, point, bestDistance);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = info.gameObject;
            }
        }
        return best;
    }

    static float Distance(StrokeInfo info, Vector3 point, float within)
    {
        var line = info.centerline;
        if (line.Count == 0) return float.MaxValue;
        var body = info.GetComponentInChildren<Renderer>();
        if (body != null && body.bounds.SqrDistance(point) > within * within) return float.MaxValue;
        var pb = info.GetComponent<GesturePlayback>();
        var t = info.transform;
        float best = float.MaxValue;
        int step = Mathf.Max(1, line.Count / 60);
        for (int i = 0; i < line.Count; i += step)
        {
            Vector3 rest = line[i];
            best = Mathf.Min(best, (t.TransformPoint(rest) - point).magnitude);
            if (pb != null && pb.CurrentMotion(i / Mathf.Max(line.Count - 1f, 1f), out Vector3 offset, out Quaternion turn))
            {
                Vector3 now = pb.Pivot + turn * (rest - pb.Pivot) + offset;
                best = Mathf.Min(best, (t.TransformPoint(now) - point).magnitude);
            }
        }
        return best;
    }

    // The stroke and everything animated together with it.
    public static List<GameObject> GroupOf(GameObject stroke)
    {
        var list = new List<GameObject> { stroke };
        var info = stroke.GetComponent<StrokeInfo>();
        if (info == null || info.group == 0) return list;
        foreach (var other in FindObjectsByType<StrokeInfo>(FindObjectsSortMode.None))
            if (other.group == info.group && other.gameObject != stroke) list.Add(other.gameObject);
        return list;
    }

    // Picks the stroke and its group. Squeezing a picked stroke again lets go of just that one.
    public void TogglePick(GameObject stroke)
    {
        if (stroke == null) return;
        if (picked.Contains(stroke))
        {
            picked.Remove(stroke);
            SetHighlight(stroke, 0f);
            Sfx.Drop();
        }
        else
        {
            foreach (var s in GroupOf(stroke))
                if (!picked.Contains(s))
                {
                    picked.Add(s);
                    SetHighlight(s, 1f);
                }
            Sfx.Pick();
        }
        rightController.SendHapticImpulse(0, 0.3f, 0.04f);
        RefreshGuide();
    }

    public void ClearSelection()
    {
        foreach (var s in picked) if (s != null) SetHighlight(s, 0f);
        picked.Clear();
    }

    static void SetHighlight(GameObject stroke, float amount)
    {
        foreach (var r in stroke.GetComponentsInChildren<MeshRenderer>())
            r.material.SetFloat("_Highlight", amount);
    }

    // The stroke you would grab lights up a little, so there is no guessing.
    void UpdateHover(bool free)
    {
        if (Time.frameCount % 4 != 0) return;   // often enough to feel immediate
        GameObject now = free && !IsMoving ? FindStroke(brushTransform.position) : null;
        if (now == hover) return;
        if (hover != null && !picked.Contains(hover)) SetHighlight(hover, 0f);
        hover = now;
        if (hover != null && !picked.Contains(hover))
        {
            SetHighlight(hover, 0.5f);
            rightController.SendHapticImpulse(0, 0.1f, 0.02f);
        }
    }

    public void AnimatePicked()
    {
        if (PickedCount == 0 || recorder == null || recorder.IsRecording) return;
        recorder.StartGroup(new List<GameObject>(picked));
    }

    public void DeletePicked()
    {
        if (PickedCount == 0) return;
        var list = new List<GameObject>(picked);
        ClearSelection();
        DeleteStrokes(list, null);
        Sfx.Remove();
    }

    void ShowPicked()
    {
        if (GuidePanel.Instance == null) return;
        bool moveAlready = true;
        foreach (var s in picked) moveAlready &= s.GetComponent<GesturePlayback>() != null;
        GuidePanel.Instance.Show("PICKED", picked.Count == 1 ? "1 stroke picked" : picked.Count + " strokes picked",
            "Squeeze more strokes to add them.\nHold grip on one and move to drag.",
            new GuideHint("A", moveAlready ? "Change motion" : "Animate", true), GuideHint.B("Delete"),
            new GuideHint("TRIGGER", "Done"));
    }

    // ---------- grip: squeeze = pick, hold and move = drag ----------

    public void GripDown(Vector3 hand, Quaternion turn)
    {
        gripTarget = FindStroke(hand);
        gripAt = hand;
        gripTurn = turn;
        if (gripTarget == null && PickedCount > 0)
        {
            ClearSelection();       // a squeeze in empty air lets go of everything
            RefreshGuide();
        }
    }

    public void GripMove(Vector3 hand, Quaternion turn)
    {
        if (!IsMoving)
        {
            if (gripTarget == null) return;
            if (Vector3.Distance(hand, gripAt) < 0.025f && Quaternion.Angle(turn, gripTurn) < 15f) return;
            BeginMove(picked.Contains(gripTarget) ? new List<GameObject>(picked) : GroupOf(gripTarget), gripAt, gripTurn);
        }
        MoveTo(hand, turn);
    }

    public void GripUp()
    {
        if (IsMoving)
        {
            EndMove();
            RefreshGuide();
        }
        else if (gripTarget != null) TogglePick(gripTarget);
        gripTarget = null;
    }

    // ---------- moving and copying ----------

    struct Pose { public GameObject stroke; public Vector3 position; public Quaternion rotation; }

    List<Pose> moving;       // where each stroke being moved was, and its recorded path still is
    List<Pose> moveStart;    // where they were when the trigger went down, for undo
    Vector3 handStart, handBase, handNow;
    Quaternion turnBase, turnNow;

    public bool IsMoving { get { return moving != null; } }

    static List<Pose> Poses(List<GameObject> list)
    {
        var poses = new List<Pose>();
        foreach (var s in list)
            if (s != null) poses.Add(new Pose { stroke = s, position = s.transform.position, rotation = s.transform.rotation });
        return poses;
    }

    void BeginMove(List<GameObject> list, Vector3 hand, Quaternion turn)
    {
        if (IsMoving || list.Count == 0) return;
        moving = Poses(list);
        moveStart = Poses(list);
        handStart = handBase = handNow = hand;
        turnBase = turnNow = turn;
        rightController.SendHapticImpulse(0, 0.3f, 0.04f);
        if (GuidePanel.Instance != null)
            GuidePanel.Instance.Show("MOVE", "Moving", "Let go of grip to drop it.", GuideHint.Grip("Hold"), GuideHint.A("Leave a copy"));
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
        var groups = new Dictionary<int, int>();   // copies of one group form their own group
        float behind = Vector3.Distance(handNow, handStart) * (recorder != null ? recorder.sameMovementLag : 0.5f);
        foreach (var p in moving)
        {
            if (p.stroke == null) continue;
            var copy = SceneStore.Copy(p.stroke, artworkParent, paintMaterial);
            if (copy == null) continue;
            var source = p.stroke.GetComponent<GesturePlayback>();
            var pb = copy.GetComponent<GesturePlayback>();
            if (source != null && pb != null) pb.FollowClock(source.PlaybackPhase, source.Speed, behind);
            var from = p.stroke.GetComponent<StrokeInfo>();
            var to = copy.GetComponent<StrokeInfo>();
            if (from != null && to != null && from.group != 0)
            {
                if (!groups.ContainsKey(from.group)) groups[from.group] = StrokeInfo.NewGroup();
                to.group = groups[from.group];
            }
            made.Add(copy);
        }
        if (made.Count == 0) return;
        Prune();
        strokes.AddRange(made);
        strokeCount += made.Count;
        AddChange(new Change { created = made });
        Sfx.Pick();
        rightController.SendHapticImpulse(0, 0.5f, 0.05f);
        Toast(made.Count == 1 ? "Left a copy" : "Left " + made.Count + " copies");
    }

    public void EndMove()
    {
        if (!IsMoving) return;
        Commit();
        Prune();
        AddChange(new Change { poses = moveStart });
        MovesMade++;
        Sfx.Drop();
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
        if (colors == null || colors.Length == 0) return;
        paletteIndex = (paletteIndex + dir + colors.Length) % colors.Length;
        brushColor = colors[paletteIndex];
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
            UndosMade++;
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
            UndosMade++;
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
        UndosMade++;
        Sfx.Remove();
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

    // Shows the screen that fits now: strokes picked, or ready to draw.
    public void RefreshGuide()
    {
        if (recorder != null && !recorder.useGuidePanel) return;
        if (guide != null && guide.Blocking) return;
        var g = GuidePanel.Create();
        Prune();
        if (PickedCount > 0) ShowPicked();
        else g.ShowReady(colors, paletteIndex, brushWidth, strokes.Count, isMenuOpen);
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

    void UpdateSaveLoad(bool blocked)
    {
        var left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
        left.TryGetFeatureValue(CommonUsages.primaryButton, out bool x);
        left.TryGetFeatureValue(CommonUsages.secondaryButton, out bool y);
        if (!blocked && !isDrawing && !IsMoving)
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
        Sfx.Keep();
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
