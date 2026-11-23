using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// RIDER R4: the male rider of the Honda SH (Blender/scripts/build_rider.py -- --r3 -> Export/Vehicles: FBX, baked
/// albedo + data map, vehicles.json "SM_Rider_M") as Unity prefabs. Body MakeHuman (CC0), polo CC0,
/// trousers / sneakers / helmet CC-BY (vehicles.json "credits", PROJECT_NOTES).
/// Menu Hanoi/Dev/Import/Riders or batch: -executeMethod HanoiRiders.RunBatch
/// Prefabs (Assets/Hanoi/Vehicles/Prefabs):
///   SM_Rider_M             the rider; origin = the bike origin (ground, wheelbase midpoint): child of an
///                          SM_Moto_SH_* prefab with no offset. Own LODGroup, culled with the bike.
///                          Ride(bike, shirt, helmet) places one and sets the material of that colour pair.
///   SM_Moto_SH_Rig_Ridden  the riding bike rig (HanoiMotos) with a rider on it, for traffic later.
/// Materials M_Rider_S{s}_H{h} (Hanoi/Vehicle, _PaintMaskMode 2): shirt + helmet shell baked grey, data A = shirt
/// mask (_PaintColor), data B = helmet mask (_PaintColor2). One material per pair: no per-instance data.
/// CHAOS B3: arms follow the handlebar. Blender/scripts/bake_rider_vat.py -> Export/Vehicles/VAT/SM_Rider_M_vat.bin +
/// vehicles.json "SM_Rider_M".vat -> textures T_RiderVAT_Pos / T_RiderVAT_Rot (RGBAHalf, width = vertex ids, height =
/// foot-down sets x steering frames) on every rider material with the _VAT keyword; MotoRig sends the steering angle and
/// the foot weight per renderer (CHAOS foot down: left foot on the ground when slow).
/// The imported mesh is checked against the baked base positions by vertex id first: no match = the rider stays static.
/// </summary>
public static class HanoiRiders
{
    const string Root = "Assets/Hanoi/Vehicles";
    const string ModelsDir = Root + "/Models";
    const string PrefabDir = Root + "/Prefabs";
    const string TexDir = Root + "/Textures";
    public const string RiderId = "SM_Rider_M";
    const string RiddenRigId = "SM_Moto_SH_Rig_Ridden";

    // shirt colours (sRGB, = hanoi_rider.SHIRT_COLOURS) and how common they are
    internal static readonly Color[] Shirts =
    {
        new Color(0.88f, 0.88f, 0.86f), new Color(0.55f, 0.68f, 0.82f), new Color(0.12f, 0.17f, 0.32f),
        new Color(0.45f, 0.46f, 0.47f), new Color(0.16f, 0.30f, 0.20f), new Color(0.42f, 0.10f, 0.12f),
    };
    static readonly string[] ShirtNames = { "white", "light blue", "navy", "grey", "dark green", "maroon" };
    internal static readonly float[] ShirtWeights = { 0.26f, 0.14f, 0.20f, 0.18f, 0.10f, 0.12f };

    // helmet shell colours (sRGB, = hanoi_rider.HELMET_COLOURS) and how common they are
    internal static readonly Color[] Helmets =
    {
        new Color(0.90f, 0.90f, 0.88f), new Color(0.06f, 0.06f, 0.07f), new Color(0.62f, 0.08f, 0.09f),
        new Color(0.10f, 0.25f, 0.60f), new Color(0.55f, 0.56f, 0.58f), new Color(0.85f, 0.70f, 0.10f),
    };
    static readonly string[] HelmetNames = { "white", "black", "red", "blue", "silver", "yellow" };
    internal static readonly float[] HelmetWeights = { 0.24f, 0.24f, 0.14f, 0.14f, 0.16f, 0.08f };

    // LOD switch distances (m, 60 deg FOV): LOD1 from ~15 m, culled past ~90 m like the bike (HanoiMotos.MotoLodHeights)
    static readonly float[] LodDistances = { 15f, 90f };

