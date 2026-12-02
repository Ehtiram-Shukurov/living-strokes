using System.Collections;
using UnityEngine;

// Automated check of the stroke workflow without a headset. Not used in normal play.
// Add to a GameObject in Play mode with the recorder and material assigned. It presses fake buttons, moves a fake hand
// and logs "[SelfTest] ..." lines to the Console, ending with PASS or FAIL. 'failures' holds the count.
public class GestureRecorderSelfTest : MonoBehaviour
{
    public GestureRecorder recorder;
    public Material material;
    public int failures;
    public bool finished;

    const int Trigger = 1, Grip = 2, A = 4, B = 8, Left = 16, Right = 32, Up = 64, Down = 128;

    void Check(bool ok, string what)
    {
        if (!ok) failures++;
        Debug.Log("[SelfTest] " + (ok ? "ok   " : "FAIL ") + what);
    }

    string Title { get { return GuidePanel.Instance != null ? GuidePanel.Instance.CurrentTitle : "(no panel)"; } }

    void CheckShortText(string screen)
    {
        string body = GuidePanel.Instance != null ? GuidePanel.Instance.CurrentBody : "";
        Check(body.Length > 0 && body.Length <= 90, screen + " text is short (" + body.Length + " characters)");
    }

    IEnumerator Press(int mask)
    {
        yield return new WaitForSeconds(0.4f);
        GestureRecorder.DebugButtons = mask;
        yield return new WaitForSeconds(0.25f);
        GestureRecorder.DebugButtons = 0;
    }

    // Hold the trigger for a while, as if recording a movement.
    IEnumerator HoldTrigger(float seconds)
    {
        yield return new WaitForSeconds(0.4f);
        GestureRecorder.DebugButtons = Trigger;
        yield return new WaitForSeconds(seconds);
        GestureRecorder.DebugButtons = 0;
    }

    IEnumerator WaitTitle(string contains, float timeout = 10f)
    {
        float t = 0f;
        while (t < timeout && !Title.Contains(contains)) { t += Time.unscaledDeltaTime; yield return null; }
        Check(Title.Contains(contains), "screen shows '" + contains + "' (is '" + Title + "')");
    }

    // The style screen is up and, unless style is empty, that style is chosen.
    IEnumerator WaitStyle(string style, float timeout = 10f)
    {
        float t = 0f;
        System.Func<bool> there = () => GuidePanel.Instance != null && GuidePanel.Instance.CurrentStyle.Length > 0 &&
                                        (style.Length == 0 || GuidePanel.Instance.CurrentStyle == style);
        while (t < timeout && !there()) { t += Time.unscaledDeltaTime; yield return null; }
        Check(there(), "style screen" + (style.Length > 0 ? " with " + style + " chosen" : "") + " (is '" + Style + "', '" + Title + "')");
    }

    string Style { get { return GuidePanel.Instance != null ? GuidePanel.Instance.CurrentStyle : ""; } }

    // Thumbstick right or left on the style screen.
    IEnumerator ChangeStyle(int direction)
    {
        yield return Press(direction);
        yield return new WaitForSeconds(0.3f);
    }

    // Style screen -> Rope options -> move the still end to the other side -> back.
    IEnumerator FlipStill()
    {
        yield return Press(A);
        yield return WaitTitle("Rope options");
        yield return Press(Down);
        yield return Press(Right);
        yield return Press(Grip);
        yield return WaitStyle("Rope");
    }

    bool sweep;   // true = the fake hand moves in a straight line instead of circles
    float sweepStart, handTime;

    bool handPinned;      // true = the fake hand stays at pinnedHand (used to touch strokes)
    Vector3 pinnedHand;

    IEnumerator MoveHand()
    {
        float t = 0f;
        while (true)
        {
            t += Time.deltaTime;
            handTime = t;
            if (handPinned) { GestureRecorder.DebugHandPosition = pinnedHand; yield return null; continue; }
            GestureRecorder.DebugHandPosition = sweep
                ? new Vector3(-0.3f + Mathf.Min((t - sweepStart) * 0.25f, 0.6f), 1.4f, 1f)
                : new Vector3(Mathf.Cos(t * 3f) * 0.15f, 1.4f + Mathf.Sin(t * 3f) * 0.12f, 1f);
            GestureRecorder.DebugHandRotation = Quaternion.Euler(0f, 0f, Mathf.Sin(t * 2f) * 30f);
            yield return null;
        }
    }

    float Mat(GameObject stroke, string prop)
    {
        return stroke.GetComponentInChildren<MeshRenderer>().material.GetFloat(prop);
    }

    // Loop position the shader is using right now (same formula as the shader; properties it lacks read as 0).
    static float ShaderPhase(Material m)
    {
        return m.GetFloat("_StartPhase") + (Time.time - m.GetFloat("_ClockStart")) * m.GetFloat("_Speed");
    }

    // Vertices the shader can move outside the box Unity uses to decide whether the stroke is on screen.
    static int VerticesOutsideBounds(GameObject stroke, GesturePlayback pb)
    {
        var filter = stroke.GetComponentInChildren<MeshFilter>();
        Bounds box = stroke.GetComponentInChildren<MeshRenderer>().localBounds;
        box.Expand(0.001f);
        var verts = filter.sharedMesh.vertices;
        var uvs = filter.sharedMesh.uv;
        var normals = filter.sharedMesh.normals;
        var fromCenter = new System.Collections.Generic.List<Vector3>();
        var tangents = new System.Collections.Generic.List<Vector3>();
        filter.sharedMesh.GetUVs(1, fromCenter);
        filter.sharedMesh.GetUVs(2, tangents);
        int outside = 0;
        foreach (var mode in GesturePlayback.Styles)
            for (int k = 0; k < 24; k++)
                for (int i = 0; i < verts.Length; i++)
                {
                    pb.DeformVertex(mode, uvs[i].x, k / 24f, verts[i], normals[i], fromCenter[i], tangents[i], out Vector3 p, out _);
                    // The cycle-to-cycle variation can stretch the movement by this much.
                    if (!box.Contains(verts[i] + (p - verts[i]) * (1f + GesturePlayback.Variation))) outside++;
                }
        return outside;
    }

    static int MotionTextures()
    {
        int n = 0;
        foreach (var t in Resources.FindObjectsOfTypeAll<Texture2D>())
            if (t.height == 1 && t.format == TextureFormat.RGBAFloat) n++;
        return n;
    }

    static int StrokeMaterials()
    {
        int n = 0;
        foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
            if (m.shader != null && m.shader.name == "Custom/LivingStroke_GPU") n++;
        return n;
    }

    // A bent tube must stay round and lit correctly: each ring should stay square to the bent centerline.
    // Measured on the deformed vertices: the worst angle between a normal and its ideal (90 degrees to the tube), and the
    // thinnest the tube gets compared with how it was drawn.
    // This holds as long as the movement does not fold the line back over itself (points sliding along the stroke farther
    // than their spacing). Both styles are checked with a large 24 cm movement.
    // A new stroke can take the last saved movement with one press.
    IEnumerator CheckSameAsLast(Material mat)
    {
        var first = StrokeFactory.Build("SelfTestSource", mat, 60, 0.3f, 0.01f, null, new Vector3(0f, 1.6f, 1.5f));
        recorder.StartRecording(first);
        yield return HoldTrigger(0.8f);
        yield return WaitStyle("");
        yield return Press(Trigger);
        yield return new WaitForSeconds(1.2f);

        var second = StrokeFactory.Build("SelfTestCopy", mat, 60, 0.3f, 0.01f, null, new Vector3(0.6f, 1.6f, 1.5f));
        recorder.StartRecording(second);
        yield return WaitTitle("Hold the trigger and move");
        yield return Press(A);
        yield return new WaitForSeconds(1f);
        var a = first.GetComponent<GesturePlayback>();
        var b = second.GetComponent<GesturePlayback>();
        Check(!recorder.IsRecording && a != null && b != null, "A gives the new stroke a movement in one press");
        if (a == null || b == null) yield break;
        bool same = a.Offsets.Length == b.Offsets.Length;
        for (int i = 0; same && i < a.Offsets.Length; i++) same = (a.Offsets[i] - b.Offsets[i]).sqrMagnitude < 1e-8f;
        Check(same && a.Mode == b.Mode && Mathf.Abs(a.Speed - b.Speed) < 0.001f, "it is the same movement, style and speed");
        float behind = a.PlaybackPhase - b.PlaybackPhase;
        Check(Mathf.Abs(behind - 0.6f * recorder.sameMovementLag) < 0.01f, "the farther stroke plays it later (" + behind.ToString("0.00") + " of a loop)");
    }

    VRDrawing Drawing { get { return recorder.GetComponent<VRDrawing>(); } }

    // A quick squeeze of the grip button at a point.
    void Squeeze(Vector3 at)
    {
        Drawing.GripDown(at, Quaternion.identity);
        Drawing.GripUp();
    }

    static Vector3 PointOn(GameObject stroke, int i = 10)
    {
        return stroke.transform.TransformPoint(stroke.GetComponent<StrokeInfo>().centerline[i]);
    }

    static int Group(GameObject stroke) { return stroke.GetComponent<StrokeInfo>().group; }

