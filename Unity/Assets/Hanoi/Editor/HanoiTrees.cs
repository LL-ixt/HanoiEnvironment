using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// T4: street trees from Blender (Export/Trees/trees.json + FBX, built by Blender/scripts/build_manual_trees.py)
/// as prefabs with LODGroups.
/// Menu Hanoi/Dev/Import/Trees or batch: -executeMethod HanoiTrees.RunBatch
/// Materials: M_Bark (URP Lit, T_Bark), M_Foliage (Hanoi/Foliage, leaf atlas, alpha clip),
/// M_FoliageBlob (Hanoi/Foliage with _VertexAlbedo: LOD2 crown coloured by vertex colour).
/// </summary>
public static class HanoiTrees
{
    const string TreeRoot = "Assets/Hanoi/Trees";
    const string ModelsDir = TreeRoot + "/Models";
    const string PrefabDir = TreeRoot + "/Prefabs";

    static string ExportTreeDir => Path.GetFullPath(Path.Combine(HanoiSetup.ProjectDir, "../Export/Trees"));

    // ~15 m tree, 60 deg FOV: LOD1 from ~35 m, LOD2 from ~110 m, culled past ~1.5 km
    internal static readonly float[] TreeLodHeights = { 0.35f, 0.11f, 0.009f };

    [Serializable] class Manifest { public string source; public Tree[] trees; }
    const string HlodModelsDir = TreeRoot + "/HLOD";

    [Serializable] public class Tree
    {
        public string id, species, fbx, hlod;
        public float height, scale, crown_r;
        public int[] tris;
    }

    static Manifest LoadManifest() =>
        JsonUtility.FromJson<Manifest>(File.ReadAllText(Path.Combine(ExportTreeDir, "trees.json")));

    // ------------------------------------------------------------------ materials
    internal static Material Foliage()
    {
        var mat = HanoiSetup.MaterialAsset("M_Foliage", "Hanoi/Foliage");
        mat.SetTexture("_BaseMap", HanoiSetup.ImportTexture("Trees/T_Foliage.png", alphaCoverage: true));
        mat.SetFloat("_VertexAlbedo", 0f);
        mat.SetFloat("_Cutoff", 0.5f);
        mat.SetFloat("_AOMin", 0.62f);
        EditorUtility.SetDirty(mat);
        return mat;
    }

    internal static Material FoliageBlob()
    {
        var mat = HanoiSetup.MaterialAsset("M_FoliageBlob", "Hanoi/Foliage");
        mat.SetFloat("_VertexAlbedo", 1f);
        mat.SetFloat("_Translucency", 0.3f);
        mat.SetFloat("_BlobGain", 1.5f);
        EditorUtility.SetDirty(mat);
        return mat;
    }

    internal static Material Bark() =>
        HanoiSetup.LitMaterial("M_Bark", Color.white, 0.05f, "Trees/T_Bark.png", Vector2.one);