    static string ExportDir => Path.GetFullPath(Path.Combine(HanoiSetup.ProjectDir, "../Export/Vehicles"));
    static string MaterialName(int s, int h) => $"M_Rider_S{s}_H{h}";

    static int Pick(float[] weights, double u)
    {
        double acc = 0;
        for (int i = 0; i < weights.Length; i++)
            if (u < (acc += weights[i])) return i;
        return weights.Length - 1;
    }

    internal static int PickShirt(double u) => Pick(ShirtWeights, u);
    internal static int PickHelmet(double u) => Pick(HelmetWeights, u);

    // ------------------------------------------------------------------ assets
    static Texture2D ImportTex(string file, bool albedo)
    {
        Directory.CreateDirectory(Path.Combine(HanoiSetup.ProjectDir, TexDir));
        string dst = $"{TexDir}/{file}";
        File.Copy(Path.Combine(ExportDir, "Textures", file), Path.Combine(HanoiSetup.ProjectDir, dst), true);
        AssetDatabase.ImportAsset(dst, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
        var imp = (TextureImporter)AssetImporter.GetAtPath(dst);
        imp.textureType = TextureImporterType.Default;
        imp.sRGBTexture = albedo;
        // data: B = helmet mask, A = shirt mask, kept as is
        imp.alphaSource = albedo ? TextureImporterAlphaSource.None : TextureImporterAlphaSource.FromInput;
        imp.alphaIsTransparency = false;
        imp.mipmapEnabled = true;
        imp.maxTextureSize = 512;
        imp.anisoLevel = 4;
        imp.wrapMode = TextureWrapMode.Clamp;
        imp.filterMode = FilterMode.Trilinear;
        var ps = imp.GetDefaultPlatformTextureSettings();
        ps.textureCompression = TextureImporterCompression.CompressedHQ;
        imp.SetPlatformTextureSettings(ps);
        imp.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(dst);
    }

    /// One material per (shirt, helmet) pair: [s, h].
    internal static Material[,] RiderMaterials()
    {
        var albedo = ImportTex("T_RiderM.png", true);
        var data = ImportTex("T_RiderMData.png", false);
        // single-colour materials of the first R4 (M_Rider_0..5)
        foreach (var g in AssetDatabase.FindAssets("M_Rider_ t:Material"))
        {
            var p = AssetDatabase.GUIDToAssetPath(g);
            if (Regex.IsMatch(Path.GetFileNameWithoutExtension(p), @"^M_Rider_\d$")) AssetDatabase.DeleteAsset(p);
        }
        var mats = new Material[Shirts.Length, Helmets.Length];
        for (int s = 0; s < Shirts.Length; s++)
            for (int h = 0; h < Helmets.Length; h++)
            {
                var mat = HanoiSetup.MaterialAsset(MaterialName(s, h), "Hanoi/Vehicle");
                mat.SetTexture("_BaseMap", albedo);
                mat.SetTexture("_DataMap", data);
                mat.SetTexture("_BumpMap", null);              // flat (far view, no normal map baked)
                mat.SetFloat("_Cutoff", 0f);
                mat.SetFloat("_PaintMaskMode", 2f);
                mat.SetVector("_PaintRect", new Vector4(-1f, -1f, -1f, -1f));
                mat.SetColor("_PaintColor", Shirts[s]);
                mat.SetColor("_PaintColor2", Helmets[h]);
                EditorUtility.SetDirty(mat);
                mats[s, h] = mat;
            }
        AssetDatabase.SaveAssets();
        return mats;
    }

    /// LOD heights from the switch distances and the group's size (screen height = size / (2 d tan 30 deg)).
    static void SetLodDistances(LODGroup lg)
    {
        var lods = lg.GetLODs();
        float k = 2f * Mathf.Tan(30f * Mathf.Deg2Rad);
        for (int i = 0; i < lods.Length; i++)
            lods[i].screenRelativeTransitionHeight = lg.size / (k * LodDistances[i]);
        lg.SetLODs(lods);
    }

    [MenuItem("Hanoi/Dev/Import/Riders")]
    public static void ImportRiders()
    {
        foreach (var d in new[] { ModelsDir, PrefabDir, TexDir })
            Directory.CreateDirectory(Path.Combine(HanoiSetup.ProjectDir, d));
        var mats = RiderMaterials();

        string dst = $"{ModelsDir}/{RiderId}.fbx";
        File.Copy(Path.Combine(ExportDir, "FBX", RiderId + ".fbx"), Path.Combine(HanoiSetup.ProjectDir, dst), true);
        AssetDatabase.ImportAsset(dst, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
        var imp = (ModelImporter)AssetImporter.GetAtPath(dst);
        imp.importNormals = ModelImporterNormals.Import;              // Blender's smooth-by-angle
        imp.importTangents = ModelImporterTangents.None;
        imp.importAnimation = false; imp.importCameras = false; imp.importLights = false;
        imp.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
        imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "M_RiderM"), mats[0, 0]);
        imp.meshCompression = ModelImporterMeshCompression.Off;     // the 2nd UV carries the VAT vertex id
        imp.generateSecondaryUV = false;
        imp.SaveAndReimport();
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(dst);
        ImportVat(model, mats);

        // single-colour prefabs of the first R4 (SM_Rider_M_C0..5)
        foreach (var f in Directory.GetFiles(Path.Combine(HanoiSetup.ProjectDir, PrefabDir), $"{RiderId}_C?.prefab"))
            AssetDatabase.DeleteAsset($"{PrefabDir}/{Path.GetFileName(f)}");
        var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
        go.name = RiderId;
        SetLodDistances(HanoiSetup.SetupLods(go, new[] { 0.1f, 0.02f }));
        foreach (var r in go.GetComponentsInChildren<Renderer>())
        {
            r.sharedMaterial = mats[0, 0];
            r.shadowCastingMode = r.name.EndsWith("_LOD1") ? ShadowCastingMode.Off : ShadowCastingMode.On;
        }
        Report(go);
        PrefabUtility.SaveAsPrefabAsset(go, $"{PrefabDir}/{RiderId}.prefab");
        Object.DestroyImmediate(go);
        Debug.Log($"[Riders] {mats.Length} materials: shirts {string.Join(", ", ShirtNames.Select((n, k) => $"S{k} {n}"))}; " +
                  $"helmets {string.Join(", ", HelmetNames.Select((n, k) => $"H{k} {n}"))}");

        // riding rig + rider (nested prefabs: the bike keeps its own LODGroup, the rider his)
        var rigSrc = HanoiMotos.LoadPrefab("SM_Moto_SH_Rig");
        if (rigSrc == null)
        {
            Debug.LogWarning("[Riders] SM_Moto_SH_Rig missing: run HanoiMotos.ImportMotos first");
            return;
        }
        var rig = (GameObject)PrefabUtility.InstantiatePrefab(rigSrc);
        rig.name = RiddenRigId;
        Ride(rig.transform, 0, 1);
        PrefabUtility.SaveAsPrefabAsset(rig, $"{PrefabDir}/{RiddenRigId}.prefab");
        Object.DestroyImmediate(rig);
        AssetDatabase.SaveAssets();
    }

