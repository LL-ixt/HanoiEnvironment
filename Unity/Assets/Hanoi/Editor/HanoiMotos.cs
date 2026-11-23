using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// MOTO X4: motorbikes from Blender (Blender/scripts/build_moto.py -> Export/Vehicles: FBX, atlas,
/// vehicles.json) as prefabs with LODGroups, used for the parked bikes of the city
/// (Map/osm_pipeline.place_motos -> city.json chunk.moto, placed by CityPlacer.PlaceMotos).
/// Menu Hanoi/Dev/Import/Motos or batch: -executeMethod HanoiMotos.RunBatch
/// Prefabs:
///   SM_Moto_SH_C0..C5  parked bike, one prefab per paint colour (merged mesh per LOD); the city
///                      picks one at random per bike (seeded, so re-placing gives the same colours).
///   SM_Moto_SH_Rig     riding bike: Body_LODn, Steer pivot (Steer_LODn + WheelF pivot) and WheelR
///                      pivot; steer about vehicles.json rig.steer_axis, wheels about their local X.
/// Materials M_Moto_0..5 (Hanoi/Vehicle): same atlas + data map, alpha clip (wheel spokes), one paint
/// colour each (no per-instance data: SRP Batcher / GPU Resident Drawer friendly).
/// </summary>
public static class HanoiMotos
{
    const string MotoRoot = "Assets/Hanoi/Vehicles";
    const string ModelsDir = MotoRoot + "/Models";
    const string PrefabDir = MotoRoot + "/Prefabs";
    const string TexDir = MotoRoot + "/Textures";
    public const string ParkedId = "SM_Moto_SH";
    const string RigId = "SM_Moto_SH_Rig";

    // paint colours (sRGB) and how common they are in Hanoi traffic
    internal static readonly Color[] Paints =
    {
        new Color(0.91f, 0.91f, 0.89f), new Color(0.09f, 0.09f, 0.10f), new Color(0.59f, 0.08f, 0.09f),
        new Color(0.47f, 0.48f, 0.49f), new Color(0.25f, 0.36f, 0.27f), new Color(0.11f, 0.21f, 0.43f),
    };
    static readonly string[] PaintNames = { "white", "black", "red", "grey", "green", "navy" };
    internal static readonly float[] PaintWeights = { 0.27f, 0.25f, 0.14f, 0.18f, 0.08f, 0.08f };

    /// Random colour index from PaintWeights, u in [0, 1).
    internal static int PickPaint(double u)
    {
        double acc = 0;
        for (int i = 0; i < PaintWeights.Length; i++)
            if (u < (acc += PaintWeights[i])) return i;
        return PaintWeights.Length - 1;
    }

    static string ColourId(int k) => $"{ParkedId}_C{k}";

    static string ExportDir => Path.GetFullPath(Path.Combine(HanoiSetup.ProjectDir, "../Export/Vehicles"));

    // LODGroup size = 2.0 m (bike length), 60 deg FOV: LOD1 from ~15 m, LOD2 from ~35 m, culled past ~90 m
    internal static readonly float[] MotoLodHeights = { 0.11f, 0.05f, 0.018f };

