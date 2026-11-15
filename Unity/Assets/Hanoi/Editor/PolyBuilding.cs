using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Big building extruded from its real OSM outline (city.json "footprint", courtyards included) instead of
/// a tower prefab stretched to the bounding rectangle. One wall quad per edge with the same FacadeUV as
/// hanoi_tower.grid_walls, so Hanoi/Building draws the windows and ChunkBuilder can bake it into the HLOD.
/// CityPlacer uses it for the areas whose city.json has "poly_buildings" (Map/scenarios); menu
/// Hanoi/City/Polygon Building Test takes pictures of one building.
/// </summary>
public static class PolyBuilding
{
    [Serializable]
    public class Data
    {
        public string id, name;
        public float levels, area, cx, cy, length, width, fill;
        public float[] axis, footprint, roof;
        public int[] footprint_n;
    }

    [Serializable] class CityJ { public Data[] buildings; }
    [Serializable] class TestJ { public string id; public float[] osm; public int[] osm_n; }

    const float FloorH = 3.0f, FootDepth = 1.5f, ParapetH = 1.0f, MinGridEdge = 1.5f;
    const string KitMaterial = "Assets/Hanoi/Materials/M_HanoiKit.mat";
    // UV0 only selects the trim region (hanoi_trim.REGIONS: GRID_PUNCHED, CONCRETE), the colour comes from the vertex
    static readonly Vector2 UvPunched = new Vector2(7.625f / 8f, 0.5f / 8f), UvConcrete = new Vector2(5.5f / 8f, 0.5f / 8f);
    static readonly Color32 WallCol = new Color32(219, 217, 207, 0), FootCol = new Color32(140, 140, 135, 0);

    class MeshOut
    {
        public readonly List<Vector3> v = new List<Vector3>(), n = new List<Vector3>();
        public readonly List<Vector2> uv = new List<Vector2>(), fac = new List<Vector2>();
        public readonly List<Color32> c = new List<Color32>();
        public readonly List<int> t = new List<int>();

        /// Wall above edge a -> b, seen from the side of `nrm`. grid: FacadeUV = metres from the quad centre.
        public void Wall(Vector2 a, Vector2 b, float y0, float y1, Vector3 nrm, Vector2 uv0, Color32 col, bool grid)
        {
            int s = v.Count;
            v.Add(new Vector3(a.x, y0, a.y)); v.Add(new Vector3(b.x, y0, b.y));
            v.Add(new Vector3(b.x, y1, b.y)); v.Add(new Vector3(a.x, y1, a.y));
            float hl = grid ? Vector2.Distance(a, b) / 2f : 0f, hh = grid ? (y1 - y0) / 2f : 0f;
            fac.Add(new Vector2(-hl, -hh)); fac.Add(new Vector2(hl, -hh)); fac.Add(new Vector2(hl, hh)); fac.Add(new Vector2(-hl, hh));
            for (int i = 0; i < 4; i++) { n.Add(nrm); uv.Add(uv0); c.Add(col); }
            t.AddRange(new[] { s, s + 3, s + 2, s, s + 2, s + 1 });
        }

        public void Tri(Vector3 p0, Vector3 p1, Vector3 p2, Vector2 uv0, Color32 col)
        {
            if (Vector3.Cross(p1 - p0, p2 - p0).y < 0) (p1, p2) = (p2, p1);        // face up
            int s = v.Count;
            v.Add(p0); v.Add(p1); v.Add(p2);
            for (int i = 0; i < 3; i++) { n.Add(Vector3.up); uv.Add(uv0); fac.Add(Vector2.zero); c.Add(col); }
            t.AddRange(new[] { s, s + 1, s + 2 });
        }
    }

    public static float TotalHeight(float levels) => levels * FloorH + ParapetH;