    // ------------------------------------------------------------------ VAT (CHAOS B3)
    [System.Serializable] class VehiclesJ { public VehJ[] vehicles; }
    [System.Serializable] class VehJ { public string name; public VatJ vat; }
    [System.Serializable] class VatJ { public string file; public int frames, sets, n; public float @lock; public int[] lod_offsets; public FootJ foot; }
    [System.Serializable] class FootJ { public float lean; }

    const string VatPosAsset = TexDir + "/T_RiderVAT_Pos.asset", VatRotAsset = TexDir + "/T_RiderVAT_Rot.asset";

    static Texture2D VatTexture(string path, int w, int h, ushort[] data)
    {
        var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        bool fresh = tex == null || tex.width != w || tex.height != h || tex.format != TextureFormat.RGBAHalf;
        if (fresh)
        {
            if (tex != null) AssetDatabase.DeleteAsset(path);
            tex = new Texture2D(w, h, TextureFormat.RGBAHalf, false, true) { name = Path.GetFileNameWithoutExtension(path) };
        }
        tex.SetPixelData(data, 0);
        tex.filterMode = FilterMode.Point;
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.Apply(false, false);
        if (fresh) AssetDatabase.CreateAsset(tex, path);
        else EditorUtility.SetDirty(tex);
        return tex;
    }