    // The stroke you see is the stroke you can grab, even when it has moved far from where it was drawn.
    IEnumerator CheckPickingMovingStroke(Material mat)
    {
        var stroke = StrokeFactory.Build("SelfTestSeen", mat, 60, 0.3f, 0.01f, null, new Vector3(0f, 5f, 1.5f));
        var pb = stroke.AddComponent<GesturePlayback>();
        pb.Init(Flick(), StrokeMotionMode.Rope, 1.5f);
        float peak = 0f, most = 0f;
        for (int k = 0; k < 100; k++)
        {
            float far = pb.MotionAt(StrokeMotionMode.Rope, 1f, k / 100f).magnitude;
            if (far > most) { most = far; peak = k / 100f; }
        }
        pb.FollowClock(peak, 0.0001f, 0f);   // hold the loop at its farthest moment
        yield return null;
        var line = stroke.GetComponent<StrokeInfo>().centerline;
        pb.CurrentMotion(1f, out Vector3 offset, out Quaternion turn);
        Vector3 seen = stroke.transform.TransformPoint(line[line.Count - 1] + offset);
        float away = (seen - PointOn(stroke, line.Count - 1)).magnitude;
        Check(away > Drawing.pickRadius * 1.5f && Drawing.FindStroke(seen) == stroke,
              "a moving stroke is grabbed where you see it (" + (away * 100f).ToString("0") + " cm from where it was drawn)");
        Check(Drawing.FindStroke(seen + new Vector3(0f, 0f, 0.5f)) == null, "empty air grabs nothing");
        Destroy(stroke);
        yield return null;
    }

    // Squeeze strokes to pick them, A to give them one movement; they stay a group.
    IEnumerator CheckGroup(Material mat)
    {
        var drawing = Drawing;
        if (drawing == null) { Check(false, "the recorder has a VRDrawing for groups"); yield break; }
        var strokes = new System.Collections.Generic.List<GameObject>();
        for (int i = 0; i < 3; i++)
            strokes.Add(StrokeFactory.Build("SelfTestGroup" + i, mat, 40, 0.2f, 0.01f, null, new Vector3(-0.3f + 0.3f * i, 2.4f, 1.5f)));
        foreach (var s in strokes) Squeeze(PointOn(s));
        yield return new WaitForSeconds(0.3f);
        Check(drawing.PickedCount == 3 && !recorder.IsRecording, "three squeezes pick three strokes and nothing starts by itself");
        Check(Mathf.Approximately(strokes[0].GetComponentInChildren<MeshRenderer>().material.GetFloat("_Highlight"), 1f), "picked strokes are shown lighter");
        Check(Title.Contains("3 strokes picked"), "the panel says how many are picked ('" + Title + "')");
        CheckShortText("picked screen");

        drawing.AnimatePicked();
        yield return WaitTitle("Hold the trigger and move");
        yield return HoldTrigger(0.8f);
        yield return WaitStyle("");
        var group = strokes.ConvertAll(s => s.GetComponent<GesturePlayback>());
        Check(group.TrueForAll(p => p != null), "every stroke in the group gets the movement");
        if (!group.TrueForAll(p => p != null)) yield break;
        bool same = true;
        for (int i = 1; i < 3; i++) same &= group[i].Offsets.Length == group[0].Offsets.Length && (group[i].Offsets[5] - group[0].Offsets[5]).sqrMagnitude < 1e-10f;
        Check(same, "they share the same movement");
        Vector3 start = group[0].RawPositions[0];
        float d0 = Vector3.Distance(strokes[0].transform.TransformPoint(strokes[0].GetComponent<StrokeInfo>().centerline[0]), start);
        float d2 = Vector3.Distance(strokes[2].transform.TransformPoint(strokes[2].GetComponent<StrokeInfo>().centerline[0]), start);
        float behind = group[0].PlaybackPhase - group[2].PlaybackPhase;
        Check(Mathf.Abs(behind - (d2 - d0) * recorder.sameMovementLag) < 0.01f, "farther strokes in the group play it later (" + behind.ToString("0.00") + " of a loop)");

        yield return FlipStill();
        Check(group.TrueForAll(p => !p.AnchorAtStart), "Rope options moves the still ends of the whole group");
        yield return FlipStill();
        yield return ChangeStyle(Right);
        Check(group.TrueForAll(p => p.Mode == StrokeMotionMode.Pulse), "changing style changes the whole group");
        yield return Press(Trigger);
        yield return new WaitForSeconds(1.2f);
        Check(!recorder.IsRecording && drawing.PickedCount == 0, "keeping ends the group screen and lets go of the strokes");
        Check(Mathf.Approximately(strokes[0].GetComponentInChildren<MeshRenderer>().material.GetFloat("_Highlight"), 0f), "the strokes are no longer shown as picked");
        Check(Group(strokes[0]) != 0 && Group(strokes[1]) == Group(strokes[0]) && Group(strokes[2]) == Group(strokes[0]), "they stay a group");

        Squeeze(PointOn(strokes[0]));
        Check(drawing.PickedCount == 3, "squeezing one stroke of a group picks all of it (" + drawing.PickedCount + ")");
        Squeeze(PointOn(strokes[1]));
        Check(drawing.PickedCount == 2 && !drawing.IsPicked(strokes[1]), "squeezing a picked stroke again lets go of just that one");
        Squeeze(new Vector3(3f, 3f, 3f));
        Check(drawing.PickedCount == 0, "a squeeze in empty air lets go of everything");

        Squeeze(PointOn(strokes[0]));
        drawing.AnimatePicked();
        yield return WaitStyle("Turn");        // straight to its motion, nothing recorded again
        float speed = group[2].Speed;
        yield return Press(Up);
        yield return new WaitForSeconds(0.2f);
        Check(group[2].Speed > speed * 1.2f, "A on a group changes the motion of all of it without recording");
        yield return Press(Trigger);
        yield return new WaitForSeconds(1.2f);

        // Drag one: the whole group comes along. A on the way leaves a group of copies.
        int before = FindObjectsByType<StrokeInfo>(FindObjectsSortMode.None).Length;
        Vector3 at = PointOn(strokes[0]), far = PointOn(strokes[2]);
        drawing.GripDown(at, Quaternion.identity);
        drawing.GripMove(at + new Vector3(0f, 0.4f, 0f), Quaternion.identity);
        drawing.LeaveCopy();
        drawing.GripUp();
        yield return null;
        Check((PointOn(strokes[2]) - far - new Vector3(0f, 0.4f, 0f)).magnitude < 0.002f && drawing.PickedCount == 0,
              "dragging one stroke of a group moves the group");
        var all = FindObjectsByType<StrokeInfo>(FindObjectsSortMode.None);
        var copies = new System.Collections.Generic.List<StrokeInfo>();
        foreach (var info in all) if (info.name.StartsWith("Stroke (loaded")) copies.Add(info);
        Check(all.Length == before + 3 && copies.Count >= 3, "the copies are three new strokes");
        if (copies.Count >= 3)
        {
            int id = copies[copies.Count - 1].group;
            Check(id != 0 && id != Group(strokes[0]) && copies.FindAll(c => c.group == id).Count == 3, "the copies form their own group");
        }
        drawing.UndoLast();
        drawing.UndoLast();
        yield return null;
        Check((PointOn(strokes[2]) - far).magnitude < 0.002f && FindObjectsByType<StrokeInfo>(FindObjectsSortMode.None).Length == before,
              "B twice puts the group back and removes the copies");
        foreach (var s in strokes) Destroy(s);
        yield return null;
    }

    // One moving stroke can be changed without recording again, and B undoes that change.
    IEnumerator CheckEditAndUndo(Material mat)
    {
        var drawing = recorder.GetComponent<VRDrawing>();
        var stroke = StrokeFactory.Build("SelfTestEdit", mat, 60, 0.3f, 0.01f, null, new Vector3(0f, 2.8f, 1.5f));
        var pb = stroke.AddComponent<GesturePlayback>();
        pb.Init(Flick(), StrokeMotionMode.Rope, 1.5f);
        Vector3 tipBefore = pb.MotionAt(StrokeMotionMode.Rope, 1f, 0.4f);

        Squeeze(PointOn(stroke));
        drawing.AnimatePicked();
        yield return WaitStyle("Rope");              // straight to the style screen, nothing re-recorded
        Check(stroke.GetComponent<GesturePlayback>() == pb && (pb.MotionAt(StrokeMotionMode.Rope, 1f, 0.4f) - tipBefore).magnitude < 1e-4f,
              "selecting one moving stroke reopens it with the same movement");
        yield return FlipStill();
        Check(!pb.AnchorAtStart && pb.MotionAt(StrokeMotionMode.Rope, 1f, 0.4f).magnitude < 0.002f
              && pb.MotionAt(StrokeMotionMode.Rope, 0f, 0.4f).magnitude > 0.01f,
              "Rope options moves the still end to the other side");
        var dot = GameObject.Find("StillEndDot");
        var line = stroke.GetComponent<StrokeInfo>().centerline;
        Check(dot != null && Vector3.Distance(dot.transform.position, stroke.transform.TransformPoint(line[line.Count - 1])) < 0.001f,
              "the dot moves with it");
        yield return ChangeStyle(Right);
        yield return Press(Trigger);
        yield return new WaitForSeconds(1.2f);
        Check(!recorder.IsRecording && pb.Mode == StrokeMotionMode.Pulse, "the edit is saved");

        drawing.UndoLast();
        yield return null;
        var after = stroke.GetComponent<GesturePlayback>();
        Check(after != null && after.Mode == StrokeMotionMode.Rope && after.AnchorAtStart && stroke != null, "B undoes the motion change, not the stroke");

        // A group of still strokes: undo makes them still again.
        var a = StrokeFactory.Build("SelfTestUndoA", mat, 40, 0.2f, 0.01f, null, new Vector3(0.5f, 2.8f, 1.5f));
        var b = StrokeFactory.Build("SelfTestUndoB", mat, 40, 0.2f, 0.01f, null, new Vector3(0.8f, 2.8f, 1.5f));
        Squeeze(PointOn(a));
        Squeeze(PointOn(b));
        drawing.AnimatePicked();
        yield return WaitTitle("Hold the trigger and move");
        yield return HoldTrigger(0.8f);
        yield return WaitStyle("");
        yield return Press(Trigger);
        yield return new WaitForSeconds(1.2f);
        Check(a.GetComponent<GesturePlayback>() != null && b.GetComponent<GesturePlayback>() != null, "the group moves");
        drawing.UndoLast();
        yield return null;
        yield return null;
        Check(a != null && b != null && a.GetComponent<GesturePlayback>() == null && b.GetComponent<GesturePlayback>() == null
              && Mathf.Approximately(a.GetComponentInChildren<MeshRenderer>().material.GetFloat("_Amplitude"), 0f),
              "undo makes a newly animated group still again");
        Destroy(stroke);
        Destroy(a);
        Destroy(b);
    }

