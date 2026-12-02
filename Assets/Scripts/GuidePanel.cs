using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// One button hint: the key in a small pill with a short action under it.
public struct GuideHint
{
    public string key;
    public string label;
    public bool primary;   // the main thing to press on this screen

    public GuideHint(string key, string label, bool primary = false) { this.key = key; this.label = label; this.primary = primary; }

    public static GuideHint Trigger(string label) { return new GuideHint("TRIGGER", label, true); }
    public static GuideHint Grip(string label) { return new GuideHint("GRIP", label); }
    public static GuideHint A(string label) { return new GuideHint("A", label); }
    public static GuideHint B(string label) { return new GuideHint("B", label); }
    public static GuideHint Stick(string label) { return new GuideHint("STICK", label); }
    public static GuideHint StickLR(string label) { return new GuideHint("STICK L/R", label); }
    public static GuideHint StickUD(string label) { return new GuideHint("STICK U/D", label); }
}

// A readable instruction card that floats in front of the user, below eye level, and is NOT attached to either hand.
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

    // The look: dark card, white titles, grey text and keys, one teal accent.
    static readonly Color Card = new Color(0.098f, 0.108f, 0.126f, 0.95f);
    static readonly Color Pill = new Color(0.19f, 0.205f, 0.23f, 1f);
    public static readonly Color Accent = new Color(0.17f, 0.77f, 0.71f, 1f);   // #2BC4B4
    static readonly Color Deep = new Color(0.055f, 0.30f, 0.27f, 1f);           // filled buttons
    static readonly Color Text = new Color(0.95f, 0.96f, 0.97f, 1f);
    static readonly Color Quiet = new Color(0.604f, 0.631f, 0.663f, 1f);        // #9AA1A9
    const string AccentHex = "#2BC4B4";
    const string QuietHex = "#9AA1A9";

    static readonly Vector2 Size = new Vector2(800f, 500f);
    static readonly string[] Steps = { "DRAW", "PERFORM", "KEEP" };

    Canvas canvas;
    CanvasGroup content;
    RectTransform root, swatchRow, hintRow;
    TMP_Text stepText, titleText, bodyText, toastText, swatchText, coachText;
    Image progressBack, progressFill, coachCard, cardButton, divider;
    RectTransform stepRow, tabRow, listRow;
    readonly List<Image> stepPills = new List<Image>();
    readonly List<TMP_Text> stepWords = new List<TMP_Text>();
    readonly List<GameObject> extras = new List<GameObject>();   // style tabs or list rows of the current screen
    string currentStyle = "", listText = "";
    TMP_Text footerText;
    TMP_Text cardButtonText;
    CanvasGroup toastGroup;
    readonly List<GameObject> chips = new List<GameObject>();
    readonly List<Image> dots = new List<Image>();
    Coroutine toastRoutine;
    Transform cam;
    bool placed, following;
    float shownAt;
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

    // A normal screen. step is "DRAW", "PERFORM" or "KEEP" to show where you are, or any short label.
    public void Show(string step, string title, string body, params GuideHint[] hints)
    {
        if (title != titleText.text) shownAt = Time.unscaledTime;
        ClearScreen();
        SetStep(step);
        titleText.text = title;
        bodyText.text = body;
        SetProgress(-1f);
        BuildChips(hints);
        divider.gameObject.SetActive(hints != null && hints.Length > 0);
    }

    // Choosing how a stroke moves: every style side by side, the current one filled.
    public void ShowStyles(string title, string[] names, int selected, string body, params GuideHint[] hints)
    {
        Show("KEEP", title, body, hints);
        currentStyle = names[selected];
        Place(bodyText.rectTransform, -214, 90);
        bodyText.fontSize = 26;
        float width = (Size.x - 88f - 10f * (names.Length - 1)) / names.Length;
        for (int i = 0; i < names.Length; i++)
        {
            var tab = MakeImage(tabRow, "Tab" + i, i == selected ? Deep : Pill);
            Anchor(tab.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(i * (width + 10f), 0), new Vector2(width, 58));
            var word = MakeText(tab.rectTransform, "Word", 27, i == selected ? FontStyles.Bold : FontStyles.Normal,
                                i == selected ? Text : Quiet, TextAlignmentOptions.Center);
            Stretch(word.rectTransform, 4, 2, 4, 2);
            word.text = names[i];
            if (i == selected)
            {
                var mark = MakeImage(tab.rectTransform, "Mark", Accent);
                Anchor(mark.rectTransform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0.5f), new Vector2(0, 0), new Vector2(width * 0.5f, 6));
            }
            extras.Add(tab.gameObject);
        }
    }

    // The welcome card: what you do, as three numbered tiles.
    public void ShowSteps(string title, string body, string[] steps, string key, string label, string other)
    {
        ShowCard(title, body, key, label, other);
        float width = (Size.x - 88f - 16f * (steps.Length - 1)) / steps.Length;
        for (int i = 0; i < steps.Length; i++)
        {
            var tile = MakeImage(tabRow, "Tile" + i, Pill);
            Anchor(tile.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(i * (width + 16f), -44), new Vector2(width, 164));
            var circle = MakeImage(tile.rectTransform, "Circle", Deep);
            Anchor(circle.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -18), new Vector2(46, 46));
            var number = MakeText(circle.rectTransform, "Number", 26, FontStyles.Bold, Text, TextAlignmentOptions.Center);
            Stretch(number.rectTransform, 0, 0, 0, 0);
            number.text = (i + 1).ToString();
            var words = MakeText(tile.rectTransform, "Words", 25, FontStyles.Normal, Text, TextAlignmentOptions.Top);
            Anchor(words.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1), new Vector2(0, -78), new Vector2(-20, 78));
            words.text = steps[i];
            extras.Add(tile.gameObject);
        }
    }

    // A list to move through with the stick: names on the left, what they are set to on the right.
    public void ShowList(string title, string[] labels, string[] values, int selected, string footer, params GuideHint[] hints)
    {
        Show("", title, "", hints);
        stepText.text = "";
        Place(titleText.rectTransform, -30, 56);
        titleText.fontSize = 38;
        listText = "";
        const float rowHeight = 41f;
        for (int i = 0; i < labels.Length; i++)
        {
            var row = MakeImage(listRow, "Row" + i, i == selected ? Deep : new Color(1f, 1f, 1f, 0f));
            Anchor(row.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1), new Vector2(0, -i * rowHeight), new Vector2(0, rowHeight - 3f));
            var name = MakeText(row.rectTransform, "Name", 27, i == selected ? FontStyles.Bold : FontStyles.Normal, Text, TextAlignmentOptions.MidlineLeft);
            Stretch(name.rectTransform, 18, 0, 18, 0);
            name.text = labels[i];
            var value = MakeText(row.rectTransform, "Value", 25, FontStyles.Normal, values[i] == "Off" ? Quiet : Accent, TextAlignmentOptions.MidlineRight);
            Stretch(value.rectTransform, 18, 0, 18, 0);
            value.text = values[i];
            extras.Add(row.gameObject);
            listText += labels[i] + (values[i].Length > 0 ? ": " + values[i] : "") + "\n";
        }
        footerText.text = footer;
    }

    // Back to the plain layout.
    void ClearScreen()
    {
        foreach (var e in extras)
        {
            if (Application.isPlaying) Destroy(e);
            else DestroyImmediate(e);   // editor preview only
        }
        extras.Clear();
        currentStyle = listText = footerText.text = "";
        Place(titleText.rectTransform, -78, 60);
        titleText.fontSize = 44;
        Place(bodyText.rectTransform, -150, 150);
        bodyText.fontSize = 29;
        cardButton.gameObject.SetActive(false);
        swatchRow.gameObject.SetActive(false);
        divider.gameObject.SetActive(false);
    }

    static void Place(RectTransform r, float top, float height)
    {
        r.anchoredPosition = new Vector2(44, top);
        r.sizeDelta = new Vector2(-88, height);
    }

    // Draw, Perform, Keep as three small tabs. Any other word is shown as a label.
    void SetStep(string step)
    {
        int at = System.Array.IndexOf(Steps, step);
        stepRow.gameObject.SetActive(at >= 0);
        stepText.text = at >= 0 ? "" : "<color=" + AccentHex + "><b>" + step + "</b></color>";
        for (int i = 0; i < stepPills.Count; i++)
        {
            stepPills[i].color = i == at ? Deep : new Color(1f, 1f, 1f, 0.05f);
            stepWords[i].color = i == at ? Text : Quiet;
            stepWords[i].fontStyle = i == at ? FontStyles.Bold : FontStyles.Normal;
        }
    }

    // A card to read: room for more lines, and one wide button for the main choice. other = the second choice.
    public void ShowCard(string title, string body, string key, string label, string other)
    {
        Show("", title, body);
        bool long_ = body.Split('\n').Length > 6;
        Place(titleText.rectTransform, long_ ? -30 : -52, 60);
        Place(bodyText.rectTransform, long_ ? -96 : -122, 300);
        bodyText.fontSize = long_ ? 24 : 27;
        cardButton.gameObject.SetActive(true);
        cardButtonText.text = "<b>" + key + "</b>   " + label + "<size=75%><color=" + QuietHex + ">        " + other + "</color></size>";
    }

    // Ready to draw: brush colors and size, and what the buttons do.
    public void ShowReady(Color[] colors, int selected, float halfWidth, int strokeCount, bool menuOpen)
    {
        Show("DRAW", "Draw a stroke",
            menuOpen ? "Hand menu open. Look away from your left palm to close it."
                     : "Draw in the air. It will ask how it should move.",
            GuideHint.Trigger("Draw"), GuideHint.Stick("Color / size"), GuideHint.Grip("Pick / drag"), GuideHint.B("Undo"),
            new GuideHint("CLICK STICK", "Menu"));

        swatchRow.gameObject.SetActive(true);
        while (dots.Count < colors.Length)
        {
            var dot = MakeImage(swatchRow, "Dot" + dots.Count, Color.white);
            dots.Add(dot);
        }
        for (int i = 0; i < dots.Count; i++)
        {
            dots[i].gameObject.SetActive(i < colors.Length);
            if (i >= colors.Length) continue;
            dots[i].color = colors[i];
            float size = i == selected ? 34f : 20f;
            Anchor(dots[i].rectTransform, new Vector2(1, 0.5f), new Vector2(1, 0.5f), new Vector2(0.5f, 0.5f),
                   new Vector2(-18f - (colors.Length - 1 - i) * 42f, 0f), new Vector2(size, size));
        }
        swatchText.text = (halfWidth * 200f).ToString("0.0") + " cm   " + strokeCount + (strokeCount == 1 ? " stroke" : " strokes");
    }

    // Shown when the right controller is not tracked (for example when only hands are tracked).
    public void ShowNoController()
    {
        Show("CONTROLLER NEEDED", "Pick up your right controller",
            "Drawing needs the right Touch controller. Put your hands down, pick it up, and hold it so the headset can see it.");
    }

    // Recording screen with a progress bar. progress is 0 to 1.
    public void ShowRecording(string step, string title, string body, float progress, float secondsLeft)
    {
        ClearScreen();
        SetStep(step);
        titleText.text = title;
        bodyText.text = body;
        SetProgress(progress);
        BuildChipsIfChanged("REC", Mathf.CeilToInt(secondsLeft) + "s left");
    }

    // The tutorial's task, in its own card above the panel. Null or empty hides it.
    public void SetCoach(string message)
    {
        bool on = !string.IsNullOrEmpty(message);
        coachCard.gameObject.SetActive(on);
        if (on) coachText.text = message;
    }
    public string CoachText { get { return coachCard != null && coachCard.gameObject.activeSelf ? coachText.text : ""; } }

    public void Toast(string message, float seconds = 2.2f)
    {
        if (toastRoutine != null) StopCoroutine(toastRoutine);
        toastRoutine = StartCoroutine(ToastRoutine(message, seconds));
    }

    // Current screen title and body. Used by the automated self test.
    public string CurrentTitle { get { return titleText != null ? titleText.text : ""; } }
    public string CurrentBody { get { return listText.Length > 0 ? listText : (bodyText != null ? bodyText.text : ""); } }
    public string CurrentStyle { get { return currentStyle; } }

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

        var edge = MakeImage(root, "Edge", new Color(1f, 1f, 1f, 0.13f));
        Stretch(edge.rectTransform, -3, -3, -3, -3);
        var bg = MakeImage(root, "Background", Card);
        Stretch(bg.rectTransform, 0, 0, 0, 0);

        var holder = new GameObject("Content", typeof(RectTransform), typeof(CanvasGroup));
        var inner = holder.GetComponent<RectTransform>();
        inner.SetParent(root, false);
        Stretch(inner, 0, 0, 0, 0);
        content = holder.GetComponent<CanvasGroup>();

        stepText = MakeText(inner, "Step", 24, FontStyles.Normal, Quiet, TextAlignmentOptions.TopLeft);
        Anchor(stepText.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 1), new Vector2(44, -30), new Vector2(-88, 34));

        titleText = MakeText(inner, "Title", 46, FontStyles.Bold, Text, TextAlignmentOptions.TopLeft);
        Anchor(titleText.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 1), new Vector2(44, -74), new Vector2(-88, 60));

        bodyText = MakeText(inner, "Body", 29, FontStyles.Normal, new Color(0.79f, 0.81f, 0.84f), TextAlignmentOptions.TopLeft);
        Anchor(bodyText.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 1), new Vector2(44, -146), new Vector2(-88, 160));

        stepRow = Holder(inner, "StepTabs");
        Anchor(stepRow, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(44, -24), new Vector2(460, 38));
        for (int i = 0; i < Steps.Length; i++)
        {
            var pill = MakeImage(stepRow, "Step" + i, Pill);
            Anchor(pill.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(i * 150f, 0), new Vector2(138, 38));
            var word = MakeText(pill.rectTransform, "Word", 22, FontStyles.Normal, Quiet, TextAlignmentOptions.Center);
            Stretch(word.rectTransform, 4, 2, 4, 2);
            word.text = (i + 1) + "  " + Steps[i].Substring(0, 1) + Steps[i].Substring(1).ToLowerInvariant();
            stepPills.Add(pill);
            stepWords.Add(word);
        }

        tabRow = Holder(inner, "StyleTabs");
        Anchor(tabRow, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1), new Vector2(0, -142), new Vector2(-88, 60));
        listRow = Holder(inner, "List");
        Anchor(listRow, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1), new Vector2(0, -92), new Vector2(-52, 340));
        footerText = MakeText(inner, "Footer", 23, FontStyles.Normal, Quiet, TextAlignmentOptions.Center);
        Anchor(footerText.rectTransform, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 0), new Vector2(0, 18), new Vector2(-60, 34));
        divider = MakeImage(inner, "Divider", new Color(1f, 1f, 1f, 0.09f));
        Anchor(divider.rectTransform, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 0), new Vector2(0, 158), new Vector2(-88, 2));
        divider.sprite = null;
        divider.gameObject.SetActive(false);

        progressBack = MakeImage(inner, "ProgressBack", Pill);
        Anchor(progressBack.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 1), new Vector2(44, -300), new Vector2(-88, 14));
        progressFill = MakeImage(progressBack.rectTransform, "ProgressFill", Accent);
        progressFill.rectTransform.anchorMin = new Vector2(0, 0);
        progressFill.rectTransform.anchorMax = new Vector2(0, 1);
        progressFill.rectTransform.pivot = new Vector2(0, 0.5f);
        progressFill.rectTransform.offsetMin = Vector2.zero;
        progressFill.rectTransform.offsetMax = Vector2.zero;
        progressBack.gameObject.SetActive(false);

        var swatches = new GameObject("Swatches", typeof(RectTransform));
        swatchRow = swatches.GetComponent<RectTransform>();
        swatchRow.SetParent(inner, false);
        Anchor(swatchRow, new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1), new Vector2(-34, -66), new Vector2(240, 44));
        swatchText = MakeText(swatchRow, "SwatchText", 21, FontStyles.Normal, Quiet, TextAlignmentOptions.TopRight);
        Anchor(swatchText.rectTransform, new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1), new Vector2(-2, 36), new Vector2(360, 30));
        swatchRow.gameObject.SetActive(false);

        var rowGo = new GameObject("Hints", typeof(RectTransform));
        hintRow = rowGo.GetComponent<RectTransform>();
        hintRow.SetParent(inner, false);
        Anchor(hintRow, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 0), new Vector2(0, 22), new Vector2(-60, 128));

        cardButton = MakeImage(inner, "CardButton", Deep);
        Anchor(cardButton.rectTransform, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 0), new Vector2(0, 22), new Vector2(-64, 68));
        cardButtonText = MakeText(cardButton.rectTransform, "CardButtonText", 30, FontStyles.Normal, Text, TextAlignmentOptions.Center);
        Stretch(cardButtonText.rectTransform, 12, 6, 12, 6);
        cardButton.gameObject.SetActive(false);

        coachCard = MakeImage(root, "Coach", new Color(0.055f, 0.2f, 0.19f, 0.97f));
        Anchor(coachCard.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 0), new Vector2(0, 80), new Vector2(0, 128));
        coachText = MakeText(coachCard.rectTransform, "CoachText", 30, FontStyles.Normal, Text, TextAlignmentOptions.MidlineLeft);
        Stretch(coachText.rectTransform, 40, 10, 40, 10);
        coachCard.gameObject.SetActive(false);

        var toastBg = MakeImage(root, "Toast", new Color(Pill.r, Pill.g, Pill.b, 0.98f));
        Anchor(toastBg.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 0), new Vector2(0, 14), new Vector2(600, 56));
        toastGroup = toastBg.gameObject.AddComponent<CanvasGroup>();
        toastGroup.alpha = 0f;
        toastText = MakeText(toastBg.rectTransform, "ToastText", 27, FontStyles.Normal, Text, TextAlignmentOptions.Center);
        Stretch(toastText.rectTransform, 10, 4, 10, 4);
    }

    static RectTransform Holder(Transform parent, string name)
    {
        var r = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        r.SetParent(parent, false);
        return r;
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
        BuildChips(new GuideHint(key, label, true));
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
        float gap = 14f;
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

            var pill = MakeImage(crt, "Key", hints[i].primary ? Deep : Pill);
            float keyWidth = hints[i].key.Length == 1 ? 46f : w;      // A and B are round, like the buttons
            Anchor(pill.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, 0), new Vector2(keyWidth, 46));
            var keyText = MakeText(pill.rectTransform, "KeyText", 23, FontStyles.Bold, Text, TextAlignmentOptions.Center);
            keyText.enableAutoSizing = true;
            keyText.fontSizeMin = 13;
            keyText.fontSizeMax = 23;
            keyText.textWrappingMode = TextWrappingModes.NoWrap;
            Stretch(keyText.rectTransform, 4, 2, 4, 2);
            keyText.text = hints[i].key;

            var label = MakeText(crt, "Label", 24, FontStyles.Normal, Quiet, TextAlignmentOptions.Top);
            label.enableAutoSizing = true;
            label.fontSizeMin = 15;
            label.fontSizeMax = 24;
            Anchor(label.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -56), new Vector2(w + 8, 62));
            label.text = hints[i].label;

            chips.Add(chip);
        }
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

    bool prevLeftClick, bothClicked;
    float leftDownAt;
    bool hiddenByUser;

    // True while the user hid the panel with the left thumbstick (photo mode). The brush dot hides too.
    public bool HiddenByUser { get { return hiddenByUser; } }

    // A short left thumbstick click hides or shows the panel, so it can be kept out of photos and teaser videos.
    // A long hold is the measuring switch, and both sticks together start the benchmark: neither hides the panel.
    void Update()
    {
        // A short fade when the screen changes.
        float fresh = Mathf.Clamp01((Time.unscaledTime - shownAt) / 0.18f);
        content.alpha = Mathf.Lerp(0.35f, 1f, fresh);
        content.transform.localScale = Vector3.one * Mathf.Lerp(0.975f, 1f, fresh);

        var left = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
        var right = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.RightHand);
        bool l = false, r = false;
        if (left.isValid) left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxisClick, out l);
        if (right.isValid) right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxisClick, out r);
        if (l && !prevLeftClick)
        {
            leftDownAt = Time.unscaledTime;
            bothClicked = false;
        }
        if (l && r) bothClicked = true;
        if (!l && prevLeftClick && !bothClicked && Time.unscaledTime - leftDownAt < 1f)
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
