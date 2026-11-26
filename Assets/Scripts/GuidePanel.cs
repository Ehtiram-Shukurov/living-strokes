using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// One button hint chip: a colored key label with a short action under it.
public struct GuideHint
{
    public string key;
    public string label;
    public Color color;

    public GuideHint(string key, string label, Color color) { this.key = key; this.label = label; this.color = color; }

    public static GuideHint Trigger(string label) { return new GuideHint("TRIGGER", label, new Color(0.25f, 0.55f, 1f)); }
    public static GuideHint Grip(string label) { return new GuideHint("GRIP", label, new Color(0.65f, 0.4f, 0.95f)); }
    public static GuideHint A(string label) { return new GuideHint("A", label, new Color(0.2f, 0.72f, 0.4f)); }
    public static GuideHint B(string label) { return new GuideHint("B", label, new Color(0.95f, 0.45f, 0.3f)); }
    public static GuideHint Stick(string label) { return new GuideHint("STICK", label, new Color(0.62f, 0.62f, 0.68f)); }
    public static GuideHint StickLR(string label) { return new GuideHint("STICK", "Left / right: " + label, new Color(0.95f, 0.7f, 0.2f)); }
    public static GuideHint StickUD(string label) { return new GuideHint("STICK", "Up / down: " + label, new Color(0.62f, 0.62f, 0.68f)); }
}

// A readable instruction panel that floats in front of the user, below eye level, and is NOT attached to either hand.
// It re-centers smoothly when you turn your head far enough, so it stays out of the way while you draw.
// Built entirely in code, so the scene needs no extra objects.
public class GuidePanel : MonoBehaviour
{
    public static GuidePanel Instance { get; private set; }

    [Header("Placement")]
    public float distance = 1.15f;          // meters in front of the head
    public float heightOffset = -0.32f;     // meters below eye level
    public float sideYawDegrees = -15f;     // turn away from straight ahead. Negative = left of where you look, positive = right
    public float followAngle = 30f;         // degrees of head turn before the panel re-centers
    public float followSpeed = 4f;
    public float worldScale = 0.00085f;     // canvas pixels to meters (800 x 500 px = 0.68 x 0.43 m)

    static readonly Vector2 Size = new Vector2(800f, 500f);

    Canvas canvas;
    RectTransform root;
    TMP_Text stepText, titleText, bodyText, countText, toastText, swatchText;
    Image progressBack, progressFill, swatch;
    RectTransform hintRow;
    CanvasGroup toastGroup;
    readonly List<GameObject> chips = new List<GameObject>();
    Coroutine toastRoutine;
    Transform cam;
    bool placed, following;
    static Sprite roundSprite;

    public static GuidePanel Create()
    {
        if (Instance != null) return Instance;
        var go = new GameObject("GuidePanel");
        return go.AddComponent<GuidePanel>();
    }

