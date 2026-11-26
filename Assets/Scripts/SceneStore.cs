using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

// Saves and loads a whole drawing: every stroke's shape, colors and, if it moves, its recorded movement, style, speed,
// Feel dials, amount and where it is in its loop (so groups keep their timing). Files are JSON in
// <persistentDataPath>/scenes. Positions are stored relative to the drawing's parent, so a scene loads where it was.
public static class SceneStore
{
    [Serializable]
    class SceneFile
    {
        public int version = 1;
        public List<StrokeData> strokes = new List<StrokeData>();
    }

    [Serializable]
    class StrokeData
    {
        public Vector3 position, scale;
        public Quaternion rotation;
        public List<Vector3> centerline = new List<Vector3>();
        public List<float> widths = new List<float>();
        public List<Vector3> ups = new List<Vector3>();
        public bool closed;
        public int group;
        public Color color, colorEnd;
        public float gradient, shell, lighting;

        public bool animated;
        public int mode;
        public float duration, speed, phase;
        public float lag, swing, settle, stretch, amount = 1f;
        public bool stillAtEnd;   // Rope: the still end is the far end, not where drawing started
        public List<Vector3> path = new List<Vector3>();
        public List<Quaternion> turns = new List<Quaternion>();
    }

    public static string Folder { get { return Path.Combine(Application.persistentDataPath, "scenes"); } }
    public static string AutosavePath { get { return Path.Combine(Folder, "autosave.json"); } }
    // The drawing that Delete All or Load replaced, for undo.
    public static string UndoPath { get { return Path.Combine(Folder, "before_replace.json"); } }

    public static string NewPath()
    {
        return Path.Combine(Folder, "scene_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".json");
    }

    // Newest manual save, or null.
    public static string Latest()
    {
        if (!Directory.Exists(Folder)) return null;
        var files = Directory.GetFiles(Folder, "scene_*.json");
        if (files.Length == 0) return null;
        Array.Sort(files, StringComparer.Ordinal);
        return files[files.Length - 1];
    }

    // Call when the app starts: turns last time's autosave into a dated save, so it can be loaded like any other and the
    // next autosave does not overwrite it. Returns the new file, or null if there was nothing to keep.
    public static string KeepAutosave(string autosave = null)
    {
        autosave = autosave ?? AutosavePath;
        if (!File.Exists(autosave)) return null;
        string kept = Path.Combine(Path.GetDirectoryName(autosave),
                                   "scene_" + File.GetLastWriteTime(autosave).ToString("yyyyMMdd_HHmmss") + "_auto.json");
        if (File.Exists(kept)) return null;
        File.Move(autosave, kept);
        return kept;
    }

    // space: the drawing's parent (positions are stored relative to it), or null for world space.
    public static int Save(List<GameObject> strokes, Transform space, string path)
    {
        var file = Describe(strokes, space);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path + ".partial", JsonUtility.ToJson(file));
        if (File.Exists(path)) File.Delete(path);
        File.Move(path + ".partial", path);   // never leave a half-written file behind
        return file.strokes.Count;
    }

    // A second stroke with the same shape, colors and movement, in the same place. Null if it has nothing to copy.
    public static GameObject Copy(GameObject stroke, Transform space, Material baseMaterial)
    {
        var made = Build(Describe(new List<GameObject> { stroke }, space), space, baseMaterial);
        return made.Count > 0 ? made[0] : null;
    }

    static SceneFile Describe(List<GameObject> strokes, Transform space)
    {
        var file = new SceneFile();
        Quaternion toLocal = space != null ? Quaternion.Inverse(space.rotation) : Quaternion.identity;
        foreach (var go in strokes)
        {
            if (go == null) continue;
            var info = go.GetComponent<StrokeInfo>();
            var renderer = go.GetComponentInChildren<MeshRenderer>();
            if (info == null || renderer == null || info.centerline.Count < 2) continue;
            var mat = renderer.sharedMaterial;
            var d = new StrokeData
            {
                position = space != null ? space.InverseTransformPoint(go.transform.position) : go.transform.position,
                rotation = toLocal * go.transform.rotation,
                scale = go.transform.localScale,
                centerline = new List<Vector3>(info.centerline),
                widths = new List<float>(info.widths),
                ups = new List<Vector3>(info.ups),
                closed = info.closed,
                group = info.group,
                color = mat.GetColor("_BaseColor"),
                colorEnd = mat.GetColor("_ColorEnd"),
                gradient = mat.GetFloat("_Gradient"),
                shell = mat.GetFloat("_Shell"),
                lighting = mat.GetFloat("_Lighting"),
            };
            var pb = go.GetComponent<GesturePlayback>();
            if (pb != null && pb.RawPositions != null && pb.RawPositions.Count > 1)
            {
                d.animated = true;
                d.mode = (int)pb.Mode;
                d.duration = pb.RecordedDuration;
                d.speed = pb.Speed;
                d.stillAtEnd = !pb.AnchorAtStart;
                d.phase = pb.PlaybackPhase;
                d.lag = pb.Lag; d.swing = pb.Swing; d.settle = pb.Settle; d.stretch = pb.Stretch; d.amount = pb.Amount;
                foreach (var p in pb.RawPositions) d.path.Add(space != null ? space.InverseTransformPoint(p) : p);
                if (pb.RawRotations != null)
                    foreach (var q in pb.RawRotations) d.turns.Add(toLocal * q);
            }
            file.strokes.Add(d);
        }
        return file;
    }