    /// Textures + material setup of the rider VAT; false (materials left static) when the bake is missing or does not
    /// match the imported mesh.
    static bool ImportVat(GameObject model, Material[,] mats)
    {
        bool ok = false;
        string why = "";
        VatJ vat = null;
        var vj = Path.Combine(ExportDir, "vehicles.json");
        if (File.Exists(vj))
        {
            var entry = JsonUtility.FromJson<VehiclesJ>(File.ReadAllText(vj)).vehicles.FirstOrDefault(v => v.name == RiderId);
            if (entry != null) vat = entry.vat;
        }
        string bin = vat != null && !string.IsNullOrEmpty(vat.file) ? Path.Combine(ExportDir, vat.file) : null;
        Texture2D pos = null, rot = null;
        if (vat == null || vat.n <= 0 || bin == null || !File.Exists(bin)) why = "no bake (run Blender/scripts/bake_rider_vat.py)";
        else
        {
            var bytes = File.ReadAllBytes(bin);
            // rows = foot-down sets x steering frames (older bakes: no "sets" = 1)
            int n = vat.n, sets = Mathf.Max(1, vat.sets), fr = vat.frames * sets, head = n * 3 * 4;
            if (bytes.Length != head + fr * n * 16) why = $"{Path.GetFileName(bin)} has {bytes.Length} bytes, expected {head + fr * n * 16}";
            else
            {
                var basePos = new Vector3[n];
                for (int i = 0; i < n; i++)
                    basePos[i] = new Vector3(System.BitConverter.ToSingle(bytes, i * 12), System.BitConverter.ToSingle(bytes, i * 12 + 4),
                                             System.BitConverter.ToSingle(bytes, i * 12 + 8));
                // the imported mesh against the baked base positions, by id (2nd UV)
                float worst = 0f;
                int meshes = 0;
                var uv = new System.Collections.Generic.List<Vector2>();
                foreach (var mf in model.GetComponentsInChildren<MeshFilter>())
                {
                    var m = mf.sharedMesh;
                    m.GetUVs(1, uv);
                    if (uv.Count != m.vertexCount) { why = $"{m.name} has no VatId UV (re-run bake_rider_vat.py after --r3)"; break; }
                    var vs = m.vertices;
                    for (int i = 0; i < vs.Length; i++)
                    {
                        int id = Mathf.RoundToInt(uv[i].x) + 1024 * Mathf.RoundToInt(uv[i].y);
                        worst = Mathf.Max(worst, id < 0 || id >= n ? float.MaxValue : Vector3.Distance(vs[i], basePos[id]));
                    }
                    meshes++;
                }
                if (why == "" && worst > 0.002f) why = $"mesh does not match the bake (worst vertex {worst:F4} m)";
                if (why == "")
                {
                    var p = new ushort[fr * n * 4];
                    var r = new ushort[fr * n * 4];
                    for (int k = 0; k < fr * n; k++)
                        for (int c = 0; c < 4; c++)
                        {
                            p[k * 4 + c] = System.BitConverter.ToUInt16(bytes, head + (k * 8 + c) * 2);
                            r[k * 4 + c] = System.BitConverter.ToUInt16(bytes, head + (k * 8 + 4 + c) * 2);
                        }
                    pos = VatTexture(VatPosAsset, n, fr, p);
                    rot = VatTexture(VatRotAsset, n, fr, r);
                    ok = true;
                    Debug.Log($"[Riders] VAT: {n} vertex ids x {vat.frames} steering frames (+-{vat.@lock:F0} deg) x {sets} foot sets" +
                              $"{(sets > 1 && vat.foot != null ? $" (foot down: bike lean {vat.foot.lean:F1} deg)" : "")}; " +
                              $"{meshes} meshes match the bake (worst {worst * 1000f:F2} mm)");
                    if (sets > 1 && vat.foot != null) SyncFootLean(vat.foot.lean);
                }
            }
        }
        foreach (var mat in mats)
        {
            mat.SetTexture("_VatPos", ok ? pos : null);
            mat.SetTexture("_VatRot", ok ? rot : null);
            mat.SetFloat("_VatFrames", ok ? vat.frames : 1f);
            mat.SetFloat("_VatLock", ok ? vat.@lock : 35f);
            mat.SetFloat("_VatSets", ok ? Mathf.Max(1, vat.sets) : 1f);
            mat.SetFloat("_Vat", ok ? 1f : 0f);
            if (ok) mat.EnableKeyword("_VAT"); else mat.DisableKeyword("_VAT");
            EditorUtility.SetDirty(mat);
        }
        if (!ok) Debug.LogWarning($"[Riders] VAT off, riders stay static: {why}");
        AssetDatabase.SaveAssets();
        return ok;
    }

