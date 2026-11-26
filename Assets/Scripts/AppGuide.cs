using System;
using UnityEngine;
using UnityEngine.XR;

// What a new person sees: a welcome card, a help card (right thumbstick click) and a short guided tutorial that waits
// until you have done each thing. Also the hidden switch for measuring: hold the left thumbstick click for 2 seconds.
public class AppGuide : MonoBehaviour
{
    public static AppGuide Instance { get; private set; }

    enum Card { None, Welcome, Help }

    VRDrawing drawing;
    GestureRecorder recorder;
    Card card = Card.None;
    int step = -1;                 // tutorial step, -1 = not running
    int movesBefore, undosBefore, strokesBefore, groupsBefore;
    float doneAt = -1f;
    int choice;                    // 1 = A, 2 = B, acted on when the button is let go
    bool prevRight, prevX;
    float leftHeld;

    const string SeenKey = "LivingStrokes.tutorialSeen";

    // While a card is up, the controller does not draw.
    public bool Blocking { get { return card != Card.None; } }
    public bool TutorialRunning { get { return step >= 0; } }
    public int TutorialStep { get { return step; } }

    static readonly string[] Tasks =
    {
        "Draw a stroke: hold the right trigger.",
        "Show it how to move: hold the trigger, move your hand, let go.",
        "It moves your way. Press the trigger to keep it.",
        "Draw one more stroke. Then press grip to leave it still.",
        "Squeeze grip on one stroke, then on the other.",
        "Press A, move your hand, then press the trigger to keep.",
        "Hold grip on a stroke and drag it somewhere.",
        "Press B to undo the move.",
    };
    public static int TaskCount { get { return Tasks.Length; } }

    public void Setup(VRDrawing vrDrawing, GestureRecorder gestureRecorder)
    {
        Instance = this;
        drawing = vrDrawing;
        recorder = gestureRecorder;
    }

    void Start()
    {
        if (!GestureRecorder.DebugInput) ShowWelcome();
    }

    static bool FirstTime { get { return PlayerPrefs.GetInt(SeenKey, 0) == 0; } }

    public void ShowWelcome()
    {
        card = Card.Welcome;
        var g = GuidePanel.Create();
        bool first = FirstTime;
        g.ShowCard("Living Strokes",
            "Draw a line in your room.\nShow it how to move with your hand.\nIt keeps moving that way.",
            "A", first ? "Show me how" : "Start", first ? "B  just draw" : "B  tutorial");
    }

    public void ShowHelp()
    {
        card = Card.Help;
        const string head = "<color=#9AA1A9>";
        GuidePanel.Create().ShowCard("Controls",
            head + "Right controller</color>\n" +
            "<b>Trigger</b><pos=45%>draw, record\n" +
            "<b>Grip on a stroke</b><pos=45%>pick or drag\n" +
            "<b>A  /  B</b><pos=45%>animate  /  undo, delete\n" +
            "<b>Stick</b><pos=45%>color, size, speed\n" +
            head + "Left controller</color>\n" +
            "<b>X  /  Y twice</b><pos=45%>save  /  load\n" +
            "<b>Stick click</b><pos=45%>hide this panel",
            "A", "Back", "B  tutorial");
    }

    public void Close()
    {
        card = Card.None;
        if (drawing != null) drawing.RefreshGuide();
    }

    // accept = A, otherwise B.
    public void Choose(bool accept)
    {
        if (card == Card.None) return;
        bool tutorial = card == Card.Help ? !accept : (FirstTime ? accept : !accept);
        PlayerPrefs.SetInt(SeenKey, 1);
        Close();
        if (tutorial) StartTutorial();
        Sfx.Pick();
    }

    public void StartTutorial()
    {
        step = 0;
        doneAt = -1f;
        Enter();
    }

    public void StopTutorial()
    {
        step = -1;
        doneAt = -1f;
        if (GuidePanel.Instance != null) GuidePanel.Instance.SetCoach(null);
    }

    void Enter()
    {
        if (drawing != null)
        {
            movesBefore = drawing.MovesMade;
            undosBefore = drawing.UndosMade;
        }
        strokesBefore = StrokesInRoom;
        if (recorder != null) groupsBefore = recorder.GroupsKept;
        GuidePanel.Create().SetCoach("<color=#2BC4B4><b>" + (step + 1) + " / " + Tasks.Length + "</b></color>   " + Tasks[step] +
                                     "\n<size=70%><color=#9AA1A9>Left X skips the tutorial.</color></size>");
    }

    static int StrokesInRoom { get { return FindObjectsByType<StrokeInfo>(FindObjectsSortMode.None).Length; } }

    bool Done()
    {
        bool busy = recorder.IsRecording;
        switch (step)
        {
            case 0: return busy;
            case 1: return recorder.Now == GestureRecorder.Stage.Adjust;
            case 2: return !busy;
            case 3: return !busy && StrokesInRoom > strokesBefore;
            case 4: return drawing.PickedCount >= 2;
            case 5: return !busy && recorder.GroupsKept > groupsBefore;
            case 6: return drawing.MovesMade > movesBefore;
            default: return drawing.UndosMade > undosBefore;
        }
    }

    // One look at the tutorial's progress.
    public void Tick()
    {
        if (step < 0 || drawing == null || recorder == null) return;
        if (doneAt >= 0f)
        {
            if (Time.unscaledTime - doneAt > 6f) StopTutorial();
            return;
        }
        // Kept still or deleted instead of performing: go back to drawing.
        if (step == 1 && !recorder.IsRecording) { step = 0; Enter(); return; }
        // Let go of the picked strokes before animating them: go back to picking.
        if (step == 5 && !recorder.IsRecording && drawing.PickedCount < 2 && recorder.GroupsKept == groupsBefore) { step = 4; Enter(); return; }
        if (!Done()) return;
        Sfx.Step();
        step++;
        if (step < Tasks.Length) { Enter(); return; }
        step = Tasks.Length - 1;
        doneAt = Time.unscaledTime;
        GuidePanel.Create().SetCoach("That is everything. Right stick click shows the controls again.");
    }

    void Update()
    {
        var right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        var left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
        right.TryGetFeatureValue(CommonUsages.primaryButton, out bool a);
        right.TryGetFeatureValue(CommonUsages.secondaryButton, out bool b);
        right.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out bool rightClick);
        left.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out bool leftClick);
        left.TryGetFeatureValue(CommonUsages.primaryButton, out bool x);

        if (card != Card.None)
        {
            // Act when the button is let go, so the same press does not also undo or delete something.
            if (a) choice = 1;
            else if (b) choice = 2;
            else if (choice != 0)
            {
                int c = choice;
                choice = 0;
                Choose(c == 1);
            }
        }
        else if (rightClick && !prevRight && !leftClick && recorder != null && !recorder.IsRecording)
        {
            ShowHelp();
        }

        if (x && !prevX && TutorialRunning) StopTutorial();
        prevX = x;
        prevRight = rightClick;

        // Measuring: hold the left stick click to save every recorded movement to files.
        leftHeld = leftClick && !rightClick ? leftHeld + Time.unscaledDeltaTime : 0f;
        if (leftHeld >= 2f && recorder != null)
        {
            leftHeld = float.NegativeInfinity;
            recorder.exportTakes = !recorder.exportTakes;
            if (GuidePanel.Instance != null)
                GuidePanel.Instance.Toast(recorder.exportTakes ? "Measuring on: movements are saved to files" : "Measuring off");
        }

        Tick();
    }
}