    // ------------------------------------------------------------------ import
    [MenuItem("Hanoi/Dev/Import/Trees")]
    public static void ImportTrees()
    {
        var manifest = LoadManifest();
        foreach (var d in new[] { ModelsDir, PrefabDir, HlodModelsDir })
            Directory.CreateDirectory(Path.Combine(HanoiSetup.ProjectDir, d));
        // crown-only far meshes for the chunk HLOD (ChunkBuilder), not part of the prefabs
        foreach (var t in manifest.trees.Where(t => !string.IsNullOrEmpty(t.hlod)))
            File.Copy(Path.Combine(ExportTreeDir, t.hlod), Path.Combine(HanoiSetup.ProjectDir, HlodModelsDir, t.id + "_HLOD.fbx"), true);

        // mirror the exported set (stale trees are removed)
        var wanted = manifest.trees.Select(t => t.id).ToHashSet();
        foreach (var f in Directory.GetFiles(Path.Combine(HanoiSetup.ProjectDir, ModelsDir), "*.fbx"))
            if (!wanted.Contains(Path.GetFileNameWithoutExtension(f)))
                AssetDatabase.DeleteAsset($"{ModelsDir}/{Path.GetFileName(f)}");
        foreach (var f in Directory.GetFiles(Path.Combine(HanoiSetup.ProjectDir, PrefabDir), "*.prefab"))
            if (!wanted.Contains(Path.GetFileNameWithoutExtension(f)))
                AssetDatabase.DeleteAsset($"{PrefabDir}/{Path.GetFileName(f)}");
        foreach (var t in manifest.trees)
            File.Copy(Path.Combine(ExportTreeDir, t.fbx), Path.Combine(HanoiSetup.ProjectDir, ModelsDir, t.id + ".fbx"), true);
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

        var bark = Bark();
        var leaf = Foliage();
        var blob = FoliageBlob();
        var sh = Shader.Find("Hanoi/Foliage");
        Debug.Log($"[Trees] shader Hanoi/Foliage: hasError={ShaderUtil.ShaderHasError(sh)}");
        foreach (var m in ShaderUtil.GetShaderMessages(sh))
            Debug.Log($"[Trees]   {m.severity} {m.file}:{m.line} {m.message}");

        AssetDatabase.StartAssetEditing();
        try
        {
            foreach (var t in manifest.trees)
            {
                var imp = (ModelImporter)AssetImporter.GetAtPath($"{ModelsDir}/{t.id}.fbx");
                imp.importNormals = ModelImporterNormals.Import;          // keep the baked crown normals
                imp.importTangents = ModelImporterTangents.None;
                imp.importAnimation = false;
                imp.importCameras = false;
                imp.importLights = false;
                imp.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
                imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "M_Bark"), bark);
                imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "M_Foliage"), leaf);
                imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "M_FoliageBlob"), blob);
                imp.SaveAndReimport();
                var himp = AssetImporter.GetAtPath($"{HlodModelsDir}/{t.id}_HLOD.fbx") as ModelImporter;
                if (himp == null) continue;
                himp.importNormals = ModelImporterNormals.Import;
                himp.importTangents = ModelImporterTangents.None;
                himp.importAnimation = false; himp.importCameras = false; himp.importLights = false;
                himp.isReadable = true;                                      // ChunkBuilder reads it
                himp.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
                himp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "M_FoliageBlob"), blob);
                himp.SaveAndReimport();
            }
        }
        finally { AssetDatabase.StopAssetEditing(); }

        int made = 0;
        foreach (var t in manifest.trees)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>($"{ModelsDir}/{t.id}.fbx");
            if (model == null) { Debug.LogError($"[Trees] missing model {t.id}"); continue; }
            var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
            var lg = HanoiSetup.SetupLods(go, TreeLodHeights);
            AddShadowProxy(lg);
            int lodCount = lg.lodCount;
            var tris = go.GetComponentsInChildren<MeshFilter>().OrderBy(f => f.name)
                .Select(f => $"{f.name.Substring(f.name.LastIndexOf('_') + 1)} {f.sharedMesh.triangles.Length / 3}").ToArray();
            var mats = go.GetComponentsInChildren<Renderer>().SelectMany(r => r.sharedMaterials)
                .Select(m => m != null ? m.name : "null").Distinct().ToArray();
            PrefabUtility.SaveAsPrefabAsset(go, $"{PrefabDir}/{t.id}.prefab");
            UnityEngine.Object.DestroyImmediate(go);
            Debug.Log($"[Trees] {t.id}: {lodCount} LODs, {string.Join(", ", tris)}, materials {string.Join("/", mats)}");
            made++;
        }
        AssetDatabase.SaveAssets();
        Debug.Log($"[Trees] {made}/{manifest.trees.Length} prefabs in {PrefabDir}");
    }

    /// LOD0 (6k tris of alpha-clipped cards) no longer casts shadows; a hidden ShadowsOnly copy of the
    /// LOD1 mesh (2k tris, fewer bigger cards: nearly the same leaf shadow) does it instead, as part of
    /// LOD0 so it switches with it. LOD1 / LOD2 keep casting their own shadows.
    static void AddShadowProxy(LODGroup lg)
    {
        var lods = lg.GetLODs();
        if (lods.Length < 2) return;
        var lod1 = lods[1].renderers.OfType<MeshRenderer>().FirstOrDefault();
        var mf1 = lod1 != null ? lod1.GetComponent<MeshFilter>() : null;
        if (mf1 == null) return;
        foreach (var r in lods[0].renderers)
            if (r != null) r.shadowCastingMode = ShadowCastingMode.Off;
        var proxy = new GameObject(lod1.name.Replace("_LOD1", "_ShadowProxy"));
        proxy.transform.SetParent(lod1.transform.parent, false);
        proxy.transform.localPosition = lod1.transform.localPosition;
        proxy.transform.localRotation = lod1.transform.localRotation;
        proxy.transform.localScale = lod1.transform.localScale;
        proxy.AddComponent<MeshFilter>().sharedMesh = mf1.sharedMesh;
        var pr = proxy.AddComponent<MeshRenderer>();
        pr.sharedMaterials = lod1.sharedMaterials;
        pr.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
        pr.receiveShadows = false;
        lods[0].renderers = lods[0].renderers.Append(pr).ToArray();
        lg.SetLODs(lods);
    }

    public static GameObject LoadPrefab(string id) => AssetDatabase.LoadAssetAtPath<GameObject>($"{PrefabDir}/{id}.prefab");

    /// Crown-only far mesh of a tree (TR_X_0) for the chunk HLOD, or null.
    public static Mesh LoadHlodMesh(string id) =>
        AssetDatabase.LoadAllAssetsAtPath($"{HlodModelsDir}/{id}_HLOD.fbx").OfType<Mesh>().FirstOrDefault();

    /// Species index in city.json (Map/osm_pipeline.py TREE_SPECIES) -> prefab id.
    internal static readonly string[] SpeciesIds = { "TR_Sau_0", "TR_XaCu_0", "TR_Bang_0", "TR_HoaSua_0" };

    public static void RunBatch() => ImportTrees();
}
