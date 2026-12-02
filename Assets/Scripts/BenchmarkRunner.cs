using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.XR;

// Performance test (E1). Spawns N animated strokes, waits for warm up, records frame time for a fixed time,
// then moves to the next condition, for each stroke count:
//   GPU        the technique: motion and ring tilt in the vertex shader, travelling light off
//   GPU_light  the same with the travelling light on
//   CPU        the same motion and ring tilt done in C# and uploaded every frame (light off)
// All use the lit stroke shader, as in the app.
//
// How to use on the headset:
//   1. Add this component to an empty GameObject in the scene. Assign PaintMaterial as Stroke Material.
//   2. Build to Quest. Put the headset on, then click both thumbsticks at the same time to start.
//      (Or tick Auto Start to begin a few seconds after the scene loads.)
//   3. Do not move your head much. Wait for the "Done" text. It takes about 3 x 5 x (warm up + measure) seconds.
//   4. Pull the CSV files from <persistentDataPath>/benchmark (see GestureExporter for the Quest path).
//
// What it measures: the time between frames (Time.unscaledDeltaTime). At a locked 72 Hz this stays near 13.9 ms until
// the app cannot keep up, so it cannot show how much headroom is left: use OVR Metrics Tool for GPU and CPU time.
// pct_missed counts frames longer than 1.5 x the budget, meaning at least one display refresh was missed.
public class BenchmarkRunner : MonoBehaviour
{
    public Material strokeMaterial;
    public int[] strokeCounts = { 10, 25, 50, 100, 200 };
    public StrokeMotionMode mode = StrokeMotionMode.Rope;
    public bool includeCpuBaseline = true;
    [Tooltip("On: strokes look and move like in the app (glow shell on, Medium bounce). Off: plain Rope, no glow.")]
    public bool likeTheApp = true;
    public float warmupSeconds = 5f;
    public float measureSeconds = 30f;
    [Tooltip("Centerline points per stroke (the tube has 8 vertices per point). Check a real stroke and match it.")]
    public int pointsPerStroke = 200;
    public float strokeLength = 0.3f;
    public float halfWidth = 0.01f;
    public bool autoStart = false;
    public float autoStartDelay = 5f;
    public float distanceFromCamera = 2.5f;
    public float budgetMs = 13.9f;   // 72 Hz

    bool running;
    string status = "Idle. Click both thumbsticks to start.";
    TextMesh statusText;
    GameObject strokesRoot;
    int vertsPerStroke;

    void Start()
    {
        CreateStatusText();
        if (autoStart) StartCoroutine(AutoStartRoutine());
    }

    IEnumerator AutoStartRoutine()
    {
        yield return new WaitForSeconds(autoStartDelay);
        if (!running) StartCoroutine(RunAll());
    }

    void Update()
    {
        if (running) return;
        if (BothThumbsticksClicked()) StartCoroutine(RunAll());
    }