    // ------------------------------------------------------------------ assets
    static Texture2D ImportTex(string file, bool albedo)
    {
        Directory.CreateDirectory(Path.Combine(HanoiSetup.ProjectDir, TexDir));
        string dst = $"{TexDir}/{file}";
        File.Copy(Path.Combine(ExportDir, "Textures", file), Path.Combine(HanoiSetup.ProjectDir, dst), true);
        AssetDatabase.ImportAsset(dst, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
        var imp = (TextureImporter)AssetImporter.GetAtPath(dst);
        imp.textureType = TextureImporterType.Default;
        imp.sRGBTexture = albedo;                          // data map = linear rough / metal / emission
        imp.alphaSource = albedo ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None;
        imp.alphaIsTransparency = albedo;                  // dilate colour under the clipped texels
        imp.mipMapsPreserveCoverage = albedo;              // spokes keep their coverage at distance
        imp.alphaTestReferenceValue = 0.5f;
        imp.mipmapEnabled = true;
        imp.maxTextureSize = 1024;
        imp.anisoLevel = 8;
        imp.wrapMode = TextureWrapMode.Clamp;
        imp.filterMode = FilterMode.Trilinear;
        var ps = imp.GetDefaultPlatformTextureSettings();
        ps.textureCompression = TextureImporterCompression.CompressedHQ;
        imp.SetPlatformTextureSettings(ps);
        imp.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(dst);
    }

    internal static Material[] MotoMaterials()
    {
        var atlas = ImportTex("T_MotoAtlas.png", true);
        var data = ImportTex("T_MotoAtlasData.png", false);
        var mats = new Material[Paints.Length];
        for (int k = 0; k < Paints.Length; k++)
        {
            var mat = HanoiSetup.MaterialAsset($"M_Moto_{k}", "Hanoi/Vehicle");
            mat.SetTexture("_BaseMap", atlas);
            mat.SetTexture("_DataMap", data);
            mat.SetFloat("_Cutoff", 0.5f);
            mat.SetVector("_PaintRect", new Vector4(0f, 0.875f, 0.125f, 1f));   // build_moto_atlas.REGIONS palette cell 0
            mat.SetColor("_PaintColor", Paints[k]);
            EditorUtility.SetDirty(mat);
            mats[k] = mat;
        }
        AssetDatabase.SaveAssets();
        return mats;
    }

    [MenuItem("Hanoi/Dev/Import/Motos")]
    public static void ImportMotos()
    {
        foreach (var d in new[] { ModelsDir, PrefabDir, TexDir })
            Directory.CreateDirectory(Path.Combine(HanoiSetup.ProjectDir, d));
        var mats = MotoMaterials();
        var mat = mats[4];                                     // SH green: the FBX default / the rig
        var sh = Shader.Find("Hanoi/Vehicle");
        Debug.Log($"[Motos] shader Hanoi/Vehicle: found={sh != null} hasError={(sh != null && ShaderUtil.ShaderHasError(sh))}");
        if (sh != null)
            foreach (var m in ShaderUtil.GetShaderMessages(sh))
                Debug.Log($"[Motos]   {m.severity} {m.file}:{m.line} {m.message}");

        foreach (var id in new[] { ParkedId, RigId })
        {
            File.Copy(Path.Combine(ExportDir, "FBX", id + ".fbx"), Path.Combine(HanoiSetup.ProjectDir, ModelsDir, id + ".fbx"), true);
            AssetDatabase.ImportAsset($"{ModelsDir}/{id}.fbx", ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var imp = (ModelImporter)AssetImporter.GetAtPath($"{ModelsDir}/{id}.fbx");
            imp.importNormals = ModelImporterNormals.Import;       // Blender's smooth groups / sharp edges
            imp.importTangents = ModelImporterTangents.None;
            imp.importAnimation = false; imp.importCameras = false; imp.importLights = false;
            imp.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
            imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "M_HanoiMoto"), mat);
            imp.SaveAndReimport();
        }

        // parked: merged mesh per LOD, one prefab per paint colour
        foreach (var f in Directory.GetFiles(Path.Combine(HanoiSetup.ProjectDir, PrefabDir), $"{ParkedId}.prefab"))
            AssetDatabase.DeleteAsset($"{PrefabDir}/{Path.GetFileName(f)}");        // old single-material prefab
        var model = AssetDatabase.LoadAssetAtPath<GameObject>($"{ModelsDir}/{ParkedId}.fbx");
        GameObject go;
        for (int k = 0; k < mats.Length; k++)
        {
            go = (GameObject)PrefabUtility.InstantiatePrefab(model);
            go.name = ColourId(k);
            HanoiSetup.SetupLods(go, MotoLodHeights);
            foreach (var r in go.GetComponentsInChildren<Renderer>())
            {
                r.sharedMaterial = mats[k];
                r.shadowCastingMode = r.name.EndsWith("_LOD2") ? ShadowCastingMode.Off : ShadowCastingMode.On;
            }
            if (k == 0) Report(go);
            PrefabUtility.SaveAsPrefabAsset(go, $"{PrefabDir}/{ColourId(k)}.prefab");
            Object.DestroyImmediate(go);
        }
        Debug.Log($"[Motos] colour prefabs: {string.Join(", ", PaintNames.Select((n, k) => $"C{k} {n}"))}");

        // rig: the FBX is flat (Blender's FBX axis bake breaks nested empties) -> rebuild the pivots here
        model = AssetDatabase.LoadAssetAtPath<GameObject>($"{ModelsDir}/{RigId}.fbx");
        go = (GameObject)PrefabUtility.InstantiatePrefab(model);
        PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        Transform Pivot(string part, Transform parent)
        {
            var src = go.transform.Find(part + "_LOD0");
            var p = new GameObject(part).transform;
            p.SetParent(parent, false);
            p.position = src.position;
            foreach (var t in go.GetComponentsInChildren<Transform>().Where(t => t.name.StartsWith(part + "_LOD")).ToArray())
                t.SetParent(p, true);
            return p;
        }
        // Lean pivot on the ground under the wheelbase midpoint (= the root origin): the whole bike rolls about
        // the tyre contact line
        var lean = new GameObject("Lean").transform;
        lean.SetParent(go.transform, false);
        var steer = Pivot("Steer", lean);
        var wheelF = Pivot("WheelF", steer);
        var wheelR = Pivot("WheelR", lean);
        foreach (var t in go.transform.Cast<Transform>().Where(t => t != lean).ToArray())
            if (t.name.StartsWith("Body_LOD")) t.SetParent(lean, true);
        var rig = go.AddComponent<MotoRig>();
        rig.lean = lean; rig.steer = steer; rig.wheelF = wheelF; rig.wheelR = wheelR;
        var vj = LoadRig();
        if (vj != null)
        {
            rig.wheelRadiusF = vj.wheel_front.radius;
            rig.wheelRadiusR = vj.wheel_rear.radius;
            if (vj.steer_axis != null && vj.steer_axis.Length == 3)
                rig.steerAxis = new Vector3(vj.steer_axis[0], vj.steer_axis[1], vj.steer_axis[2]);
            if (vj.steer_lock > 0f) rig.maxSteer = vj.steer_lock;     // moto_steer_check.py: turned before it hits the body
        }
        rig.wheelbase = Vector3.Distance(wheelF.position, wheelR.position);
        rig.paintRenderers = go.GetComponentsInChildren<Renderer>();
        HanoiSetup.SetupLods(go, MotoLodHeights);
        Report(go);
        Debug.Log($"[Motos] MotoRig: wheel radius F {rig.wheelRadiusF:F3} / R {rig.wheelRadiusR:F3}, wheelbase {rig.wheelbase:F3}, " +
                  $"steer axis {rig.steerAxis:F3}, lock {rig.maxSteer:F0} deg");
        PrefabUtility.SaveAsPrefabAsset(go, $"{PrefabDir}/{RigId}.prefab");
        Object.DestroyImmediate(go);
        AssetDatabase.SaveAssets();
    }