    // Nothing is lost by accident: a picked stroke, Delete All and Load can all be undone, and last time's autosave is kept.
    IEnumerator CheckDeleteAndRecover(Material mat)
    {
        var drawing = recorder.GetComponent<VRDrawing>();
        var moving = StrokeFactory.Build("SelfTestKeepA", mat, 60, 0.3f, 0.01f, null, new Vector3(0f, 3.6f, 1.5f));
        moving.AddComponent<GesturePlayback>().Init(Flick(), StrokeMotionMode.Rope, 1.5f);
        var still = StrokeFactory.Build("SelfTestKeepB", mat, 60, 0.3f, 0.01f, null, new Vector3(0.7f, 3.6f, 1.5f));
        string two = System.IO.Path.Combine(Application.temporaryCachePath, "selftest_two.json");
        string one = System.IO.Path.Combine(Application.temporaryCachePath, "selftest_one.json");
        SceneStore.Save(new System.Collections.Generic.List<GameObject> { moving, still }, drawing.artworkParent, two);
        SceneStore.Save(new System.Collections.Generic.List<GameObject> { still }, drawing.artworkParent, one);
        Destroy(moving);
        Destroy(still);
        yield return null;
        drawing.LoadScene(two);
        yield return null;
        Check(drawing.Strokes.Count == 2, "two strokes to work with (" + drawing.Strokes.Count + ")");
        if (drawing.Strokes.Count != 2) yield break;

        System.Func<GameObject, Vector3> middle = s => s.transform.TransformPoint(s.GetComponent<StrokeInfo>().centerline[10]);
        var a = drawing.Strokes[0];
        var b = drawing.Strokes[1];

        // Pick and press B.
        Squeeze(middle(a));
        drawing.DeletePicked();
        yield return null;
        Check(!a.activeSelf && drawing.Strokes.Count == 1 && drawing.PickedCount == 0, "B deletes what is picked");
        drawing.UndoLast();
        yield return null;
        Check(a.activeSelf && drawing.Strokes.Count == 2, "and B again brings it back");

        // From the motion screen of the moving stroke.
        Squeeze(middle(a));
        drawing.AnimatePicked();
        yield return WaitStyle("Rope");
        yield return Press(B);
        yield return new WaitForSeconds(1.2f);
        Check(!recorder.IsRecording && !a.activeSelf && drawing.Strokes.Count == 1, "B deletes the picked moving stroke only");
        drawing.UndoLast();
        yield return null;
        Check(a != null && a.activeSelf && drawing.Strokes.Count == 2 && drawing.Strokes[0] == a && a.GetComponent<GesturePlayback>() != null,
              "B brings the deleted stroke back, still moving");

        // From the record screen of the still stroke.
        Squeeze(middle(b));
        drawing.AnimatePicked();
        yield return WaitTitle("Hold the trigger and move");
        yield return Press(B);
        yield return new WaitForSeconds(1.2f);
        Check(!recorder.IsRecording && !b.activeSelf && drawing.Strokes.Count == 1, "B deletes a picked still stroke");
        drawing.UndoLast();
        yield return null;
        Check(b.activeSelf && drawing.Strokes.Count == 2, "and brings it back");

        // Delete All, then B.
        drawing.DeleteAll();
        yield return null;
        Check(drawing.Strokes.Count == 0, "Delete All clears the drawing");
        drawing.UndoLast();
        yield return null;
        int moves = 0;
        foreach (var s in drawing.Strokes) if (s.GetComponent<GesturePlayback>() != null) moves++;
        Check(drawing.Strokes.Count == 2 && moves == 1, "B after Delete All brings the drawing and its movement back");

        // Load over a drawing, then B.
        drawing.LoadScene(one);
        yield return null;
        Check(drawing.Strokes.Count == 1, "loading replaces the drawing");
        drawing.UndoLast();
        yield return null;
        Check(drawing.Strokes.Count == 2, "B after loading brings the replaced drawing back");

        // Last time's autosave becomes a dated save that loading can find.
        string folder = System.IO.Path.Combine(Application.temporaryCachePath, "selftest_autosave");
        if (System.IO.Directory.Exists(folder)) System.IO.Directory.Delete(folder, true);
        System.IO.Directory.CreateDirectory(folder);
        string auto = System.IO.Path.Combine(folder, "autosave.json");
        System.IO.File.Copy(two, auto);
        string kept = SceneStore.KeepAutosave(auto);
        Check(kept != null && System.IO.File.Exists(kept) && !System.IO.File.Exists(auto)
              && System.IO.Path.GetFileName(kept).StartsWith("scene_"), "last time's autosave is kept as a save");

        AppGuide.Instance.ShowMenu();
        Check(GuidePanel.Instance.CurrentBody.Contains("Save drawing") && GuidePanel.Instance.CurrentBody.Contains("Open last save"),
              "the menu offers save and open");
        AppGuide.Instance.Close();

        drawing.DeleteAll();
        System.IO.Directory.Delete(folder, true);
        System.IO.File.Delete(two);
        System.IO.File.Delete(one);
        yield return null;
    }

    // Picked strokes can be moved and turned, their movement turns with them, and copies can be left on the way.
    IEnumerator CheckMoveAndCopy(Material mat)
    {
        var drawing = recorder.GetComponent<VRDrawing>();
        var made = StrokeFactory.Build("SelfTestMove", mat, 60, 0.3f, 0.01f, null, new Vector3(0f, 4.2f, 1.5f));
        var first = made.AddComponent<GesturePlayback>();
        first.Init(Flick(), StrokeMotionMode.Rope, 1.5f);
        first.SetFollow(0.1f, 0.6f, 0f);
        string path = System.IO.Path.Combine(Application.temporaryCachePath, "selftest_move.json");
        SceneStore.Save(new System.Collections.Generic.List<GameObject> { made }, drawing.artworkParent, path);
        Destroy(made);
        yield return null;
        drawing.LoadScene(path);
        yield return null;
        System.IO.File.Delete(path);
        if (drawing.Strokes.Count != 1) { Check(false, "a stroke to move (" + drawing.Strokes.Count + ")"); yield break; }

        var stroke = drawing.Strokes[0];
        var pb = stroke.GetComponent<GesturePlayback>();
        System.Func<GameObject, Vector3> middle = s => s.transform.TransformPoint(s.GetComponent<StrokeInfo>().centerline[10]);
        float peak = 0f, most = 0f;   // the loop moment when the free end is farthest from rest
        for (int k = 0; k < 100; k++)
        {
            float far = pb.MotionAt(StrokeMotionMode.Rope, 1f, k / 100f).magnitude;
            if (far > most) { most = far; peak = k / 100f; }
        }
        System.Func<GameObject, Vector3> tip = s => s.transform.TransformVector(s.GetComponent<GesturePlayback>().MotionAt(StrokeMotionMode.Rope, 1f, peak));
        Vector3 at = middle(stroke), motion = tip(stroke), path0 = pb.RawPositions[40] - pb.RawPositions[0];
        Check(motion.magnitude > 0.02f, "the free end is moving at the moment compared (" + (motion.magnitude * 100f).ToString("0.0") + " cm)");

        Vector3 hand = at, shift = new Vector3(0.3f, 0.1f, 0f);
        Quaternion turn = Quaternion.Euler(0f, 0f, 90f);
        drawing.GripDown(hand, Quaternion.identity);
        drawing.GripMove(hand + shift, turn);
        drawing.GripUp();
        yield return null;
        yield return null;
        Check(!recorder.IsRecording && drawing.PickedCount == 0, "dragging picks nothing and starts nothing");
        Check((middle(stroke) - (at + shift)).magnitude < 0.002f, "the held point moves with the hand");
        Check((tip(stroke) - turn * motion).magnitude < 0.001f, "the movement turns with the stroke");
        Check((pb.RawPositions[40] - pb.RawPositions[0] - turn * path0).magnitude < 0.001f, "the recorded path turns with it");
        var twin = SceneStore.Copy(stroke, drawing.artworkParent, mat);
        yield return null;
        Check(twin != null && (middle(twin) - middle(stroke)).magnitude < 0.001f && (tip(twin) - tip(stroke)).magnitude < 0.001f,
              "a rebuilt copy of the moved stroke moves the same way (" + (twin != null ? ((tip(twin) - tip(stroke)).magnitude * 1000f).ToString("0.00") : "-") + " mm)");
        Destroy(twin);

        drawing.UndoLast();
        yield return null;
        Check((middle(stroke) - at).magnitude < 0.001f && (tip(stroke) - motion).magnitude < 0.001f, "B puts it back, movement and all");

        // Leave a copy on the way.
        drawing.GripDown(hand, Quaternion.identity);
        drawing.GripMove(hand + new Vector3(0.4f, 0f, 0f), Quaternion.identity);
        drawing.LeaveCopy();
        drawing.GripMove(hand + new Vector3(0.8f, 0f, 0f), Quaternion.identity);
        drawing.GripUp();
        yield return null;
        yield return null;
        Check(drawing.Strokes.Count == 2, "A leaves a copy while moving (" + drawing.Strokes.Count + " strokes)");
        if (drawing.Strokes.Count == 2)
        {
            var copy = drawing.Strokes[1];
            var cp = copy.GetComponent<GesturePlayback>();
            Check((middle(copy) - (at + new Vector3(0.4f, 0f, 0f))).magnitude < 0.002f
                  && (middle(stroke) - (at + new Vector3(0.8f, 0f, 0f))).magnitude < 0.002f, "the copy stays where it was left, the original goes on");
            float behind = pb.PlaybackPhase - (cp != null ? cp.PlaybackPhase : 0f);
            Check(cp != null && cp.Swing == pb.Swing && Mathf.Abs(behind - 0.4f * recorder.sameMovementLag) < 0.02f,
                  "the copy moves the same way, a little later (" + behind.ToString("0.00") + " of a loop)");
            drawing.UndoLast();
            yield return null;
            Check((middle(stroke) - at).magnitude < 0.001f && drawing.Strokes.Count == 2, "B first moves the original back");
            drawing.UndoLast();
            yield return null;
            Check(drawing.Strokes.Count == 1 && copy == null, "B again removes the copy");
        }

        // A squeeze with a little hand shake picks and moves nothing.
        drawing.GripDown(hand, Quaternion.identity);
        drawing.GripMove(hand + new Vector3(0.008f, 0f, 0f), Quaternion.Euler(0f, 5f, 0f));
        drawing.GripUp();
        yield return null;
        Check((middle(stroke) - at).magnitude < 0.001f && drawing.PickedCount == 1, "a squeeze with a shaky hand picks without moving");
        drawing.AnimatePicked();
        yield return WaitStyle("Rope");
        yield return Press(Trigger);
        yield return new WaitForSeconds(1.2f);
        drawing.DeleteAll();
        yield return null;
    }

