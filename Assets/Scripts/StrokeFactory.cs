using UnityEngine;

// Builds a stroke the same way VRDrawing does (round tapered tube, StrokeInfo attached), along a generated path.
// Used by the benchmark and the desktop preview.
public static class StrokeFactory
{
    // A gently curved open stroke along x, centered at localPosition.
    public static GameObject Build(string name, Material material, int points, float length, float halfWidth, Transform parent, Vector3 localPosition)
    {
        var path = new Vector3[Mathf.Max(points, 2)];
        for (int k = 0; k < path.Length; k++)
        {
            float s = (float)k / (path.Length - 1);
            path[k] = new Vector3((s - 0.5f) * length, 0.04f * length * Mathf.Sin(s * Mathf.PI), 0.05f * length * Mathf.Sin(s * Mathf.PI * 2f));
        }
        return BuildFromPath(name, material, path, halfWidth, parent, localPosition);
    }

    // A closed circle of the given radius lying in the plane facing the viewer (x-y), centered at localPosition.
    public static GameObject BuildCircle(string name, Material material, int points, float radius, float halfWidth, Transform parent, Vector3 localPosition)
    {
        var path = new Vector3[Mathf.Max(points, 8)];
        for (int k = 0; k < path.Length; k++)
        {
            float a = (float)k / (path.Length - 1) * Mathf.PI * 2f;
            path[k] = new Vector3(Mathf.Cos(a) * radius, Mathf.Sin(a) * radius, 0f);
        }
        return BuildFromPath(name, material, path, halfWidth, parent, localPosition);
    }

    public static GameObject BuildFromPath(string name, Material material, Vector3[] path, float halfWidth, Transform parent, Vector3 localPosition)
    {
        var root = new GameObject(name);
        root.transform.SetParent(parent, false);
        root.transform.localPosition = localPosition;

        var builder = new StrokeMeshBuilder { smoothing = 0f, minSpacing = 0f };
        foreach (var p in path) builder.AddExact(p, Vector3.up, halfWidth);

        var body = new GameObject("Body", typeof(MeshFilter), typeof(MeshRenderer));
        body.transform.SetParent(root.transform, false);
        var mesh = new Mesh();
        mesh.name = name + " mesh";
        builder.Build(mesh, StrokeInfo.IsLoop(builder.Points, builder.Length));
        body.GetComponent<MeshFilter>().sharedMesh = mesh;
        body.GetComponent<MeshRenderer>().sharedMaterial = material;

        var info = root.AddComponent<StrokeInfo>();
        info.centerline = new System.Collections.Generic.List<Vector3>(builder.Points);
        info.length = builder.Length;
        info.closed = StrokeInfo.IsLoop(info.centerline, info.length);
        info.widths = new System.Collections.Generic.List<float>(builder.Widths);
        info.ups = new System.Collections.Generic.List<Vector3>(builder.Ups);
        return root;
    }

    // A material for strokes: the one assigned in the inspector, or a new one from the shader.
    public static Material ResolveMaterial(Material assigned)
    {
        if (assigned != null) return assigned;
        var shader = Shader.Find("Custom/LivingStroke_GPU");
        if (shader == null)
        {
            Debug.LogError("StrokeFactory: shader Custom/LivingStroke_GPU not found. Assign PaintMaterial in the inspector.");
            return null;
        }
        var mat = new Material(shader);
        mat.SetColor("_BaseColor", new Color(1f, 0.5f, 0f, 1f));
        mat.SetFloat("_Lighting", 1f);
        return mat;
    }
}
