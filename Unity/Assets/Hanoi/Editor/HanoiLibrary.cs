using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// M1: import the Blender variant library (Export/Library/library.json + FBX) as prefabs with
/// LODGroups, and build a gallery scene to review it.
/// Menu "Hanoi/Dev/Library/..." (import: Hanoi/Dev/Import/Library) or batch: -executeMethod HanoiLibrary.RunBatch
/// </summary>
public static class HanoiLibrary
{
    const string LibRoot = "Assets/Hanoi/Library";
    const string ModelsDir = LibRoot + "/Models";
    const string PrefabDir = LibRoot + "/Prefabs";
    const string GalleryScene = LibRoot + "/LibraryGallery.unity";

    static string ExportLibDir => Path.GetFullPath(Path.Combine(HanoiSetup.ProjectDir, "../Export/Library"));

    // towers are huge but cheap: swap massing LODs late, cull only very far away
    static readonly float[] TowerLodHeights = { 0.05f, 0.002f };

    [Serializable] class Manifest { public int version; public Variant[] variants; }
    [Serializable] public class Variant
    {
        public string id, type, archetype, file;
        public int floors, lods;
        public float frontage, depth, height;
        // tube houses (library.json v2)
        public string exposed, top, roof_color, ground;
        public float[] depth_scale;
    }

    static Manifest LoadManifest() =>
        JsonUtility.FromJson<Manifest>(File.ReadAllText(Path.Combine(ExportLibDir, "library.json")));

