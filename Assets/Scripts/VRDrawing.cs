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
    bool prevB, prevA, prevMenu, prevStickClick, stickXArmed = true;

    [Header("Look")]
    [Tooltip("Soft see-through glow around every stroke, brighter where the travelling light is.")]
    public bool glowShell = true;
    [Tooltip("A toggles this while drawing: new strokes fade from the brush color to the next palette color.")]
    public bool twoColors = false;
    float stickTimer;
    float noControllerTimer;
    bool noControllerShown;
    GameObject cursor;
    Material cursorMat;

    void Start()
    {
        rightController = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        recorder = GetComponent<GestureRecorder>();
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

        if (triggerPressed && !isDrawing && !busy && !isMenuOpen) StartStroke();
        else if (!triggerPressed && isDrawing) EndStroke();

        rightController.TryGetFeatureValue(CommonUsages.gripButton, out bool grip);
        if (grip && !isDrawing && !busy && !isMenuOpen && brushTransform != null && StrokeInfo.Finite(brushTransform.position))
            SelectNear(brushTransform.position);
        else if (selected.Count > 0 && !busy && !grip) EndSelection();

        if (isDrawing) UpdateStroke(triggerValue);
        else if (!busy && !isMenuOpen && selected.Count == 0) HandleIdleControls(b, stick);
        else stickXArmed = false;

        prevB = b;
        UpdateCursor(busy);
    }

    // ---------- selecting several strokes (hold grip and touch them) ----------

    public float selectRadius = 0.04f;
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
                GuidePanel.Instance.Show("GROUP", selected.Count + (selected.Count == 1 ? " stroke selected" : " strokes selected"),
                    "Keep holding grip and touch more. Let go to give them one movement.", GuideHint.Grip("Hold and touch"));
        }
        return selected.Count;
    }

    // Grip released: the selected strokes get one movement together.
    public void EndSelection()
    {
        var list = new List<GameObject>(selected);
        if (recorder != null && list.Count > 0) recorder.StartGroup(list);
        else ClearSelection();
    }

    public void ClearSelection()
    {
        foreach (var s in selected) if (s != null) SetHighlight(s, false);
        selected.Clear();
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
        rightController.TryGetFeatureValue(CommonUsages.primaryButton, out bool a);
        if (a && !prevA)
        {
            twoColors = !twoColors;
            rightController.SendHapticImpulse(0, 0.2f, 0.04f);
            Toast(twoColors ? "Two colors: new strokes fade into the next color" : "One color");
        }
        prevA = a;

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

    // Motion changes made to strokes that already existed, newest last. Each remembers how many strokes had been drawn,
    // so B undoes things in the order they happened.
    class MotionChange { public int drawn; public List<MotionState> before; }
    readonly List<MotionChange> motionChanges = new List<MotionChange>();
    int drawn;

    public void RememberMotion(List<MotionState> before)
    {
        motionChanges.Add(new MotionChange { drawn = drawn, before = before });
        if (motionChanges.Count > 20) motionChanges.RemoveAt(0);
    }

    public void UndoLast()
    {
        int last_ = motionChanges.Count - 1;
        if (last_ >= 0 && motionChanges[last_].drawn >= drawn)
        {
            foreach (var state in motionChanges[last_].before) state.Restore();
            motionChanges.RemoveAt(last_);
            Toast("Undid the last motion change");
            RefreshGuide();
            return;
        }
        strokes.RemoveAll(s => s == null);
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

    // Shows the idle screen (color, size, stroke count, what the buttons do).
    public void RefreshGuide()
    {
        if (recorder != null && !recorder.useGuidePanel) return;
        var g = GuidePanel.Create();
        strokes.RemoveAll(s => s == null);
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

        var body = new GameObject("Body", typeof(MeshFilter), typeof(MeshRenderer));
        body.transform.SetParent(currentStrokeObj.transform, false);
        var mat = new Material(paintMaterial);
        mat.color = brushColor;
        mat.SetColor("_BaseColor", brushColor);
        mat.SetFloat("_Lighting", lit ? 1f : 0f);
        mat.SetFloat("_Shell", glowShell ? 1f : 0f);
        mat.SetFloat("_Gradient", twoColors ? 1f : 0f);
        if (palette != null && palette.Length > 0) mat.SetColor("_ColorEnd", palette[(paletteIndex + 1) % palette.Length]);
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
        if (!busy && !isDrawing)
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
        strokes.RemoveAll(s => s == null);
        path = path ?? SceneStore.NewPath();
        int n = SceneStore.Save(strokes, artworkParent, path);
        Toast("Saved " + n + (n == 1 ? " stroke" : " strokes"));
        return path;
    }

    // Replaces the drawing with a saved one. The current drawing is saved to the autosave file first.
    public int LoadScene(string path)
    {
        if (path == null) { Toast("No saved scene yet"); return 0; }
        strokes.RemoveAll(s => s == null);
        if (strokes.Count > 0) SceneStore.Save(strokes, artworkParent, SceneStore.AutosavePath);
        foreach (var s in strokes) if (s != null) Destroy(s);
        strokes.Clear();
        drawn = 0;
        motionChanges.Clear();
        var loaded = SceneStore.Load(path, artworkParent, paintMaterial);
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
        strokes.RemoveAll(s => s == null);
        if (paused && strokes.Count > 0) SceneStore.Save(strokes, artworkParent, SceneStore.AutosavePath);
    }

    void OnApplicationQuit() { OnApplicationPause(true); }

    public void DeleteAll()
    {
        if (artworkParent == null) return;
        foreach (Transform child in artworkParent)
            Destroy(child.gameObject);
        strokes.Clear();
        strokeCount = 0;
        drawn = 0;
        motionChanges.Clear();
        Toast("Cleared all strokes");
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
