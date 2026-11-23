using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// M1: import the Blender variant library (Export/Library/library.json + FBX) as prefabs with
/// LODGroups.
/// Menu Hanoi/Dev/Import/Library or batch: -executeMethod HanoiLibrary.RunBatch
/// </summary>
public static class HanoiLibrary
{
    const string LibRoot = "Assets/Hanoi/Library";
    const string ModelsDir = LibRoot + "/Models";
    const string PrefabDir = LibRoot + "/Prefabs";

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

    public static void RunBatch() => ImportLibrary();
}