    /// The foot is baked to touch the ground with the bike leaned vehicles.json vat.foot.lean: the riding rig's
    /// MotoRig.footLean must be the same (its default is; this keeps a re-bake with another lean in step).
    static void SyncFootLean(float lean)
    {
        var rig = HanoiMotos.LoadPrefab("SM_Moto_SH_Rig");
        var mr = rig != null ? rig.GetComponent<MotoRig>() : null;
        if (mr == null || Mathf.Abs(mr.footLean - lean) < 0.01f) return;
        Debug.Log($"[Riders] SM_Moto_SH_Rig MotoRig.footLean {mr.footLean:F1} -> {lean:F1} deg (VAT foot bake)");
        mr.footLean = lean;
        PrefabUtility.SavePrefabAsset(rig);
    }

    static void Report(GameObject go)
    {
        var lg = go.GetComponent<LODGroup>();
        var lods = lg.GetLODs();
        var tris = string.Join(", ", lods.Select((l, i) =>
            $"LOD{i} {l.renderers.Sum(r => r.GetComponent<MeshFilter>().sharedMesh.triangles.Length / 3)} tris " +
            $"(h {l.screenRelativeTransitionHeight:F3})"));
        var b = go.GetComponentsInChildren<MeshRenderer>().First(r => r.name.EndsWith("_LOD0")).bounds;
        Debug.Log($"[Riders] {go.name}: {tris}, size {lg.size:F2} m, bounds min {b.min:F3} max {b.max:F3}");
    }

    public static GameObject LoadPrefab(string id) => AssetDatabase.LoadAssetAtPath<GameObject>($"{PrefabDir}/{id}.prefab");

    public static Material LoadMaterial(int shirt, int helmet) =>
        AssetDatabase.FindAssets($"{MaterialName(shirt, helmet)} t:Material")
            .Select(g => AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(g)))
            .FirstOrDefault(m => m != null && m.name == MaterialName(shirt, helmet));

    /// Rider with that shirt / helmet colour on the bike `bike` (child, no offset: both share the bike origin;
    /// on a riding rig under its Lean pivot, so he leans with the bike).
    public static GameObject Ride(Transform bike, int shirt, int helmet)
    {
        var rig = bike.GetComponent<MotoRig>();                  // Unity null: no ?. on components
        var parent = rig != null && rig.lean != null ? rig.lean : bike;
        var r = (GameObject)PrefabUtility.InstantiatePrefab(LoadPrefab(RiderId), parent);
        r.transform.localPosition = Vector3.zero;
        r.transform.localRotation = Quaternion.identity;
        r.transform.localScale = Vector3.one;
        var mat = LoadMaterial(shirt, helmet);
        foreach (var rend in r.GetComponentsInChildren<Renderer>())
            rend.sharedMaterial = mat;
        if (rig != null) rig.FindRiders();                          // its arms follow the handlebar (VAT)
        return r;
    }

    /// Rider with random colours (seeded rng: re-placing gives the same riders).
    public static GameObject RideRandom(Transform bike, System.Random rng) =>
        Ride(bike, PickShirt(rng.NextDouble()), PickHelmet(rng.NextDouble()));

    public static void RunBatch() => ImportRiders();
}