    // The menu: switches work and are remembered, clearing asks twice, closing returns to drawing.
    IEnumerator CheckMenu(AppGuide guide)
    {
        guide.ShowMenu();
        Check(guide.Blocking && guide.MenuOpen && Title == "Menu", "the menu opens and the controller stops drawing");
        System.Action<int> go = row => { for (int i = 0; i < AppGuide.Rows && guide.MenuRow != row; i++) guide.MenuMove(1); };
        bool light = recorder.travellingLight, glow = guide.Glow, sound = Sfx.On;
        go(AppGuide.RowLight); guide.MenuSelect();
        Check(recorder.travellingLight != light && Mathf.Approximately(Shader.GetGlobalFloat("_LivingLight"), light ? 0f : 1f), "the menu switches the moving light");
        guide.MenuSelect();
        go(AppGuide.RowGlow); guide.MenuSelect();
        Check(guide.Glow != glow && Mathf.Approximately(Shader.GetGlobalFloat("_HideGlow"), glow ? 1f : 0f), "the menu switches the glow");
        guide.MenuSelect();
        go(AppGuide.RowSound); guide.MenuSelect();
        Check(Sfx.On != sound, "the menu switches the sounds");
        guide.MenuSelect();
        var stroke = StrokeFactory.Build("SelfTestMenuStroke", StrokeFactory.ResolveMaterial(material), 40, 0.2f, 0.01f, Drawing.artworkParent, new Vector3(0f, 5f, 1.5f));
        go(AppGuide.RowClear); guide.MenuSelect();
        yield return null;
        Check(stroke != null && guide.MenuOpen && GuidePanel.Instance.CurrentBody.Contains("A again to clear"), "clearing asks a second time");
        guide.MenuSelect();
        yield return null;
        Check(stroke == null && !guide.Blocking, "the second A clears and closes the menu");
        guide.ShowMenu();
        guide.Choose(false);
        Check(!guide.Blocking && Title != "Menu", "B closes the menu");
    }

    // The tutorial waits for each thing to be done, in order.
    IEnumerator CheckTutorial(Material mat)
    {
        var guide = AppGuide.Instance;
        var drawing = Drawing;
        yield return CheckMenu(guide);
        guide.ShowHelp();
        Check(guide.Blocking && Title.Contains("Controls"), "the help card lists the controls");
        guide.Choose(false);                               // B on the help card = tutorial
        yield return null;
        Check(guide.TutorialRunning && guide.TutorialStep == 0 && GuidePanel.Instance.CoachText.Contains("1 / " + AppGuide.TaskCount),
              "the tutorial starts at its first task");

        var a = StrokeFactory.Build("SelfTestLearnA", mat, 60, 0.3f, 0.01f, null, new Vector3(0f, 5.6f, 1.5f));
        recorder.StartRecording(a);
        yield return new WaitForSeconds(0.3f);
        Check(guide.TutorialStep == 1, "drawing moves on (step " + guide.TutorialStep + ")");
        yield return HoldTrigger(0.8f);
        yield return WaitStyle("");
        yield return null;
        Check(guide.TutorialStep == 2, "performing moves on (step " + guide.TutorialStep + ")");
        yield return Press(Trigger);
        yield return new WaitForSeconds(1.2f);
        Check(guide.TutorialStep == 3, "keeping moves on (step " + guide.TutorialStep + ")");
        var b = StrokeFactory.Build("SelfTestLearnB", mat, 60, 0.3f, 0.01f, null, new Vector3(0.6f, 5.6f, 1.5f));
        recorder.StartRecording(b);
        yield return WaitTitle("Hold the trigger and move");
        yield return Press(Grip);
        yield return new WaitForSeconds(1.2f);
        Check(guide.TutorialStep == 4, "a still stroke moves on (step " + guide.TutorialStep + ")");
        Squeeze(PointOn(a));
        Squeeze(PointOn(b));
        yield return null;
        yield return null;
        Check(guide.TutorialStep == 5, "picking two moves on (step " + guide.TutorialStep + ")");
        drawing.AnimatePicked();
        yield return WaitTitle("Hold the trigger and move");
        yield return HoldTrigger(0.8f);
        yield return WaitStyle("");
        yield return Press(Trigger);
        yield return new WaitForSeconds(1.2f);
        Check(guide.TutorialStep == 6, "animating them together moves on (step " + guide.TutorialStep + ")");
        Vector3 at = PointOn(a);
        drawing.GripDown(at, Quaternion.identity);
        drawing.GripMove(at + new Vector3(0f, 0.2f, 0f), Quaternion.identity);
        drawing.GripUp();
        yield return null;
        Check(guide.TutorialStep == 7, "dragging moves on (step " + guide.TutorialStep + ")");
        drawing.UndoLast();
        yield return null;
        yield return null;
        Check(GuidePanel.Instance.CoachText.Contains("That is everything"), "undo finishes the tutorial");
        guide.StopTutorial();
        Check(GuidePanel.Instance.CoachText.Length == 0, "the tutorial card goes away");
        Destroy(a);
        Destroy(b);
        yield return null;
    }

    // A recorded take is saved with what the controller really tracked, and copies are not saved again.
    IEnumerator CheckExport(Material mat)
    {
        string dir = System.IO.Path.Combine(Application.persistentDataPath, "exports");
        System.Func<string, string[]> files = pattern => System.IO.Directory.Exists(dir)
            ? System.IO.Directory.GetFiles(dir, pattern) : new string[0];
        foreach (var f in files("selftest_*")) System.IO.File.Delete(f);
        bool wasExporting = recorder.exportTakes;
        string wasLabel = recorder.exportLabel;
        recorder.exportTakes = true;
        recorder.exportLabel = "selftest";
        sweep = true;

        var stroke = StrokeFactory.Build("SelfTestExport", mat, 60, 0.3f, 0.01f, null, new Vector3(0f, 1.8f, 1.5f));
        recorder.StartRecording(stroke);
        sweepStart = handTime + 0.4f;
        StartCoroutine(HoldTrigger(1.0f));
        yield return new WaitForSeconds(0.9f);
        System.Threading.Thread.Sleep(300);               // a dropped frame in the middle of the take must not bend its timing
        yield return new WaitForSeconds(0.6f);
        yield return WaitStyle("");
        yield return Press(Trigger);
        yield return new WaitForSeconds(1.2f);
        sweep = false;

        Check(files("selftest_*_raw.csv").Length == 1 && files("selftest_*_tip.csv").Length == 1
              && files("selftest_*_motion_rigid.csv").Length == 1, "a take saves the raw path, the free end and the rigid baseline");
        if (files("selftest_*_raw.csv").Length == 1 && files("selftest_*_tip.csv").Length == 1)
        {
            var raw = System.IO.File.ReadAllLines(files("selftest_*_raw.csv")[0]);
            var tip = System.IO.File.ReadAllLines(files("selftest_*_tip.csv")[0]);
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            System.Func<string, Vector3> point = line =>
            {
                var c = line.Split(',');
                return new Vector3(float.Parse(c[1], ci), float.Parse(c[2], ci), float.Parse(c[3], ci));
            };
            Vector3 start = point(raw[1]);
            float worst = 0f;
            for (int i = 1; i < raw.Length && i < tip.Length; i++)
                worst = Mathf.Max(worst, (point(tip[i]) - (point(raw[i]) - start)).magnitude);
            // A straight sweep plays back and forth with nothing removed, so the free end should follow it closely.
            Check(raw.Length > 20 && raw.Length == tip.Length && worst < 0.02f, "the free end follows a straight sweep (worst " + (worst * 1000f).ToString("0.0") + " mm)");
        }

        var copy = StrokeFactory.Build("SelfTestExportCopy", mat, 60, 0.3f, 0.01f, null, new Vector3(0.4f, 1.8f, 1.5f));
        recorder.StartRecording(copy);
        yield return WaitTitle("Hold the trigger and move");
        yield return Press(A);
        yield return new WaitForSeconds(1f);
        Check(files("selftest_*_gesture.csv").Length == 1, "Same as last does not save a duplicate take");

        foreach (var f in files("selftest_*")) System.IO.File.Delete(f);
        recorder.exportTakes = wasExporting;
        recorder.exportLabel = wasLabel;
    }

