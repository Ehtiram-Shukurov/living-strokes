using UnityEngine;

// Shows where a stroke's movement comes from: a dot that retraces the recorded hand path in step with the stroke.
// The thin line under it is built by the caller; this keeps the dot moving and removes both together.
public class HandPathGhost : MonoBehaviour
{
    GesturePlayback source;
    System.Action cleanUp;
    Transform dot;
    Material dotMat;

    public static HandPathGhost Create(GesturePlayback source, System.Action removeLine)
    {
        var go = new GameObject("HandPathGhost");
        var ghost = go.AddComponent<HandPathGhost>();
        ghost.source = source;
        ghost.cleanUp = removeLine;

        var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        sphere.name = "HandDot";
        var col = sphere.GetComponent<Collider>();
        if (col != null) Destroy(col);
        ghost.dotMat = new Material(Shader.Find("Sprites/Default"));
        ghost.dotMat.color = new Color(0.17f, 0.77f, 0.71f);     // teal, so it is not taken for Rope's white dot
        sphere.GetComponent<MeshRenderer>().sharedMaterial = ghost.dotMat;
        sphere.transform.localScale = Vector3.one * 0.018f;
        sphere.transform.SetParent(go.transform, false);
        ghost.dot = sphere.transform;
        ghost.Move();
        return ghost;
    }

    public bool Shows(GesturePlayback playback) { return source == playback; }

    void Update() { Move(); }

    void Move()
    {
        if (source != null && source.TryHandPoint(source.PlaybackPhase, out Vector3 p)) dot.position = p;
    }

    void OnDestroy()
    {
        if (cleanUp != null) cleanUp();
        if (dotMat != null) Destroy(dotMat);
    }
}