    void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
        Build();
    }

    // ---------- public API ----------

    // A normal instruction screen.
    public void Show(string step, string title, string body, params GuideHint[] hints)
    {
        stepText.text = step;
        titleText.text = title;
        bodyText.text = body;
        countText.gameObject.SetActive(false);
        bodyText.gameObject.SetActive(true);
        SetProgress(-1f);
        SetSwatch(false);
        BuildChips(hints);
    }

    // Idle screen: shows the current brush color and size.
    public void ShowIdle(Color brush, float halfWidth, int strokeCount, bool menuOpen)
    {
        Show("READY", "Draw a stroke",
            menuOpen ? "Hand menu open. Look away from your left palm to close it."
                     : "Hold the right trigger and move.\nLeft stick click hides this panel.\nRight stick click: light on or off.",
            GuideHint.Trigger("Draw (press harder = thicker)"), GuideHint.StickLR("Color"), GuideHint.StickUD("Brush size"), GuideHint.A("Two colors"), GuideHint.Grip("Group"), GuideHint.B("Undo"));
        SetSwatch(true);
        swatch.color = brush;
        swatchText.text = (halfWidth * 200f).ToString("0.0") + " cm  |  " + strokeCount + (strokeCount == 1 ? " stroke" : " strokes");
    }

    // Shown when the right controller is not tracked (for example when only hands are tracked).
    public void ShowNoController()
    {
        Show("CONTROLLER NEEDED", "Pick up your right controller",
            "Drawing needs the right Touch controller. Put your hands down, pick it up, and hold it so the headset can see it.");
    }

    // Big number during the "get ready" countdown.
    public void ShowCountdown(string step, string title, int number)
    {
        stepText.text = step;
        titleText.text = title;
        bodyText.gameObject.SetActive(false);
        countText.gameObject.SetActive(true);
        countText.text = number.ToString();
        SetProgress(-1f);
        SetSwatch(false);
        BuildChips();
    }

    // Recording screen with a progress bar. progress is 0 to 1.
    public void ShowRecording(string step, string title, string body, float progress, float secondsLeft)
    {
        stepText.text = step;
        titleText.text = title;
        bodyText.text = body;
        bodyText.gameObject.SetActive(true);
        countText.gameObject.SetActive(false);
        SetSwatch(false);
        SetProgress(progress);
        BuildChipsIfChanged("REC", Mathf.CeilToInt(secondsLeft) + "s left");
    }

    public void Toast(string message, float seconds = 2.2f)
    {
        if (toastRoutine != null) StopCoroutine(toastRoutine);
        toastRoutine = StartCoroutine(ToastRoutine(message, seconds));
    }

    // Current screen title. Used by the automated self test.
    public string CurrentTitle { get { return titleText != null ? titleText.text : ""; } }
    public string CurrentBody { get { return bodyText != null ? bodyText.text : ""; } }

    public void SetVisible(bool visible) { if (canvas != null) canvas.enabled = visible; }

    // ---------- building ----------

    // Builds the UI once. Called from Awake. Also public so an editor preview can build it without playing.
    public void Build()
    {
        if (canvas != null) return;
        canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        var rt = canvas.GetComponent<RectTransform>();
        rt.sizeDelta = Size;
        rt.localScale = Vector3.one * worldScale;
        root = rt;

        var bg = MakeImage(root, "Background", new Color(0.05f, 0.06f, 0.09f, 0.9f));
        Stretch(bg.rectTransform, 0, 0, 0, 0);

        var accent = MakeImage(root, "Accent", new Color(0.25f, 0.65f, 1f, 1f));
        Anchor(accent.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1), new Vector2(0, 0), new Vector2(-80, 8));

        stepText = MakeText(root, "Step", 24, FontStyles.Bold, new Color(0.55f, 0.8f, 1f), TextAlignmentOptions.TopLeft);
        Anchor(stepText.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 1), new Vector2(40, -26), new Vector2(-80, 34));

        titleText = MakeText(root, "Title", 48, FontStyles.Bold, Color.white, TextAlignmentOptions.TopLeft);
        Anchor(titleText.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 1), new Vector2(40, -62), new Vector2(-80, 64));

        bodyText = MakeText(root, "Body", 30, FontStyles.Normal, new Color(0.86f, 0.88f, 0.92f), TextAlignmentOptions.TopLeft);
        Anchor(bodyText.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 1), new Vector2(40, -134), new Vector2(-80, 150));

        countText = MakeText(root, "Count", 150, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);
        Anchor(countText.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1), new Vector2(0, -120), new Vector2(0, 190));
        countText.gameObject.SetActive(false);

        progressBack = MakeImage(root, "ProgressBack", new Color(1f, 1f, 1f, 0.15f));
        Anchor(progressBack.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 1), new Vector2(40, -300), new Vector2(-80, 18));
        progressFill = MakeImage(progressBack.rectTransform, "ProgressFill", new Color(0.25f, 0.85f, 0.95f, 1f));
        progressFill.rectTransform.anchorMin = new Vector2(0, 0);
        progressFill.rectTransform.anchorMax = new Vector2(0, 1);
        progressFill.rectTransform.pivot = new Vector2(0, 0.5f);
        progressFill.rectTransform.offsetMin = Vector2.zero;
        progressFill.rectTransform.offsetMax = Vector2.zero;
        progressBack.gameObject.SetActive(false);

        swatch = MakeImage(root, "Swatch", Color.white);
        Anchor(swatch.rectTransform, new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1), new Vector2(-40, -70), new Vector2(56, 56));
        swatchText = MakeText(root, "SwatchText", 22, FontStyles.Normal, new Color(0.8f, 0.82f, 0.88f), TextAlignmentOptions.TopRight);
        Anchor(swatchText.rectTransform, new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1), new Vector2(-40, -26), new Vector2(360, 34));
        SetSwatch(false);

        var rowGo = new GameObject("Hints", typeof(RectTransform));
        hintRow = rowGo.GetComponent<RectTransform>();
        hintRow.SetParent(root, false);
        Anchor(hintRow, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 0), new Vector2(0, 24), new Vector2(-60, 130));

        var toastBg = MakeImage(root, "Toast", new Color(0.12f, 0.45f, 0.3f, 0.95f));
        Anchor(toastBg.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 0), new Vector2(0, 14), new Vector2(560, 54));
        toastGroup = toastBg.gameObject.AddComponent<CanvasGroup>();
        toastGroup.alpha = 0f;
        toastText = MakeText(toastBg.rectTransform, "ToastText", 28, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);
        Stretch(toastText.rectTransform, 10, 4, 10, 4);
    }

    Image MakeImage(Transform parent, string name, Color color)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(parent, false);
        var img = go.GetComponent<Image>();
        img.sprite = RoundSprite();
        img.type = Image.Type.Sliced;
        img.color = color;
        img.raycastTarget = false;
        return img;
    }

    TMP_Text MakeText(Transform parent, string name, float size, FontStyles style, Color color, TextAlignmentOptions align)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer));
        go.transform.SetParent(parent, false);
        var t = go.AddComponent<TextMeshProUGUI>();
        t.fontSize = size;
        t.fontStyle = style;
        t.color = color;
        t.alignment = align;
        t.textWrappingMode = TextWrappingModes.Normal;
        t.overflowMode = TextOverflowModes.Overflow;
        t.raycastTarget = false;
        t.text = "";
        return t;
    }

    static void Stretch(RectTransform r, float left, float top, float right, float bottom)
    {
        r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
        r.offsetMin = new Vector2(left, bottom);
        r.offsetMax = new Vector2(-right, -top);
    }

    static void Anchor(RectTransform r, Vector2 min, Vector2 max, Vector2 pivot, Vector2 pos, Vector2 size)
    {
        r.anchorMin = min; r.anchorMax = max; r.pivot = pivot;
        r.anchoredPosition = pos; r.sizeDelta = size;
    }

    // Rounded square sprite, 9-sliced so any size keeps round corners.
    static Sprite RoundSprite()
    {
        if (roundSprite != null) return roundSprite;
        const int size = 64;
        const float r = 20f;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;
        var px = new Color32[size * size];
        float half = size * 0.5f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float dx = Mathf.Abs(x + 0.5f - half) - (half - r);
                float dy = Mathf.Abs(y + 0.5f - half) - (half - r);
                float outside = Mathf.Sqrt(Mathf.Max(dx, 0f) * Mathf.Max(dx, 0f) + Mathf.Max(dy, 0f) * Mathf.Max(dy, 0f));
                float dist = outside + Mathf.Min(Mathf.Max(dx, dy), 0f) - r;
                byte a = (byte)(Mathf.Clamp01(0.5f - dist) * 255f);
                px[y * size + x] = new Color32(255, 255, 255, a);
            }
        tex.SetPixels32(px);
        tex.Apply();
        roundSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(r, r, r, r));
        return roundSprite;
    }

    // ---------- hints ----------

    string lastChipKey = "";

    void BuildChipsIfChanged(string key, string label)
    {
        string sig = key + "|" + label;
        if (sig == lastChipKey) return;
        BuildChips(new GuideHint(key, label, new Color(0.9f, 0.25f, 0.3f)));
    }

    void BuildChips(params GuideHint[] hints)
    {
        foreach (var c in chips)
        {
            if (Application.isPlaying) Destroy(c);
            else DestroyImmediate(c);   // editor preview only
        }
        chips.Clear();
        lastChipKey = (hints != null && hints.Length == 1) ? hints[0].key + "|" + hints[0].label : "";
        if (hints == null || hints.Length == 0) return;

        float total = Size.x - 60f;
        float gap = 16f;
        float w = Mathf.Min(200f, (total - gap * (hints.Length - 1)) / hints.Length);
        float rowWidth = w * hints.Length + gap * (hints.Length - 1);
        float x0 = -rowWidth * 0.5f + w * 0.5f;

        for (int i = 0; i < hints.Length; i++)
        {
            var chip = new GameObject("Chip" + i, typeof(RectTransform));
            var crt = chip.GetComponent<RectTransform>();
            crt.SetParent(hintRow, false);
            crt.anchorMin = crt.anchorMax = new Vector2(0.5f, 0.5f);
            crt.pivot = new Vector2(0.5f, 0.5f);
            crt.sizeDelta = new Vector2(w, 120f);
            crt.anchoredPosition = new Vector2(x0 + i * (w + gap), 0f);

            var pill = MakeImage(crt, "Key", hints[i].color);
            Anchor(pill.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, 0), new Vector2(w, 48));
            var keyText = MakeText(pill.rectTransform, "KeyText", 26, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);
            keyText.enableAutoSizing = true;
            keyText.fontSizeMin = 14;
            keyText.fontSizeMax = 26;
            keyText.textWrappingMode = TextWrappingModes.NoWrap;
            Stretch(keyText.rectTransform, 4, 2, 4, 2);
            keyText.text = hints[i].key;

            var label = MakeText(crt, "Label", 26, FontStyles.Normal, Color.white, TextAlignmentOptions.Top);
            label.enableAutoSizing = true;
            label.fontSizeMin = 16;
            label.fontSizeMax = 26;
            Anchor(label.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -56), new Vector2(w + 10, 64));
            label.text = hints[i].label;

            chips.Add(chip);
        }
    }

    void SetSwatch(bool on)
    {
        swatch.gameObject.SetActive(on);
        swatchText.gameObject.SetActive(on);
    }

    void SetProgress(float p)
    {
        if (p < 0f) { progressBack.gameObject.SetActive(false); return; }
        progressBack.gameObject.SetActive(true);
        progressFill.rectTransform.anchorMax = new Vector2(Mathf.Clamp01(p), 1f);
    }

    IEnumerator ToastRoutine(string message, float seconds)
    {
        toastText.text = message;
        toastGroup.alpha = 1f;
        yield return new WaitForSecondsRealtime(seconds);
        float t = 0f;
        while (t < 0.4f)
        {
            t += Time.unscaledDeltaTime;
            toastGroup.alpha = 1f - Mathf.Clamp01(t / 0.4f);
            yield return null;
        }
        toastGroup.alpha = 0f;
    }

    // ---------- hide and show ----------

    bool prevLeftClick;
    bool hiddenByUser;

    // True while the user hid the panel with the left thumbstick (photo mode). The brush dot hides too.
    public bool HiddenByUser { get { return hiddenByUser; } }

    // Left thumbstick click hides or shows the panel, so it can be kept out of photos and teaser videos.
    // Ignored when both sticks are clicked together (that starts the benchmark).
    void Update()
    {
        var left = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
        var right = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.RightHand);
        bool l = false, r = false;
        if (left.isValid) left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxisClick, out l);
        if (right.isValid) right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxisClick, out r);
        if (l && !prevLeftClick && !r)
        {
            hiddenByUser = !hiddenByUser;
            SetVisible(!hiddenByUser);
        }
        prevLeftClick = l;
    }

    // ---------- follow the head ----------

    void LateUpdate()
    {
        if (cam == null)
        {
            var c = Camera.main;
            if (c == null) return;
            cam = c.transform;
            canvas.worldCamera = c;
        }

        if (!StrokeInfo.Finite(cam.position) || !StrokeInfo.Finite(cam.forward)) return;
        if (!StrokeInfo.Finite(transform.position)) placed = false;

        Vector3 flat = cam.forward; flat.y = 0f;
        if (flat.sqrMagnitude < 0.0001f) flat = Vector3.forward;
        flat.Normalize();
        Vector3 dir = Quaternion.AngleAxis(sideYawDegrees, Vector3.up) * flat;
        Vector3 target = cam.position + dir * distance + Vector3.up * heightOffset;

        if (!placed)
        {
            transform.position = target;
            placed = true;
        }
        else
        {
            Vector3 toPanel = transform.position - cam.position; toPanel.y = 0f;
            float angle = toPanel.sqrMagnitude > 0.0001f ? Vector3.Angle(toPanel, dir) : 0f;
            float dist = Vector3.Distance(transform.position, target);
            if (angle > followAngle || dist > 0.6f) following = true;
            if (following)
            {
                transform.position = Vector3.Lerp(transform.position, target, 1f - Mathf.Exp(-followSpeed * Time.unscaledDeltaTime));
                if (angle < 3f && dist < 0.05f) following = false;
            }
        }

        // Face the viewer (canvas forward points away from the viewer).
        Vector3 away = transform.position - cam.position;
        if (away.sqrMagnitude > 0.0001f)
            transform.rotation = Quaternion.LookRotation(away, Vector3.up);
    }
}