    static System.Collections.Generic.List<Vector3> Flick()
    {
        var path = new System.Collections.Generic.List<Vector3>();
        for (int i = 0; i < 120; i++)
        {
            float t = i / 119f;
            float x = (t - 0.3f) / 0.08f;
            path.Add(new Vector3(0f, 0.15f * Mathf.Exp(-x * x), 0f));
        }
        return path;
    }

    // Follow-through on Rope: dials at 0 are plain Rope, Swing makes the free end go past rest and back, the still end
    // stays still, the loop has no jump, and the shader is told to use it only for Rope.
    void CheckFollowThrough(Material mat)
    {
        var stroke = StrokeFactory.Build("SelfTestFollow", mat, 80, 0.4f, 0.01f, null, new Vector3(0f, 0.2f, 1.5f));
        var pb = stroke.AddComponent<GesturePlayback>();
        float lag = GesturePlayback.FollowLag, swing = GesturePlayback.FollowSwing, settle = GesturePlayback.FollowSettle;
        GesturePlayback.FollowLag = GesturePlayback.FollowSwing = GesturePlayback.FollowSettle = 0f;
        pb.Init(Flick(), StrokeMotionMode.Rope, 1.5f);
        GesturePlayback.FollowLag = lag; GesturePlayback.FollowSwing = swing; GesturePlayback.FollowSettle = settle;
        var plain = new Vector3[50];
        for (int k = 0; k < 50; k++) plain[k] = pb.MotionAt(StrokeMotionMode.Rope, 1f, k / 50f);

        // The bake with every dial at 0 is the Rope formula.
        pb.Parameters(StrokeMotionMode.Rope, out float density, out float power, out int envelope, out float amplitude, out bool rigid);
        var zero = FollowThrough.Bake(pb.Offsets, amplitude, pb.PingPong, 1.5f, GesturePlayback.RopeDelay, envelope, 0f, 0f, 0f,
                                      out int zeroFrames, out float zeroLoop);
        float worst = 0f;
        for (int k = 0; k < zeroFrames; k++)
            for (int i = 0; i < FollowThrough.Points; i++)
            {
                Vector3 rope = GesturePlaybackCPU.Displacement(pb.Offsets, i / (FollowThrough.Points - 1f), k / (float)zeroFrames,
                                                               density, power, envelope, amplitude, pb.PingPong);
                worst = Mathf.Max(worst, (zero[k * FollowThrough.Points + i] - rope).magnitude);
            }
        Check(worst < 0.001f, "follow-through with all dials at 0 is plain Rope (" + (worst * 1000f).ToString("0.000") + " mm)");

        pb.SetFollow(0.15f, 0.7f, 0.5f);
        Check(pb.HasFollow && Mathf.Approximately(Mat(stroke, "_FollowMode"), 1f), "Lag, Swing and Settle switch the shader to follow-through");
        Check(Mathf.Abs(pb.Speed - 1f / 2f) < 0.001f, "Settle makes the loop longer (" + (1f / pb.Speed).ToString("0.00") + " s)");
        float low = 0f, high = 0f, anchor = 0f;
        for (int k = 0; k < 400; k++)
        {
            Vector3 tip = pb.MotionAt(StrokeMotionMode.Rope, 1f, k / 400f);
            low = Mathf.Min(low, tip.y);
            high = Mathf.Max(high, tip.y);
            anchor = Mathf.Max(anchor, pb.MotionAt(StrokeMotionMode.Rope, 0f, k / 400f).magnitude);
        }
        Check(high > 0.13f && low < -0.01f, "Swing keeps the flick's height and swings past rest (up " + (high * 100f).ToString("0.0") + " cm, down " + (-low * 100f).ToString("0.0") + " cm)");
        Check(anchor < 0.001f, "the still end stays still with follow-through (" + (anchor * 1000f).ToString("0.00") + " mm)");
        float seam = (pb.MotionAt(StrokeMotionMode.Rope, 1f, 0f) - pb.MotionAt(StrokeMotionMode.Rope, 1f, 0.9999f)).magnitude;
        Check(seam < 0.002f, "no jump where the follow-through loop repeats (" + (seam * 1000f).ToString("0.00") + " mm)");
        int outside = VerticesOutsideBounds(stroke, pb);
        Check(outside == 0, "the swinging stroke stays inside its bounds (" + outside + " samples outside)");

        pb.SetFollow(0.15f, 0.7f, 0.5f, 1f);
        float most = 0f, least = 1f;
        for (int k = 0; k < 400; k++)
        {
            float e = pb.StretchAt(StrokeMotionMode.Rope, 1f, k / 400f);
            most = Mathf.Max(most, e);
            least = Mathf.Min(least, e);
        }
        Check(most > 0.2f && most <= 0.2501f && least < 0.01f, "Stretch lengthens fast parts up to 25 percent and none when still (" + (most * 100f).ToString("0") + " percent)");
        // Length of the drawn centerline at its most stretched moment, with and without Stretch, and no point overtaking
        // the next one (the shape keeps its order).
        float fastest = 0f, fastPhase = 0f;
        for (int k = 0; k < 400; k++) { float e = pb.StretchAt(StrokeMotionMode.Rope, 0.8f, k / 400f); if (e > fastest) { fastest = e; fastPhase = k / 400f; } }
        System.Func<float> drawnLength = () =>
        {
            float total = 0f;
            Vector3 previous = pb.CenterlineAt(0f) + pb.MotionAt(StrokeMotionMode.Rope, 0f, fastPhase);
            for (int j = 1; j <= 200; j++)
            {
                Vector3 p = pb.CenterlineAt(j / 200f) + pb.MotionAt(StrokeMotionMode.Rope, j / 200f, fastPhase);
                total += (p - previous).magnitude;
                previous = p;
            }
            return total;
        };
        float stretchedLength = drawnLength();
        pb.SetFollow(0.15f, 0.7f, 0.5f, 0f);
        float plainLength = drawnLength();
        pb.SetFollow(0.15f, 0.7f, 0.5f, 1f);
        Check(stretchedLength > plainLength * 1.03f, "Stretch makes the moving stroke longer (" + (plainLength * 100f).ToString("0.0") + " to " + (stretchedLength * 100f).ToString("0.0") + " cm)");
        int outsideStretched = VerticesOutsideBounds(stroke, pb);
        Check(outsideStretched == 0, "the stretched stroke stays inside its bounds (" + outsideStretched + " samples outside)");

        pb.SetMode(StrokeMotionMode.Pulse);
        bool offForPulse = Mathf.Approximately(Mat(stroke, "_FollowMode"), 0f);
        pb.SetMode(StrokeMotionMode.Rope);
        Check(offForPulse && Mathf.Approximately(Mat(stroke, "_FollowMode"), 1f), "follow-through is used only for Rope");

        pb.SetFollow(0f, 0f, 0f);
        float back = 0f;
        for (int k = 0; k < 50; k++) back = Mathf.Max(back, (pb.MotionAt(StrokeMotionMode.Rope, 1f, k / 50f) - plain[k]).magnitude);
        Check(!pb.HasFollow && Mathf.Approximately(Mat(stroke, "_FollowMode"), 0f) && back < 1e-5f, "setting the dials back to 0 gives plain Rope again");
        Destroy(stroke);
    }