    /// Mesh around (cx, 0, cy): rings are CCW outside, CW around courtyards, so the right of an edge faces out.
    public static Mesh BuildMesh(Data b, float levels)
    {
        var m = new MeshOut();
        float h = levels * FloorH;
        Vector2 Local(int i) => new Vector2(b.footprint[i * 2] - b.cx, b.footprint[i * 2 + 1] - b.cy);
        int start = 0;
        foreach (int count in b.footprint_n)
        {
            for (int i = 0; i < count; i++)
            {
                Vector2 p = Local(start + i), q = Local(start + (i + 1) % count);
                float len = Vector2.Distance(p, q);
                if (len < 1e-3f) continue;
                var d = (q - p) / len;
                var nrm = new Vector3(d.y, 0f, -d.x);
                m.Wall(p, q, -FootDepth, 0f, nrm, UvConcrete, FootCol, false);
                bool grid = len >= MinGridEdge;      // too short for a bay: solid
                m.Wall(p, q, 0f, h, nrm, grid ? UvPunched : UvConcrete, WallCol, grid);
                m.Wall(p, q, h, h + ParapetH, nrm, UvConcrete, WallCol, false);
                m.Wall(q, p, h, h + ParapetH, -nrm, UvConcrete, WallCol, false);     // inner side of the parapet
            }
            start += count;
        }
        for (int i = 0; i + 5 < b.roof.Length; i += 6)
        {
            Vector3 P(int k) => new Vector3(b.roof[i + k * 2] - b.cx, h, b.roof[i + k * 2 + 1] - b.cy);
            m.Tri(P(0), P(1), P(2), UvConcrete, FootCol);
        }
        var mesh = new Mesh { name = "Poly_" + b.id };
        mesh.SetVertices(m.v); mesh.SetNormals(m.n); mesh.SetUVs(0, m.uv); mesh.SetUVs(1, m.fac); mesh.SetColors(m.c);
        mesh.SetTriangles(m.t, 0);
        mesh.RecalculateBounds();
        mesh.RecalculateTangents();
        return mesh;
    }

    /// Building object with a one-level LODGroup: ChunkBuilder merges the last LOD of every building into the HLOD.
    public static GameObject Spawn(Data b, float levels, Vector3 pos)
    {
        var go = new GameObject($"Poly_{b.id}");
        go.transform.position = pos;
        go.AddComponent<MeshFilter>().sharedMesh = BuildMesh(b, levels);
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(KitMaterial);
        var lg = go.AddComponent<LODGroup>();
        lg.SetLODs(new[] { new LOD(0.01f, new Renderer[] { mr }) });
        return go;
    }

    /// A building for a chunk scene: its mesh is saved as an asset so that the scene can reference it.
    public static GameObject Place(Data b, float levels, Vector3 pos, Transform parent, string meshDir)
    {
        Directory.CreateDirectory(Path.Combine(HanoiSetup.ProjectDir, meshDir));
        var go = Spawn(b, levels, pos);
        string path = $"{meshDir}/Poly_{b.id}.asset";
        AssetDatabase.DeleteAsset(path);
        AssetDatabase.CreateAsset(go.GetComponent<MeshFilter>().sharedMesh, path);
        go.transform.SetParent(parent, true);
        return go;
    }

    // ------------------------------------------------------------------ trial pictures
    const string TestJson = "../Map/out_polytest/city.json", TestPick = "../Map/out_polytest/poly_test.json";

    [MenuItem("Hanoi/City/Polygon Building Test")]
    public static void TestMenu() => Capture(Path.Combine(HanoiSetup.ProjectDir, TestJson), Path.Combine(HanoiSetup.ProjectDir, TestPick));

