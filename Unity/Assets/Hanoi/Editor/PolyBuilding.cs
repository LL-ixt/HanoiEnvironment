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
}