    static bool BothThumbsticksClicked()
    {
        var left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
        var right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        bool l = false, r = false;
        left.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out l);
        right.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out r);
        return l && r;
    }

    void OnGUI()
    {
        GUI.Label(new Rect(10, 10, 700, 24), "Benchmark: " + status);
        if (!running && GUI.Button(new Rect(10, 40, 160, 28), "Run benchmark"))
            StartCoroutine(RunAll());
    }

    void CreateStatusText()
    {
        var cam = Camera.main;
        if (cam == null) return;
        var go = new GameObject("BenchmarkStatus");
        go.transform.SetParent(cam.transform, false);
        go.transform.localPosition = new Vector3(0f, -0.25f, 1.2f);
        statusText = go.AddComponent<TextMesh>();
        statusText.characterSize = 0.012f;
        statusText.fontSize = 48;
        statusText.anchor = TextAnchor.MiddleCenter;
        statusText.color = Color.white;
        Font f = null;
        try { f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch (Exception) { }
        if (f != null)
        {
            statusText.font = f;
            go.GetComponent<MeshRenderer>().material = f.material;
        }
    }

    void SetStatus(string s)
    {
        status = s;
        if (statusText != null) statusText.text = s;
        Debug.Log("Benchmark: " + s);
    }

    IEnumerator RunAll()
    {
        running = true;
        Material mat = StrokeFactory.ResolveMaterial(strokeMaterial);
        if (mat == null) { running = false; yield break; }

        string dir = Path.Combine(Application.persistentDataPath, "benchmark");
        Directory.CreateDirectory(dir);
        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        string framesPath = Path.Combine(dir, "frames_" + stamp + ".csv");
        string summaryPath = Path.Combine(dir, "summary_" + stamp + ".csv");
        var ci = CultureInfo.InvariantCulture;

        File.WriteAllText(framesPath, "condition,strokes,frame,ms\n");
        File.WriteAllText(summaryPath,
            "condition,strokes,vertices_per_stroke,frames,median_ms,p95_ms,mean_ms,max_ms,pct_missed\n");
        File.WriteAllText(Path.Combine(dir, "device_" + stamp + ".txt"),
            "device=" + SystemInfo.deviceModel + "\n" +
            "gpu=" + SystemInfo.graphicsDeviceName + "\n" +
            "api=" + SystemInfo.graphicsDeviceType + "\n" +
            "refresh=" + Screen.currentResolution.refreshRateRatio + "\n" +
            "unity=" + Application.unityVersion + "\n" +
            "mode=" + mode + "\n" +
            "points_per_stroke=" + pointsPerStroke + "\n" +
            "warmup_s=" + warmupSeconds + "\nmeasure_s=" + measureSeconds + "\n" +
            "budget_ms=" + budgetMs + "\n" +
            "lighting=true\nlike_the_app=" + likeTheApp + "\nrope_delay=" + GesturePlayback.RopeDelay.ToString(ci) + "\n");

        // Same settings every run, whatever was used in the app before.
        GesturePlayback.Lighting = true;
        GesturePlayback.Variation = 0f;
        GesturePlayback.FollowLag = likeTheApp ? 0.1f : 0f;          // Medium bounce is the app's default
        GesturePlayback.FollowSwing = likeTheApp ? 0.6f : 0f;
        GesturePlayback.FollowSettle = GesturePlayback.FollowStretch = 0f;
        GesturePlayback.ExportOnInit = false;
        float lightBefore = Shader.GetGlobalFloat("_LivingLight");

        var conditions = new List<string> { "GPU", "GPU_light" };
        if (includeCpuBaseline) conditions.Add("CPU");
        foreach (string condition in conditions)
        {
            bool cpu = condition == "CPU";
            Shader.SetGlobalFloat("_LivingLight", condition == "GPU_light" ? 1f : 0f);
            foreach (int count in strokeCounts)
            {
                GesturePlayback.UseCpuBaseline = cpu;
                SetStatus(condition + " " + count + " strokes: warm up");
                SpawnStrokes(count, mat);

                float t = 0f;
                while (t < warmupSeconds) { t += Time.unscaledDeltaTime; yield return null; }

                SetStatus(condition + " " + count + " strokes: measuring");
                var ms = new List<float>();
                var rows = new StringBuilder();
                t = 0f;
                int frame = 0;
                while (t < measureSeconds)
                {
                    float dt = Time.unscaledDeltaTime;
                    t += dt;
                    float m = dt * 1000f;
                    ms.Add(m);
                    rows.AppendFormat(ci, "{0},{1},{2},{3:F3}\n", condition, count, frame++, m);
                    yield return null;
                }
                File.AppendAllText(framesPath, rows.ToString());
                AppendSummary(summaryPath, condition, count, ms);

                ClearStrokes();
                GesturePlayback.UseCpuBaseline = false;
                yield return Resources.UnloadUnusedAssets();
                yield return null;
            }
        }

        Shader.SetGlobalFloat("_LivingLight", lightBefore);
        SetStatus("Done. Files in " + dir);
        running = false;
    }

    void AppendSummary(string path, string condition, int count, List<float> ms)
    {
        var sorted = new List<float>(ms);
        sorted.Sort();
        int n = sorted.Count;
        if (n == 0) return;
        float median = (n % 2 == 1) ? sorted[n / 2] : 0.5f * (sorted[n / 2 - 1] + sorted[n / 2]);
        float p95 = sorted[Mathf.Clamp(Mathf.CeilToInt(0.95f * n) - 1, 0, n - 1)];
        float sum = 0f; int over = 0;
        foreach (float v in sorted) { sum += v; if (v > 1.5f * budgetMs) over++; }
        string line = string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4:F3},{5:F3},{6:F3},{7:F3},{8:F2}\n",
            condition, count, vertsPerStroke, n, median, p95, sum / n, sorted[n - 1], 100f * over / n);
        File.AppendAllText(path, line);
    }

    void SpawnStrokes(int count, Material mat)
    {
        ClearStrokes();
        strokesRoot = new GameObject("BenchmarkStrokes");
        var cam = Camera.main;
        Vector3 center = transform.position;
        Quaternion rot = Quaternion.identity;
        if (cam != null)
        {
            Vector3 fwd = cam.transform.forward; fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;
            fwd.Normalize();
            center = cam.transform.position + fwd * distanceFromCamera;
            rot = Quaternion.LookRotation(fwd, Vector3.up);
        }
        strokesRoot.transform.SetPositionAndRotation(center, rot);

        // Dense grid so every stroke stays inside the view and none are culled (culling would favour the GPU path).
        int cols = Mathf.Max(1, Mathf.CeilToInt(Mathf.Sqrt(count * 1.5f)));
        int rows = Mathf.CeilToInt(count / (float)cols);
        float sx = strokeLength * 0.6f, sy = 0.04f;
        for (int i = 0; i < count; i++)
        {
            int cx = i % cols, cy = i / cols;
            Vector3 local = new Vector3((cx - (cols - 1) * 0.5f) * sx, (cy - (rows - 1) * 0.5f) * sy, 0f);
            var stroke = StrokeFactory.Build("Stroke" + i, mat, pointsPerStroke, strokeLength, halfWidth, strokesRoot.transform, local);
            foreach (var r in stroke.GetComponentsInChildren<MeshRenderer>()) r.material.SetFloat("_Shell", likeTheApp ? 1f : 0f);
            var playback = stroke.AddComponent<GesturePlayback>();
            var path = SyntheticGestures.Generate(i, 200, 0.2f);
            playback.Init(path, mode, 3f);
            if (mode == StrokeMotionMode.Shake)
            {
                var data = StrokeShaker.SimulateOffline(stroke, path, 3f, 90, out float shakeSeconds);
                playback.SetShake(data, 90, shakeSeconds);
            }
            if (i == 0)
            {
                var mf = stroke.GetComponentInChildren<MeshFilter>();
                vertsPerStroke = mf != null && mf.sharedMesh != null ? mf.sharedMesh.vertexCount : 0;
            }
        }
    }

    void ClearStrokes()
    {
        if (strokesRoot != null) Destroy(strokesRoot);
        strokesRoot = null;
    }
}
