using UnityEngine;

// Desktop preview of strokes and styles. No headset needed.
//
// Setup: open any scene with a camera and a light (a new Basic URP scene is fine), add an empty GameObject,
// add this component, assign PaintMaterial as Stroke Material, press Play. Use the buttons in the Game view.
// It builds one stroke (a line or a circle), gives it a fake hand movement, and plays the loop so you can compare styles.
// This checks the look and the math. It does not tell you how it feels in the hand.
public class StrokePreview : MonoBehaviour
{
    public Material strokeMaterial;
    public float strokeLength = 0.6f;
    public float halfWidth = 0.012f;
    public int pointsPerStroke = 120;

    int gestureIndex = 0;
    int shapeIndex = 0;   // 0 line, 1 circle
    int styleIndex = 0;   // index into GesturePlayback.Styles
    bool lighting = true, cpu = false, trueSize = true;
    float ropeDelay = 0.2f, tilt = 1f, speed = 0.33f;
    Color color = new Color(1f, 0.5f, 0f, 1f);

    GameObject stroke;
    GesturePlayback playback;
    string note = "";

    void Start()
    {
        if (Camera.main == null)
        {
            var camGo = new GameObject("PreviewCamera", typeof(Camera));
            camGo.tag = "MainCamera";
            camGo.transform.position = transform.position + new Vector3(0f, 0f, -1.2f);
            camGo.transform.LookAt(transform.position);
            var cam = camGo.GetComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.12f, 0.12f, 0.14f);
        }
        Rebuild();
    }

    void Rebuild()
    {
        if (stroke != null) Destroy(stroke);
        var baseMat = StrokeFactory.ResolveMaterial(strokeMaterial);
        if (baseMat == null) return;
        var mat = new Material(baseMat);
        mat.SetColor("_BaseColor", color);
        mat.SetFloat("_Lighting", lighting ? 1f : 0f);

        GesturePlayback.RopeDelay = ropeDelay;
        GesturePlayback.TiltGain = tilt;
        GesturePlayback.Lighting = lighting;
        GesturePlayback.UseCpuBaseline = cpu;
        GesturePlayback.FaithfulScale = trueSize;
        GesturePlayback.UseRecordedTime = trueSize;
        GesturePlayback.ExportOnInit = false;

        stroke = shapeIndex == 0
            ? StrokeFactory.Build("PreviewStroke", mat, pointsPerStroke, strokeLength, halfWidth, transform, Vector3.zero)
            : StrokeFactory.BuildCircle("PreviewStroke", mat, pointsPerStroke, strokeLength * 0.4f, halfWidth, transform, Vector3.zero);
        playback = stroke.AddComponent<GesturePlayback>();
        var path = SyntheticGestures.Generate(gestureIndex, 200, 0.2f);
        float seconds = 1f / Mathf.Max(speed, 0.05f);
        playback.Init(path, GesturePlayback.Styles[styleIndex], seconds);
    }

    void OnGUI()
    {
        GUILayout.BeginArea(new Rect(10, 10, 340, Screen.height - 20), GUI.skin.box);
        GUILayout.Label("Hand movement");
        int g = GUILayout.SelectionGrid(gestureIndex, SyntheticGestures.Names, 3);
        GUILayout.Label("Drawn shape");
        int sh = GUILayout.SelectionGrid(shapeIndex, new[] { "Line", "Circle" }, 2);
        GUILayout.Label("Style");
        var names = new string[GesturePlayback.Styles.Length];
        for (int i = 0; i < names.Length; i++) names[i] = GesturePlayback.ModeTitle(GesturePlayback.Styles[i]);
        int st = GUILayout.SelectionGrid(styleIndex, names, names.Length);
        bool l = GUILayout.Toggle(lighting, "Lighting");
        bool c = GUILayout.Toggle(cpu, "CPU baseline");
        bool ts = GUILayout.Toggle(trueSize, "True size and speed");

        GUILayout.Label("Rope delay: " + ropeDelay.ToString("F2"));
        float rd = GUILayout.HorizontalSlider(ropeDelay, 0f, 0.6f);
        GUILayout.Label("Pulse tilt strength: " + tilt.ToString("F2"));
        float tl = GUILayout.HorizontalSlider(tilt, 0f, 3f);
        GUILayout.Label("Loops per second: " + speed.ToString("F2"));
        float sp = GUILayout.HorizontalSlider(speed, 0.05f, 1.5f);

        bool changed = g != gestureIndex || sh != shapeIndex || st != styleIndex || l != lighting || c != cpu || ts != trueSize
                       || !Mathf.Approximately(rd, ropeDelay) || !Mathf.Approximately(tl, tilt) || !Mathf.Approximately(sp, speed);
        gestureIndex = g; shapeIndex = sh; styleIndex = st; lighting = l; cpu = c; trueSize = ts;
        ropeDelay = rd; tilt = tl; speed = sp;
        if (changed) Rebuild();

        if (GUILayout.Button("Export this take (CSV)"))
        {
            string path = GestureExporter.Export(playback, "preview_" + SyntheticGestures.Names[gestureIndex]);
            note = path != null ? "Saved: " + path : "Export failed, see console";
        }
        GUILayout.Label(note);
        GUILayout.EndArea();
    }
}