    // Save a small scene (Rope with Feel dials and amount, Pulse a bit later in its loop, a still two-color stroke),
    // delete it, load it: shapes, colors, movements, dials and places in the loop must come back.
    IEnumerator CheckSaveLoad(Material mat)
    {
        var a = StrokeFactory.Build("SaveRope", mat, 60, 0.3f, 0.01f, null, new Vector3(0f, 3f, 1.5f));
        var b = StrokeFactory.Build("SavePulse", mat, 60, 0.3f, 0.01f, null, new Vector3(0.5f, 3f, 1.5f));
        var c = StrokeFactory.Build("SaveStill", mat, 60, 0.3f, 0.01f, null, new Vector3(-0.5f, 3f, 1.5f));
        c.GetComponentInChildren<MeshRenderer>().material.SetFloat("_Gradient", 1f);
        var pa = a.AddComponent<GesturePlayback>();
        pa.Init(Flick(), StrokeMotionMode.Rope, 1.5f);
        pa.SetAnchor(false);
        pa.SetFollow(0.15f, 0.7f, 0.5f, 0.4f);
        pa.SetAmount(0.75f);
        var pbb = b.AddComponent<GesturePlayback>();
        pbb.Init(SyntheticGestures.Generate(0, 120, 0.2f), StrokeMotionMode.Pulse, 2f);
        pbb.FollowClock(pa.PlaybackPhase, pbb.Speed, 0.3f);
        yield return null;

        var originals = new[] { a, b, c };
        // World positions of each centerline, taken now because the originals are deleted before loading.
        var lines = System.Array.ConvertAll(originals, s => s.GetComponent<StrokeInfo>().centerline.ConvertAll(p => s.transform.TransformPoint(p)));
        Vector3 motionA = pa.MotionAt(StrokeMotionMode.Rope, 0f, 0.37f);   // the start is the free end here
        float phaseA = pa.PlaybackPhase, phaseB = pbb.PlaybackPhase, speedA = pa.Speed, speedB = pbb.Speed, savedAt = Time.time;
        string path = System.IO.Path.Combine(Application.temporaryCachePath, "selftest_scene.json");
        int saved = SceneStore.Save(new System.Collections.Generic.List<GameObject>(originals), null, path);
        Check(saved == 3 && System.IO.File.Exists(path), "a scene saves to a file (" + saved + " strokes)");
        foreach (var s in originals) Destroy(s);
        yield return null;

        var loaded = SceneStore.Load(path, null, mat);
        Check(loaded.Count == 3, "the scene loads back (" + loaded.Count + " strokes)");
        if (loaded.Count == 3)
        {
            float shape = 0f;
            for (int i = 0; i < 3; i++)
            {
                var line = loaded[i].GetComponent<StrokeInfo>().centerline;
                for (int j = 0; j < Mathf.Min(line.Count, lines[i].Count); j++)
                    shape = Mathf.Max(shape, (loaded[i].transform.TransformPoint(line[j]) - lines[i][j]).magnitude);
            }
            Check(shape < 0.0005f, "loaded strokes have the same shape and place (" + (shape * 1000f).ToString("0.00") + " mm)");
            var la = loaded[0].GetComponent<GesturePlayback>();
            var lb = loaded[1].GetComponent<GesturePlayback>();
            Check(la != null && lb != null && loaded[2].GetComponent<GesturePlayback>() == null, "moving strokes move again, the still one stays still");
            if (la != null && lb != null)
            {
                Check(la.Mode == StrokeMotionMode.Rope && Mathf.Abs(la.Lag - 0.15f) < 1e-4f && Mathf.Abs(la.Swing - 0.7f) < 1e-4f
                      && Mathf.Abs(la.Settle - 0.5f) < 1e-4f && Mathf.Abs(la.Stretch - 0.4f) < 1e-4f && Mathf.Abs(la.Amount - 0.75f) < 1e-4f,
                      "style, Feel dials and amount come back");
                Check(!la.AnchorAtStart, "the flipped still end comes back");
                float motion = (la.MotionAt(StrokeMotionMode.Rope, 0f, 0.37f) - motionA).magnitude;
                Check(motion < 0.0005f, "the movement comes back the same (" + (motion * 1000f).ToString("0.00") + " mm)");
                float elapsed = Time.time - savedAt;
                float errA = Mathf.Abs(la.PlaybackPhase - (phaseA + elapsed * speedA));
                float errB = Mathf.Abs(lb.PlaybackPhase - (phaseB + elapsed * speedB));
                Check(errA < 0.02f && errB < 0.02f && lb.Mode == StrokeMotionMode.Pulse,
                      "each stroke continues from where it was in its loop (off by " + Mathf.Max(errA, errB).ToString("0.000") + ")");
            }
            Check(Mathf.Approximately(loaded[2].GetComponentInChildren<MeshRenderer>().material.GetFloat("_Gradient"), 1f), "colors come back");
        }
        foreach (var s in loaded) Destroy(s);
        System.IO.File.Delete(path);
    }

    // The light must travel along the stroke with the movement, and stay off for a steady one.
    void CheckLight(Material mat)
    {
        var stroke = StrokeFactory.Build("SelfTestLight", mat, 60, 0.4f, 0.01f, null, new Vector3(0f, 0.4f, 1.5f));
        var pb = stroke.AddComponent<GesturePlayback>();
        pb.Init(Flick(), StrokeMotionMode.Rope, 1.5f);
        System.Func<float, float> brightestAt = u =>
        {
            float best = 0f, when = 0f;
            for (int k = 0; k < 400; k++)
            {
                float value = pb.LightAt(StrokeMotionMode.Rope, u, k / 400f);
                if (value > best) { best = value; when = k / 400f; }
            }
            return when;
        };
        float later = Mathf.Repeat(brightestAt(0.9f) - brightestAt(0.5f), 1f);
        Check(Mathf.Abs(later - 0.4f * GesturePlayback.RopeDelay) < 0.02f, "the light reaches the far part later (" + later.ToString("0.00") + " of a loop)");
        Check(pb.LightAt(StrokeMotionMode.Rope, 0f, brightestAt(0.5f)) < 0.01f, "the still end does not light up");

        pb.Init(SyntheticGestures.Generate(0, 120, 0.2f), StrokeMotionMode.Rope, 1.5f);
        float most = 0f;
        for (int k = 0; k < 100; k++) most = Mathf.Max(most, pb.LightAt(StrokeMotionMode.Rope, 1f, k / 100f));
        Check(most < 0.1f, "a steady circle keeps the stroke its own color (most " + most.ToString("0.00") + ")");

        bool was = recorder.travellingLight;
        recorder.SetLight(false);
        Check(Shader.GetGlobalFloat("_LivingLight") < 0.5f, "the light can be switched off");
        recorder.SetLight(was);
        Destroy(stroke);
    }

    // Every triangle, end caps included, must face outward, or you can see into the tube.
    void CheckCaps(Material mat)
    {
        var stroke = StrokeFactory.Build("SelfTestCaps", mat, 50, 0.3f, 0.02f, null, new Vector3(0f, 0.6f, 1.5f));
        var mesh = stroke.GetComponentInChildren<MeshFilter>().sharedMesh;
        var v = mesh.vertices;
        var n = mesh.normals;
        var tri = mesh.triangles;
        int caps = v.Length - 2, inward = 0;
        for (int i = 0; i < tri.Length; i += 3)
        {
            Vector3 face = Vector3.Cross(v[tri[i + 1]] - v[tri[i]], v[tri[i + 2]] - v[tri[i]]);
            Vector3 outward = n[tri[i]] + n[tri[i + 1]] + n[tri[i + 2]];
            for (int j = 0; j < 3; j++)
                if (tri[i + j] >= caps) outward = n[tri[i + j]];
            // The side triangles use this sign, and they are the visible ones.
            if (Vector3.Dot(face, outward) > 0f) inward++;
        }
        Check(inward == 0, "the end caps face outward like the sides (" + inward + " triangles face in)");
        Destroy(stroke);
    }

    void CheckBending(Material mat)
    {
        CheckCaps(mat);
        CheckBend(mat, StrokeMotionMode.Rope, 0.24f);
        CheckBend(mat, StrokeMotionMode.Wave, 0.24f);
        CheckRipple(mat);
    }

    // Wave copies the movement: about three quarters as far as the hand went, with a short lag, and differently for
    // different movements. Jump rope keeps both ends still.
    void CheckRipple(Material mat)
    {
        var stroke = StrokeFactory.Build("SelfTestRipple", mat, 100, 0.8f, 0.01f, null, new Vector3(0f, 0.8f, 1.5f));
        var pb = stroke.AddComponent<GesturePlayback>();
        var first = new Vector3[64 * 41];
        float farthest = 0f, difference = 0f, hand = 0f;
        for (int take = 0; take < 2; take++)
        {
            pb.Init(SyntheticGestures.Generate(take, 120, 0.3f), StrokeMotionMode.Wave, 2f);
            for (int k = 0; k < 64; k++)
                for (int i = 0; i <= 40; i++)
                {
                    Vector3 d = pb.MotionAt(StrokeMotionMode.Wave, i / 40f, k / 64f);
                    if (take == 0)
                    {
                        first[k * 41 + i] = d;
                        farthest = Mathf.Max(farthest, d.magnitude);
                        hand = pb.MaxDeviation;
                    }
                    else difference = Mathf.Max(difference, (d - first[k * 41 + i]).magnitude);
                }
        }
        Check(farthest > 0.65f * hand && farthest < 0.8f * hand,
              "Follow moves about three quarters as far as the hand (" + (farthest * 100f).ToString("0") + " of " + (hand * 100f).ToString("0") + " cm)");
        float ends = 0f, middle = 0f;
        for (int k = 0; k < 64; k++)
        {
            ends = Mathf.Max(ends, pb.MotionAt(StrokeMotionMode.Jump, 0f, k / 64f).magnitude,
                             pb.MotionAt(StrokeMotionMode.Jump, 1f, k / 64f).magnitude);
            middle = Mathf.Max(middle, pb.MotionAt(StrokeMotionMode.Jump, 0.5f, k / 64f).magnitude);
        }
        Check(ends < 0.001f && middle > 0.05f, "Jump rope keeps both ends still and swings the middle (" + (middle * 100f).ToString("0") + " cm)");
        Check(difference > 0.05f, "two different movements give different waves (up to " + (difference * 100f).ToString("0.0") + " cm apart)");

        pb.Parameters(StrokeMotionMode.Wave, out float spread, out float power, out int envelope, out float amplitude, out bool rigid);
        float lag = spread / pb.Speed;
        Check(lag >= WaveRipple.MinLagSeconds - 0.001f && lag <= WaveRipple.LagSeconds + 0.001f,
              "the end of a Follow stroke runs only a little behind its start (" + lag.ToString("0.00") + " s)");
        float loop = 1f / pb.Speed;
        Check(Mathf.Abs(loop - (pb.WaveGlides ? 2f + WaveRipple.GlideSeconds : 2f)) < 0.01f,
              "Follow plays at the recorded speed (loop " + loop.ToString("0.00") + " s)");
        Check(Mathf.Approximately(Mat(stroke, "_Variation"), 0f), "every Follow loop is the same");
        Destroy(stroke);
    }