    /// Pictures of one building in a temporary additive scene, 20 km away from whatever is open, so the
    /// user's scenes stay as they are. Top view: red = raw OSM outline, yellow = the old rectangle.
    public static string Capture(string cityJson, string pickJson)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogError("[Poly] leave Play mode first"); return null; }
        string txt = Regex.Replace(File.ReadAllText(cityJson), "\"levels\":\\s*null", "\"levels\": -1");
        var pick = JsonUtility.FromJson<TestJ>(File.ReadAllText(pickJson));
        var b = JsonUtility.FromJson<CityJ>(txt).buildings.First(x => x.id == pick.id);
        // same guess as CityPlacer.Levels for buildings without a level count
        float levels = b.levels > 0 ? b.levels : b.area > 2500 ? 7 : b.area > 900 ? 5 : 4;

        var active = SceneManager.GetActiveScene();
        var temp = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
        SceneManager.SetActiveScene(active);                 // keep the sky / ambient of the open scene
        bool asyncWas = EditorSettings.asyncShaderCompilation;
        EditorSettings.asyncShaderCompilation = false;
        var made = new List<UnityEngine.Object>();
        T Own<T>(T o) where T : UnityEngine.Object { made.Add(o); return o; }
        GameObject Put(GameObject g) { SceneManager.MoveGameObjectToScene(g, temp); return g; }
        try
        {
            var off = new Vector3(20000f, 0f, 0f);
            var centre = new Vector3(b.cx, 0f, b.cy) + off;
            var building = Put(Spawn(b, levels, centre + Vector3.up * 0.2f));
            Own(building.GetComponent<MeshFilter>().sharedMesh);

            var ground = Put(GameObject.CreatePrimitive(PrimitiveType.Plane));
            ground.transform.position = centre;
            ground.transform.localScale = Vector3.one * Mathf.Max(b.length, b.width) * 0.6f;
            var groundMat = Own(new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = new Color(0.07f, 0.16f, 0.09f) });      // dark: the roof must stand out in the top view
            ground.GetComponent<MeshRenderer>().sharedMaterial = groundMat;

            // directional light only if the open scenes have none (no double sun)
            if (!UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None).Any(l => l.type == LightType.Directional && l.isActiveAndEnabled))
            {
                var sun = Put(new GameObject("Sun")).AddComponent<Light>();
                sun.type = LightType.Directional; sun.shadows = LightShadows.Soft; sun.intensity = 1.5f;
                sun.transform.rotation = Quaternion.Euler(50f, 200f, 0f);
            }

            float top = 0.2f + TotalHeight(levels);
            var overlay = Put(new GameObject("Overlay"));
            Material Line(Color c) => Own(new Material(Shader.Find("Universal Render Pipeline/Unlit")) { color = c });
            AddRings(overlay.transform, "OSM", pick.osm, pick.osm_n, off, top + 0.5f, 0.35f, Line(new Color(0.95f, 0.1f, 0.1f)), made);
            var u = new Vector2(b.axis[0], b.axis[1]); var w = new Vector2(-u.y, u.x);
            var c2 = new Vector2(b.cx, b.cy);
            Vector2 C(float s, float t) => c2 + u * (s * b.length / 2f) + w * (t * b.width / 2f);
            var rect = new[] { C(-1, -1), C(1, -1), C(1, 1), C(-1, 1) };
            AddRings(overlay.transform, "Rect", rect.SelectMany(p => new[] { p.x, p.y }).ToArray(), new[] { 4 }, off, 0.3f, 0.35f, Line(new Color(1f, 0.85f, 0.1f)), made);

            var camGo = Put(new GameObject("Cam"));
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.5f; cam.farClipPlane = 3000f; cam.fieldOfView = 45f;
            string tag = "poly_" + b.id;
            float half = Mathf.Max(b.length, b.width) / 2f;
            // the rectangle is rotated: frame it by its extents on the map, the picture is 16:9
            float halfX = rect.Max(p => Mathf.Abs(p.x - b.cx)), halfZ = rect.Max(p => Mathf.Abs(p.y - b.cy));

            cam.orthographic = true;
            cam.orthographicSize = Mathf.Max(halfZ, halfX * 9f / 16f) * 1.08f;
            HanoiSetup.Shot(cam, tag + "_top", centre + Vector3.up * 400f, centre);

            overlay.SetActive(false);
            cam.orthographic = false;
            float dist = half * 1.5f + 8f;
            var look = centre + Vector3.up * top * 0.35f;
            HanoiSetup.Shot(cam, tag + "_sw", centre + new Vector3(-dist, dist * 0.55f, -dist), look);
            HanoiSetup.Shot(cam, tag + "_ne", centre + new Vector3(dist, dist * 0.55f, dist), look);

            var mesh = building.GetComponent<MeshFilter>().sharedMesh;
            string msg = $"[Poly] {b.id} '{b.name}': {b.footprint_n.Length} ring(s), {b.footprint_n.Sum()} points, {levels} floors, " +
                         $"{mesh.triangles.Length / 3} tris, fill {b.fill:F2}; shots {tag}_top/_sw/_ne";
            Debug.Log(msg);
            return msg;
        }
        finally
        {
            EditorSceneManager.CloseScene(temp, true);
            foreach (var o in made) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            EditorSettings.asyncShaderCompilation = asyncWas;
        }
    }

    /// Flat ribbons along closed rings (flat map coordinates), to compare outlines in the top view.
    static void AddRings(Transform parent, string name, float[] xy, int[] counts, Vector3 off, float y, float halfW, Material mat, List<UnityEngine.Object> made)
    {
        var v = new List<Vector3>(); var t = new List<int>();
        int start = 0;
        foreach (int count in counts)
        {
            for (int i = 0; i < count; i++)
            {
                int j = start + i, k = start + (i + 1) % count;
                var a = new Vector3(xy[j * 2], y, xy[j * 2 + 1]) + off;
                var b = new Vector3(xy[k * 2], y, xy[k * 2 + 1]) + off;
                var d = (b - a).normalized;
                var n = new Vector3(-d.z, 0f, d.x) * halfW;
                a -= d * halfW; b += d * halfW;           // closes the corners
                int s = v.Count;
                v.Add(a - n); v.Add(a + n); v.Add(b + n); v.Add(b - n);
                t.AddRange(new[] { s, s + 1, s + 2, s, s + 2, s + 3 });
            }
            start += count;
        }
        var mesh = new Mesh { name = name };
        mesh.SetVertices(v); mesh.SetTriangles(t, 0); mesh.RecalculateNormals(); mesh.RecalculateBounds();
        made.Add(mesh);
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }
}