    // Builds the strokes under 'space' and starts their movement where it was saved. Returns the new strokes.
    public static List<GameObject> Load(string path, Transform space, Material baseMaterial)
    {
        if (path == null || !File.Exists(path)) return new List<GameObject>();
        return Build(JsonUtility.FromJson<SceneFile>(File.ReadAllText(path)), space, baseMaterial);
    }

    static List<GameObject> Build(SceneFile file, Transform space, Material baseMaterial)
    {
        var made = new List<GameObject>();
        if (file == null || file.strokes == null) return made;
        Quaternion toWorld = space != null ? space.rotation : Quaternion.identity;
        bool export = GesturePlayback.ExportOnInit;
        GesturePlayback.ExportOnInit = false;   // loading is not a new take
        try
        {
            int n = 0;
            var groups = new Dictionary<int, int>();   // new numbers, so loaded or copied strokes form their own groups
            foreach (var d in file.strokes)
            {
                if (d.centerline == null || d.centerline.Count < 2) continue;
                var root = new GameObject("Stroke (loaded " + n++ + ")");
                if (space != null) root.transform.SetParent(space, false);
                root.transform.position = space != null ? space.TransformPoint(d.position) : d.position;
                root.transform.rotation = toWorld * d.rotation;
                root.transform.localScale = d.scale == Vector3.zero ? Vector3.one : d.scale;

                var builder = new StrokeMeshBuilder { smoothing = 0f, minSpacing = 0f };
                for (int i = 0; i < d.centerline.Count; i++)
                {
                    float w = d.widths != null && i < d.widths.Count ? d.widths[i] : 0.01f;
                    Vector3 up = d.ups != null && i < d.ups.Count ? d.ups[i] : Vector3.up;
                    builder.AddExact(d.centerline[i], up, w);
                }
                var body = new GameObject("Body", typeof(MeshFilter), typeof(MeshRenderer));
                body.transform.SetParent(root.transform, false);
                var mesh = new Mesh { name = root.name };
                builder.Build(mesh, d.closed);
                body.GetComponent<MeshFilter>().sharedMesh = mesh;
                var mat = new Material(baseMaterial);
                mat.SetColor("_BaseColor", d.color);
                mat.color = d.color;
                mat.SetColor("_ColorEnd", d.colorEnd);
                mat.SetFloat("_Gradient", d.gradient);
                mat.SetFloat("_Shell", d.shell);
                mat.SetFloat("_Lighting", d.lighting);
                body.GetComponent<MeshRenderer>().material = mat;

                var info = root.AddComponent<StrokeInfo>();
                info.centerline = new List<Vector3>(builder.Points);
                info.length = builder.Length;
                info.closed = d.closed;
                if (d.group != 0)
                {
                    if (!groups.ContainsKey(d.group)) groups[d.group] = StrokeInfo.NewGroup();
                    info.group = groups[d.group];
                }
                info.widths = d.widths != null ? new List<float>(d.widths) : new List<float>();
                info.ups = d.ups != null ? new List<Vector3>(d.ups) : new List<Vector3>();

                if (d.animated && d.path != null && d.path.Count > 1)
                {
                    var path2 = new List<Vector3>();
                    foreach (var p in d.path) path2.Add(space != null ? space.TransformPoint(p) : p);
                    List<Quaternion> turns = null;
                    if (d.turns != null && d.turns.Count == d.path.Count)
                    {
                        turns = new List<Quaternion>();
                        foreach (var q in d.turns) turns.Add(toWorld * q);
                    }
                    var pb = root.AddComponent<GesturePlayback>();
                    pb.Init(path2, (StrokeMotionMode)d.mode, d.duration, turns, path2[0]);
                    pb.SetAnchor(!d.stillAtEnd);
                    pb.SetFollow(d.lag, d.swing, d.settle, d.stretch);
                    if (Mathf.Abs(d.amount - 1f) > 1e-4f) pb.SetAmount(d.amount);
                    pb.FollowClock(d.phase, d.speed, 0f);   // same speed, same place in the loop as when saved
                    foreach (var r in root.GetComponentsInChildren<MeshRenderer>())
                        r.material.SetFloat("_Lighting", d.lighting);
                }
                made.Add(root);
            }
        }
        finally { GesturePlayback.ExportOnInit = export; }
        return made;
    }
}