    void CheckBend(Material mat, StrokeMotionMode mode, float movementSize)
    {
        var stroke = StrokeFactory.Build("SelfTestBend", mat, 100, 0.4f, 0.01f, null, new Vector3(0f, 0.8f, 1.5f));
        var pb = stroke.AddComponent<GesturePlayback>();
        pb.Init(SyntheticGestures.Generate(0, 120, movementSize), mode, 1.5f);

        var mesh = stroke.GetComponentInChildren<MeshFilter>().sharedMesh;
        var verts = mesh.vertices;
        var norms = mesh.normals;
        var uvs = mesh.uv;
        var fromCenter = new System.Collections.Generic.List<Vector3>();
        var tangents = new System.Collections.Generic.List<Vector3>();
        mesh.GetUVs(1, fromCenter);
        mesh.GetUVs(2, tangents);
        const int sides = 8;
        int rings = (verts.Length - 2) / sides;
        Check(fromCenter.Count == verts.Length && tangents.Count == verts.Length, "the stroke mesh carries the data the bend needs");

        {
            float worstAngle = 0f, thinnest = 1f;
            for (int k = 0; k < 16; k++)
            {
                var pos = new Vector3[rings * sides];
                var nrm = new Vector3[rings * sides];
                var center = new Vector3[rings];
                for (int i = 0; i < rings * sides; i++)
                {
                    Vector3 a = i < fromCenter.Count ? fromCenter[i] : Vector3.zero;
                    Vector3 t = i < tangents.Count ? tangents[i] : Vector3.zero;
                    pb.DeformVertex(mode, uvs[i].x, k / 16f, verts[i], norms[i], a, t, out pos[i], out nrm[i]);
                    center[i / sides] += pos[i] / sides;
                }
                // Skip the tapered ends, where the radius changes on purpose.
                for (int r = 12; r < rings - 12; r++)
                {
                    Vector3 along = (center[r + 2] - center[r - 2]).normalized;
                    for (int s = 0; s < sides; s++)
                    {
                        int i = r * sides + s;
                        worstAngle = Mathf.Max(worstAngle, Mathf.Abs(90f - Vector3.Angle(nrm[i], along)));
                        Vector3 arm = pos[i] - center[r];
                        thinnest = Mathf.Min(thinnest, (arm - along * Vector3.Dot(arm, along)).magnitude / 0.01f);
                    }
                }
            }
            Check(worstAngle < 10f, mode + ": normals follow the bend (worst " + worstAngle.ToString("0.0") + " deg off)");
            Check(thinnest > 0.95f, mode + ": the bent tube keeps its thickness (thinnest " + (thinnest * 100f).ToString("0") + " percent)");
        }
        Destroy(stroke);
    }

    IEnumerator CheckGlitches(GameObject open, GameObject circle)
    {
        var pb = open.GetComponent<GesturePlayback>();
        var ring = circle.GetComponent<GesturePlayback>();
        if (pb == null || ring == null) { Check(false, "strokes for the glitch checks exist"); yield break; }

        int outside = VerticesOutsideBounds(open, pb);
        Check(outside == 0, "the moving stroke stays inside its bounds (" + outside + " vertex samples outside)");

        float gap = 0f;
        for (int k = 0; k < 40; k++)
            gap = Mathf.Max(gap, (ring.MotionAt(StrokeMotionMode.Wave, 0f, k / 40f) - ring.MotionAt(StrokeMotionMode.Wave, 1f, k / 40f)).magnitude);
        Check(gap < 0.005f, "Follow on a circle meets itself at the join (gap " + gap.ToString("0.000") + " m)");

        var mat = open.GetComponentInChildren<MeshRenderer>().material;
        float phaseBefore = ShaderPhase(mat);
        pb.SetSpeed(pb.Speed * 1.25f);
        float jump = Mathf.Abs(ShaderPhase(mat) - phaseBefore);
        Check(jump < 0.01f, "changing speed does not jump the loop (jumped " + jump.ToString("0.000") + " cycles)");

        var path = SyntheticGestures.Generate(0, 120, 0.2f);
        yield return null;
        int textures = MotionTextures(), materials = StrokeMaterials();
        for (int i = 0; i < 5; i++) pb.Init(path, StrokeMotionMode.Rope, 1f);
        yield return null;
        Check(MotionTextures() == textures, "recording again frees the old textures (" + (MotionTextures() - textures) + " extra after 5 takes)");
        Check(StrokeMaterials() == materials, "recording again makes no extra materials (" + (StrokeMaterials() - materials) + " extra after 5 takes)");

        materials = StrokeMaterials();
        var trail = new RecordingTrail(open, Color.white, 0.003f);
        trail.Destroy();
        yield return null;
        Check(StrokeMaterials() == materials, "the recording trail frees its material (" + (StrokeMaterials() - materials) + " extra)");

        textures = MotionTextures(); materials = StrokeMaterials();
        Destroy(open);
        yield return null;
        yield return null;
        Check(MotionTextures() == textures - 2, "deleting a stroke frees its two textures (" + (textures - MotionTextures()) + " freed)");
        Check(StrokeMaterials() < materials, "deleting a stroke frees its material (" + (materials - StrokeMaterials()) + " freed)");
    }