    [MenuItem("Hanoi/Dev/Import/Library (nhà)")]
    public static void ImportLibrary()
    {
        var manifest = LoadManifest();
        foreach (var d in new[] { ModelsDir, PrefabDir })
            Directory.CreateDirectory(Path.Combine(HanoiSetup.ProjectDir, d));

        // mirror the exported FBX set (stale variants are removed)
        var wanted = manifest.variants.Select(v => v.id + ".fbx").ToHashSet();
        foreach (var f in Directory.GetFiles(Path.Combine(HanoiSetup.ProjectDir, ModelsDir), "*.fbx"))
            if (!wanted.Contains(Path.GetFileName(f)))
                AssetDatabase.DeleteAsset($"{ModelsDir}/{Path.GetFileName(f)}");
        var wantedPrefabs = manifest.variants.Select(v => v.id + ".prefab").ToHashSet();
        foreach (var f in Directory.GetFiles(Path.Combine(HanoiSetup.ProjectDir, PrefabDir), "*.prefab"))
            if (!wantedPrefabs.Contains(Path.GetFileName(f)))
                AssetDatabase.DeleteAsset($"{PrefabDir}/{Path.GetFileName(f)}");
        foreach (var v in manifest.variants)
            File.Copy(Path.Combine(ExportLibDir, v.file), Path.Combine(HanoiSetup.ProjectDir, ModelsDir, v.id + ".fbx"), true);
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

        var kit = HanoiSetup.MaterialAsset("M_HanoiKit", "Hanoi/Building");
        var glass = HanoiSetup.MaterialAsset("M_HanoiGlass", "Hanoi/Window");
        HanoiSetup.ConfigureKitTexture(kit);

        AssetDatabase.StartAssetEditing();
        try
        {
            foreach (var v in manifest.variants)
                HanoiSetup.ConfigureModel($"{ModelsDir}/{v.id}.fbx", kit, glass);
        }
        finally { AssetDatabase.StopAssetEditing(); }

        int made = 0;
        foreach (var v in manifest.variants)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>($"{ModelsDir}/{v.id}.fbx");
            if (model == null) { Debug.LogError($"[Hanoi] missing model {v.id}"); continue; }
            var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
            var lg = HanoiSetup.SetupLods(go, v.type == "tower" ? TowerLodHeights : HanoiSetup.TubeLodHeights);
            var info = go.GetComponent<BuildingVariant>();
            if (info == null) info = go.AddComponent<BuildingVariant>();
            info.variantId = v.id; info.type = v.type; info.archetype = v.archetype;
            info.floors = v.floors; info.frontage = v.frontage; info.depth = v.depth; info.height = v.height;
            info.exposed = v.exposed ?? ""; info.top = v.top ?? ""; info.roofColor = v.roof_color ?? "";
            info.ground = v.ground ?? "";
            info.depthScale = v.depth_scale != null && v.depth_scale.Length == 2
                ? new Vector2(v.depth_scale[0], v.depth_scale[1]) : Vector2.one;
            int lodCount = lg.lodCount;
            PrefabUtility.SaveAsPrefabAsset(go, $"{PrefabDir}/{v.id}.prefab");
            UnityEngine.Object.DestroyImmediate(go);
            if (lodCount != v.lods)
                Debug.LogWarning($"[Hanoi] {v.id}: LODGroup has {lodCount} levels, manifest says {v.lods}");
            made++;
        }
        AssetDatabase.SaveAssets();
        Debug.Log($"[Hanoi] library: {made}/{manifest.variants.Length} prefabs in {PrefabDir}");
    }

    public static GameObject LoadPrefab(string id) => AssetDatabase.LoadAssetAtPath<GameObject>($"{PrefabDir}/{id}.prefab");

    // ------------------------------------------------------------------ gallery
    [MenuItem("Hanoi/Dev/Library/Build Gallery Scene")]
    public static void BuildGallery()
    {
        var manifest = LoadManifest();
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
        HanoiLighting.Apply();
        Camera.main.farClipPlane = 4000f;

        var ground = HanoiSetup.LitMaterial("M_Asphalt", new Color(0.18f, 0.18f, 0.19f), 0.2f);
        HanoiSetup.Box("Ground", new Vector3(0, -0.05f, 0), new Vector3(2000, 0.1f, 2000), ground);

        // tube houses: pairs of terraces (24 per row) facing streets along X, streets 60 m apart
        // (facade = model +Z); depth buckets in manifest order -> one street per bucket
        const int perRow = 24;
        var tubes = manifest.variants.Where(v => v.type == "tube").ToArray();
        var root = new GameObject("Gallery").transform;
        for (int i = 0; i < tubes.Length; i++)
        {
            int row = i / perRow, k = i % perRow;
            var p = (GameObject)PrefabUtility.InstantiatePrefab(LoadPrefab(tubes[i].id), root);
            bool south = row % 2 == 0;
            float z = (south ? -6f : 6f) - (row / 2) * 60f;
            p.transform.SetPositionAndRotation(new Vector3((k - (perRow - 1) / 2f) * 4f, 0, z),
                Quaternion.Euler(0, south ? 0f : 180f, 0));
        }
        // towers in a row behind
        var towers = manifest.variants.Where(v => v.type == "tower").ToArray();
        for (int j = 0; j < towers.Length; j++)
        {
            var p = (GameObject)PrefabUtility.InstantiatePrefab(LoadPrefab(towers[j].id), root);
            p.transform.SetPositionAndRotation(new Vector3((j - (towers.Length - 1) / 2f) * 70f, 0, 140f),
                Quaternion.Euler(0, 180f, 0));
        }
        EditorSceneManager.SaveScene(scene, GalleryScene);

        EditorSettings.asyncShaderCompilation = false;
        var cam = Camera.main;
        HanoiSetup.Shot(cam, "lib_1_street", new Vector3(-36f, 1.7f, 0f), new Vector3(10f, 8f, 0f));
        HanoiSetup.Shot(cam, "lib_2_street_high", new Vector3(-40f, 22f, -1f), new Vector3(8f, 6f, 0f));
        HanoiSetup.Shot(cam, "lib_3_overview", new Vector3(-60f, 120f, -260f), new Vector3(0f, 40f, 80f));
        Debug.Log($"[Hanoi] gallery: {tubes.Length} tube houses, {towers.Length} towers -> {GalleryScene}");
    }

    public static void RunBatch()
    {
        ImportLibrary();
        BuildGallery();
    }
}