    [System.Serializable] class VehiclesJ { public VehicleJ[] vehicles; }
    [System.Serializable] class VehicleJ { public string name; public RigJ rig; }
    [System.Serializable] internal class RigJ { public float[] steer_axis; public float steer_lock; public WheelJ wheel_front, wheel_rear; }
    [System.Serializable] internal class WheelJ { public float radius; }

    /// vehicles.json rig block of the SH (Unity axes).
    static RigJ LoadRig()
    {
        var path = Path.Combine(ExportDir, "vehicles.json");
        if (!File.Exists(path)) return null;
        var v = JsonUtility.FromJson<VehiclesJ>(File.ReadAllText(path));
        return v?.vehicles?.FirstOrDefault(x => x.name == ParkedId)?.rig;
    }

    /// Paint material k (M_Moto_0..5) for a riding bike (MotoRig.SetPaint).
    public static Material LoadMaterial(int k) =>
        AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GetAssetPath(LoadParked(k).GetComponentInChildren<Renderer>().sharedMaterial));

    static void Report(GameObject go)
    {
        var lg = go.GetComponent<LODGroup>();
        var tris = string.Join(", ", lg.GetLODs().Select((l, i) =>
            $"LOD{i} {l.renderers.Sum(r => r.GetComponent<MeshFilter>().sharedMesh.triangles.Length / 3)}"));
        Debug.Log($"[Motos] {go.name}: {lg.lodCount} LODs ({tris}), size {lg.size:F2} m, " +
                  $"materials {string.Join("/", go.GetComponentsInChildren<Renderer>().SelectMany(r => r.sharedMaterials).Select(m => m ? m.name : "null").Distinct())}");
    }

    public static GameObject LoadPrefab(string id) => AssetDatabase.LoadAssetAtPath<GameObject>($"{PrefabDir}/{id}.prefab");

    /// Parked bike prefab of colour k (0..5).
    public static GameObject LoadParked(int k) => LoadPrefab(ColourId(k));

    public static void RunBatch() => ImportMotos();
}