    IEnumerator Start()
    {
        float oldMax = recorder.recordDuration;
        recorder.recordDuration = 3f;
        GestureRecorder.DebugInput = true;
        GestureRecorder.DebugButtons = 0;
        StartCoroutine(MoveHand());

        var mat = StrokeFactory.ResolveMaterial(material);

        yield return null;
        var guide = AppGuide.Instance;
        Check(guide != null, "the app has its guide");
        if (guide != null)
        {
            guide.ShowWelcome();
            Drawing.RefreshGuide();
            Check(guide.Blocking && Title.Contains("Living Strokes"), "a welcome card shows first and stays until answered");
            CheckShortText("welcome card");
            guide.Close();
            Check(!guide.Blocking && !Title.Contains("Living Strokes"), "closing the card goes to drawing");
        }

        // A new stroke follows through without touching anything. The rest of the test uses plain Rope.
        float lag0 = recorder.feelLag, swing0 = recorder.feelSwing, settle0 = recorder.feelSettle, stretch0 = recorder.feelStretch;
        var fresh = StrokeFactory.Build("SelfTestDefault", mat, 60, 0.3f, 0.01f, null, new Vector3(0f, 2f, 1.5f));
        recorder.StartRecording(fresh);
        yield return HoldTrigger(0.8f);
        yield return WaitStyle("Rope");
        var fp = fresh.GetComponent<GesturePlayback>();
        Check(swing0 > 0f && fp != null && fp.HasFollow && Mathf.Approximately(Mat(fresh, "_FollowMode"), 1f),
              "follow-through is on for a new stroke (lag " + lag0.ToString("0.00") + ", swing " + swing0.ToString("0.0") + ")");
        yield return Press(Trigger);
        yield return new WaitForSeconds(1.2f);
        Destroy(fresh);
        recorder.feelLag = recorder.feelSwing = recorder.feelSettle = recorder.feelStretch = 0f;
        GesturePlayback.FollowLag = GesturePlayback.FollowSwing = GesturePlayback.FollowSettle = GesturePlayback.FollowStretch = 0f;

        // ---- Stroke 1: animate, try every style, change speed, record again, save ----
        var stroke = StrokeFactory.Build("SelfTestStroke", mat, 80, 0.4f, 0.01f, null, new Vector3(0f, 1.4f, 1.5f));
        recorder.StartRecording(stroke);
        yield return WaitTitle("Hold the trigger and move");   // no question first: straight to recording
        Check(recorder.IsRecording, "recorder is busy after a stroke is drawn");
        CheckShortText("record screen");
        var dot = GameObject.Find("StillEndDot");
        var startPoint = stroke.transform.TransformPoint(stroke.GetComponent<StrokeInfo>().centerline[0]);
        Check(dot != null && Vector3.Distance(dot.transform.position, startPoint) < 0.001f, "a dot marks the end Rope keeps still");

        yield return Press(Trigger);                       // a quick tap is not a recording
        yield return new WaitForSeconds(0.3f);
        Check(Title.Contains("Hold the trigger and move") && stroke.GetComponent<GesturePlayback>() == null, "a quick tap records nothing");

        // Recording: the stroke stays still so the user sees only their own hand.
        var mf = stroke.GetComponentInChildren<MeshFilter>();
        StartCoroutine(HoldTrigger(1.0f));
        yield return new WaitForSeconds(0.6f);
        Check(Title.Contains("Recording"), "screen shows Recording while the trigger is held");
        var trailGo = GameObject.Find("RecordingTrail");
        Check(trailGo != null && trailGo.GetComponent<MeshFilter>().sharedMesh.vertexCount > 0, "the controller trail is drawn while recording");
        yield return WaitStyle("Rope", 6f);
        yield return null;                                 // Destroy happens at the end of the frame
        Check(GameObject.Find("RecordingTrail") == null, "the trail is removed after recording");

        CheckShortText("Rope screen");
        Check(GameObject.Find("HandPathLine") != null && GameObject.Find("HandDot") != null, "the style screen shows the hand path and its dot");
        Check(GameObject.Find("StillEndDot") != null, "the dot stays on the Rope style screen");

        var pb = stroke.GetComponent<GesturePlayback>();
        Check(pb != null, "stroke has GesturePlayback");
        if (pb != null)
        {
            Check(pb.Offsets != null && pb.Offsets.Length == recorder.gestureSamples, "gesture resampled to " + recorder.gestureSamples + " samples");
            Check(pb.RecordedDuration > 0.7f && pb.RecordedDuration < 1.6f, "recording length follows how long the trigger was held (" + pb.RecordedDuration.ToString("0.00") + " s)");
            float cycle = (pb.PingPong ? 2f : 1f) * pb.RecordedDuration;
            Check(Mathf.Abs(pb.GestureSpeed - 1f / cycle) < 0.001f, "plays at the real speed (" + (pb.PingPong ? "back and forth" : "loop") + ")");
            Check(pb.EnvelopeFor(StrokeMotionMode.Rope) == 3 && Mathf.Approximately(Mat(stroke, "_EnvelopeMode"), 3f), "Rope keeps the start of the stroke still (envelope 3)");
            float atFree = 0f, atAnchor = 0f;
            for (int k = 0; k < 20; k++)
            {
                atFree = Mathf.Max(atFree, pb.MotionAt(StrokeMotionMode.Rope, 1f, k / 20f).magnitude);
                atAnchor = Mathf.Max(atAnchor, pb.MotionAt(StrokeMotionMode.Rope, 0f, k / 20f).magnitude);
            }
            Check(atFree > 0.02f, "the free end moves like the hand (" + atFree.ToString("0.000") + " m)");
            Check(atAnchor < 0.002f, "the anchored end stays still (" + atAnchor.ToString("0.000") + " m)");
        }

        // Rope options: bounce changes the stroke live and stays for the next strokes.
        yield return Press(A);
        yield return WaitTitle("Rope options");
        Check(GuidePanel.Instance.CurrentBody.Contains("Bounce: Off"), "bounce starts at what the stroke has");
        yield return Press(Right);                         // Soft
        yield return Press(Right);                         // Medium
        if (pb != null)
            Check(pb.HasFollow && Mathf.Abs(pb.Lag - 0.1f) < 0.001f && Mathf.Abs(pb.Swing - 0.6f) < 0.001f,
                  "bounce changes the stroke live (lag " + pb.Lag.ToString("0.00") + ", swing " + pb.Swing.ToString("0.0") + ")");
        CheckShortText("Rope options");
        yield return Press(Grip);                          // back
        yield return WaitStyle("Rope");
        Check(recorder.Bounce == 2, "bounce is kept for the next strokes");
        recorder.feelLag = recorder.feelSwing = recorder.feelSettle = 0f;   // the rest of the test uses plain Rope
        if (pb != null) pb.SetFollow(0f, 0f, 0f);

        yield return ChangeStyle(Right);                   // Rope -> Pulse
        yield return WaitStyle("Turn");
        Check(GameObject.Find("StillEndDot") == null, "no still-end dot for Pulse");
        CheckShortText("Turn screen");
        if (pb != null)
        {
            Check(Mathf.Approximately(Mat(stroke, "_RigidMode"), 1f), "Turn turns the stroke in place (rigid mode on)");
            Check(pb.Rotations != null && pb.Rotations.Length == pb.Offsets.Length, "Turn has one rotation per sample");
            float maxAngle = 0f;
            foreach (var q in pb.Rotations) maxAngle = Mathf.Max(maxAngle, Quaternion.Angle(Quaternion.identity, q));
            Check(maxAngle > 2f && maxAngle <= 90f, "Turn rotations are visible but bounded (max " + maxAngle.ToString("0.0") + " deg)");
            Vector3 movedCenter = pb.MotionAt(StrokeMotionMode.Pulse, 0.5f, 0.3f);
            Check(movedCenter.magnitude < 0.2f, "Turn keeps the stroke in place (middle moved " + movedCenter.magnitude.ToString("0.000") + " m)");
        }

        yield return ChangeStyle(Right);                   // Pulse -> Wave
        yield return WaitStyle("Follow");
        if (pb != null) Check(Mat(stroke, "_WaveDensity") > 0.01f && Mathf.Approximately(Mat(stroke, "_RigidMode"), 0f), "Follow ripples along the stroke");

        yield return ChangeStyle(Left);                    // Wave -> Pulse (stick left goes back)
        yield return WaitStyle("Turn");

        float before = pb != null ? pb.Speed : 0f;
        yield return Press(Up);                            // faster
        yield return new WaitForSeconds(0.3f);
        if (pb != null) Check(pb.Speed > before * 1.2f, "stick up makes it faster");

        yield return Press(Grip);                          // record again
        yield return WaitTitle("Hold the trigger and move");
        if (pb != null)
        {
            Check(pb.Paused, "recording again stops the old movement");
            Check(Mathf.Approximately(Mat(stroke, "_RigidMode"), 0f) && Mathf.Approximately(Mat(stroke, "_Amplitude"), 0f), "stroke is still while recording again");
        }
        yield return HoldTrigger(0.8f);
        yield return WaitStyle("Turn");            // keeps the chosen style
        if (pb != null) Check(!pb.Paused && Mathf.Approximately(Mat(stroke, "_RigidMode"), 1f), "new movement plays after recording again");

        yield return Press(Trigger);                       // save
        yield return new WaitForSeconds(1.2f);
        Check(!recorder.IsRecording, "recorder is free again after saving");
        Check(GameObject.Find("StillEndDot") == null, "the dot is removed after saving");
        Check(GameObject.Find("HandPathLine") == null && GameObject.Find("HandDot") == null, "the hand path is removed after saving");
        Check(stroke != null && stroke.GetComponent<GesturePlayback>() != null, "saved stroke keeps its animation");

        // ---- Stroke 2: keep it still ----
        var stroke2 = StrokeFactory.Build("SelfTestStroke2", mat, 60, 0.3f, 0.01f, null, new Vector3(0f, 1.2f, 1.5f));
        recorder.StartRecording(stroke2);
        yield return WaitTitle("Hold the trigger and move");
        yield return Press(Grip);
        yield return new WaitForSeconds(1f);
        Check(stroke2 != null && stroke2.GetComponent<GesturePlayback>() == null, "grip keeps the stroke as a still drawing");
        Check(!recorder.IsRecording, "recorder free after keeping still");

        // ---- Stroke 3: delete it ----
        var stroke3 = StrokeFactory.Build("SelfTestStroke3", mat, 60, 0.3f, 0.01f, null, new Vector3(0f, 1.0f, 1.5f));
        recorder.StartRecording(stroke3);
        yield return WaitTitle("Hold the trigger and move");
        yield return Press(B);
        yield return new WaitForSeconds(1f);
        Check(stroke3 == null, "B deletes the stroke");

        // ---- Stroke 5: a straight sweep plays back and forth instead of being removed ----
        sweep = true;
        var stroke5 = StrokeFactory.Build("SelfTestSweep", mat, 60, 0.3f, 0.01f, null, new Vector3(-0.5f, 1.4f, 1.5f));
        recorder.StartRecording(stroke5);
        yield return WaitTitle("Hold the trigger and move");
        sweepStart = handTime + 0.4f;                      // the sweep starts when the trigger goes down
        yield return HoldTrigger(1.2f);
        yield return WaitStyle("");
        var spb = stroke5.GetComponent<GesturePlayback>();
        if (spb != null)
        {
            Check(spb.PingPong, "a straight sweep plays back and forth");
            Check(Mathf.Abs(spb.GestureSpeed - 1f / (2f * spb.RecordedDuration)) < 0.001f, "back and forth keeps the real speed (one cycle = there and back)");
            Check(Mathf.Approximately(stroke5.GetComponentInChildren<MeshRenderer>().material.GetFloat("_PingPong"), 1f), "shader gets the back and forth flag");
        }
        yield return Press(Trigger);
        yield return new WaitForSeconds(1.2f);
        sweep = false;

        // ---- Stroke 4: a closed circle with Rope keeps its join still ----
        var circle = StrokeFactory.BuildCircle("SelfTestCircle", mat, 80, 0.15f, 0.01f, null, new Vector3(0.5f, 1.4f, 1.5f));
        recorder.StartRecording(circle);
        yield return WaitTitle("Hold the trigger and move");
        yield return HoldTrigger(0.8f);
        yield return WaitStyle("");
        var cpb = circle.GetComponent<GesturePlayback>();
        if (cpb != null)
        {
            Check(cpb.IsClosed, "circle is detected as a closed shape");
            Check(cpb.EnvelopeFor(StrokeMotionMode.Rope) == 5, "Rope on a circle keeps the join still");
        }
        yield return Press(Trigger);
        yield return new WaitForSeconds(1.2f);

        // The style chosen last stays for new strokes; go back to Rope for the group and edit checks.
        yield return CheckSameAsLast(mat);
        var back = StrokeFactory.Build("SelfTestBackToRope", mat, 60, 0.3f, 0.01f, null, new Vector3(0f, 2.2f, 1.5f));
        recorder.StartRecording(back);
        yield return HoldTrigger(0.8f);
        yield return WaitStyle("");
        for (int i = 0; i < 4 && Style != "Rope"; i++) yield return ChangeStyle(Left);
        yield return Press(Trigger);
        yield return new WaitForSeconds(1.2f);
        Destroy(back);
        yield return CheckPickingMovingStroke(mat);
        yield return CheckGroup(mat);
        yield return CheckEditAndUndo(mat);
        yield return CheckExport(mat);
        CheckLight(mat);
        CheckFollowThrough(mat);
        yield return CheckSaveLoad(mat);
        yield return CheckDeleteAndRecover(mat);
        yield return CheckMoveAndCopy(mat);
        yield return CheckTutorial(mat);
        CheckBending(mat);
        yield return CheckGlitches(stroke, circle);

        recorder.recordDuration = oldMax;
        recorder.feelLag = lag0; recorder.feelSwing = swing0; recorder.feelSettle = settle0; recorder.feelStretch = stretch0;
        GestureRecorder.DebugInput = false;
        finished = true;
        Debug.Log("[SelfTest] " + (failures == 0 ? "PASS" : "FAIL (" + failures + " checks)"));
    }
}
