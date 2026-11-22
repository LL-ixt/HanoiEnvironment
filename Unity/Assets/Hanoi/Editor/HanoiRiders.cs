using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// RIDER R4: the male rider of the Honda SH (Blender/scripts/build_rider.py -- --r3 -> Export/Vehicles: FBX, baked
/// albedo + data map, vehicles.json "SM_Rider_M") as Unity prefabs and a gallery. Body MakeHuman (CC0), polo CC0,
/// trousers / sneakers / helmet CC-BY (vehicles.json "credits", PROJECT_NOTES).
/// Menu "Hanoi/Dev/Riders/..." (import: Hanoi/Dev/Import/Riders) or batch: -executeMethod HanoiRiders.RunBatch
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
    const string GalleryScene = Root + "/RiderGallery.unity";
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

    // ------------------------------------------------------------------ gallery
    [MenuItem("Hanoi/Dev/Riders/Build Rider Gallery")]
    public static void BuildGallery()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
        HanoiLighting.Apply();
        var cam = Camera.main;
        cam.farClipPlane = 2000f; cam.nearClipPlane = 0.05f; cam.fieldOfView = 60f;
        var asphalt = HanoiSetup.LitMaterial("M_Asphalt", new Color(0.18f, 0.18f, 0.19f), 0.2f);
        HanoiSetup.Box("Ground", new Vector3(0, -0.05f, 0), new Vector3(1000, 0.1f, 1000), asphalt);
        var root = new GameObject("RiderGallery").transform;
        // a row along X: bike colour k, shirt k, helmet k, then an empty bike for comparison
        for (int k = 0; k < Shirts.Length; k++)
        {
            var b = (GameObject)PrefabUtility.InstantiatePrefab(HanoiMotos.LoadParked(k), root);
            b.transform.SetPositionAndRotation(new Vector3((k - 2.5f) * 1.5f, 0f, 0f), Quaternion.identity);
            Ride(b.transform, k, k);
        }
        var empty = (GameObject)PrefabUtility.InstantiatePrefab(HanoiMotos.LoadParked(1), root);
        empty.transform.SetPositionAndRotation(new Vector3(3.5f * 1.5f, 0f, 0f), Quaternion.identity);
        // a loose group in traffic: random bikes / shirts / helmets, a little yaw
        var rng = new System.Random(11);
        for (int i = 0; i < 12; i++)
        {
            var b = (GameObject)PrefabUtility.InstantiatePrefab(HanoiMotos.LoadParked(HanoiMotos.PickPaint(rng.NextDouble())), root);
            b.name = $"Traffic_{i:00}";
            var p = new Vector3(12f + (i % 4) * 1.3f + (float)rng.NextDouble() * 0.5f, 0f, (i / 4) * 2.4f + (float)rng.NextDouble() * 0.8f);
            b.transform.SetPositionAndRotation(p, Quaternion.Euler(0f, (float)(rng.NextDouble() * 10 - 5), 0f));
            RideRandom(b.transform, rng);
        }
        // LOD comparison + the ridden rig, away from the row
        var lodRoot = new GameObject("LodCompare").transform;
        for (int k = 0; k < 2; k++)
        {
            var b = (GameObject)PrefabUtility.InstantiatePrefab(HanoiMotos.LoadParked(2), lodRoot);
            b.name = $"Moto_forceLOD{k}";
            b.transform.SetPositionAndRotation(new Vector3(200f + k * 2.6f, 0f, 200f), Quaternion.Euler(0, 90f, 0));
            Ride(b.transform, 2, 0).name = $"Rider_forceLOD{k}";
        }
        var rig = (GameObject)PrefabUtility.InstantiatePrefab(LoadPrefab(RiddenRigId), lodRoot);
        rig.transform.SetPositionAndRotation(new Vector3(200f + 5.6f, 0f, 200f), Quaternion.Euler(0, 90f, 0));
        // TRAFFIC T2: riding rigs leaning / steering (nose +z): upright, right turn, left turn, parking steer
        var leanRoot = new GameObject("LeanTest").transform;
        var poses = new[] { (0f, 0f), (6f, 25f), (-6f, -25f), (12f, 0f) };
        for (int k = 0; k < poses.Length; k++)
        {
            var b = (GameObject)PrefabUtility.InstantiatePrefab(HanoiMotos.LoadPrefab("SM_Moto_SH_Rig"), leanRoot);
            b.name = $"Lean_{k}";
            b.transform.SetPositionAndRotation(new Vector3(300f + k * 2.2f, 0f, 200f), Quaternion.identity);
            var mr = b.GetComponent<MotoRig>();
            mr.SetPaint(HanoiMotos.LoadMaterial(k + 1));
            RideRandom(b.transform, rng);
            mr.Drive(0f, poses[k].Item1, poses[k].Item2);
        }
        // CHAOS B4: steering sweep, arms on the handlebar (VAT); row x 400.. = LOD0, row x 420.. = forced LOD1
        var steerRoot = new GameObject("SteerSweep").transform;
        for (int row = 0; row < 2; row++)
            for (int k = 0; k < SweepFractions.Length; k++)
            {
                var b = (GameObject)PrefabUtility.InstantiatePrefab(HanoiMotos.LoadPrefab("SM_Moto_SH_Rig"), steerRoot);
                b.name = $"Steer_{row}_{k}";
                b.transform.SetPositionAndRotation(SweepPos(row, k), Quaternion.identity);
                var mr = b.GetComponent<MotoRig>();
                mr.SetPaint(HanoiMotos.LoadMaterial(3));
                Ride(b.transform, 0, 1).name = $"Rider_forceLOD{row}";
            }
        CheckWheelSpin();
        CheckVatGrips();
        EditorSceneManager.SaveScene(scene, GalleryScene);
        Debug.Log($"[Riders] gallery -> {GalleryScene}");
        CaptureShots();
    }

    [MenuItem("Hanoi/Dev/Riders/Capture Rider Shots")]
    public static void CaptureShots()
    {
        if (EditorSceneManager.GetActiveScene().path != GalleryScene)
            EditorSceneManager.OpenScene(GalleryScene);
        EditorSettings.asyncShaderCompilation = false;
        var cam = Camera.main;
        HanoiSetup.Shot(cam, "rider_r4_1_front10", new Vector3(-2f, 1.6f, 10f), new Vector3(0f, 0.9f, 0f));
        HanoiSetup.Shot(cam, "rider_r4_2_close", new Vector3(-5.6f, 1.5f, 2.4f), new Vector3(-3.75f, 1.0f, 0f));
        HanoiSetup.Shot(cam, "rider_r4_3_side", new Vector3(-9f, 1.3f, 0.6f), new Vector3(-3.75f, 0.9f, 0f));
        HanoiSetup.Shot(cam, "rider_r4_4_far30", new Vector3(8f, 1.7f, 32f), new Vector3(8f, 0.8f, 2f));
        HanoiSetup.Shot(cam, "rider_r4_5_drone", new Vector3(4f, 18f, 22f), new Vector3(8f, 0f, 2f));
        HanoiSetup.Shot(cam, "rider_r4_7_traffic", new Vector3(10f, 1.8f, 12f), new Vector3(14f, 0.9f, 2.5f));
        var groups = Object.FindObjectsByType<LODGroup>(FindObjectsSortMode.None).Where(g => g.name.Contains("_forceLOD")).ToArray();
        foreach (var g in groups) g.ForceLOD(int.Parse(g.name.Substring(g.name.Length - 1)));
        HanoiSetup.Shot(cam, "rider_r4_6_lods_rig", new Vector3(202.8f, 1.5f, 194f), new Vector3(202.8f, 0.9f, 200f));
        foreach (var g in groups) g.ForceLOD(-1);
        // T2: lean / steer (Lean_0 upright, 1 right 25 deg, 2 left 25 deg, 3 parking steer 12 deg)
        HanoiSetup.Shot(cam, "traffic_t2_1_front", new Vector3(303.3f, 1.3f, 207f), new Vector3(303.3f, 0.8f, 200f));
        HanoiSetup.Shot(cam, "traffic_t2_2_rear", new Vector3(303.3f, 1.6f, 193.5f), new Vector3(303.3f, 0.8f, 200f));
        HanoiSetup.Shot(cam, "traffic_t2_3_hands", new Vector3(306.6f, 2.6f, 201.2f), new Vector3(306.6f, 0.9f, 200.2f));
        SteerShots(cam);
        Debug.Log($"[Riders] shots in {HanoiSetup.ShotsDir}");
    }

    static readonly float[] SweepFractions = { -1f, -0.5f, 0f, 0.5f, 1f };   // of the steering lock
    static Vector3 SweepPos(int row, int k) => new Vector3(400f + row * 20f + k * 3f, 0f, 200f);

    /// CHAOS B4: the steering sweep from the front-right 3/4 (like Ref photo) and from above, LOD0 and LOD1 rows.
    [MenuItem("Hanoi/Dev/Riders/Capture Steering Shots")]
    public static void SteerShots() => SteerShots(Camera.main);

    static void SteerShots(Camera cam)
    {
        if (EditorSceneManager.GetActiveScene().path != GalleryScene)
            EditorSceneManager.OpenScene(GalleryScene);
        if (cam == null) cam = Camera.main;
        EditorSettings.asyncShaderCompilation = false;
        var lods = new System.Collections.Generic.List<LODGroup>();
        foreach (var mr in Object.FindObjectsByType<MotoRig>())
        {
            if (!mr.name.StartsWith("Steer_")) continue;
            int row = mr.name[6] - '0', k = mr.name[8] - '0';
            mr.FindRiders();
            mr.Drive(0f, SweepFractions[k] * mr.maxSteer, 0f);   // not saved with the scene: set before every shot
            var lg = mr.GetComponentsInChildren<LODGroup>().FirstOrDefault(g => g.name.StartsWith("Rider_forceLOD"));
            if (lg != null) { lg.ForceLOD(row); lods.Add(lg); }
        }
        // one tile per bike (vat_{row}_{view}_{k}): front-right 3/4 like the reference photo, and from above
        for (int row = 0; row < 2; row++)
            for (int k = 0; k < SweepFractions.Length; k++)
            {
                var b = SweepPos(row, k);
                HanoiSetup.ShotSized(cam, $"vat_{row}_34_{k}", b + new Vector3(1.75f, 1.55f, 2.45f), b + new Vector3(0f, 0.78f, 0.15f), 640, 640);
                HanoiSetup.ShotSized(cam, $"vat_{row}_top_{k}", b + new Vector3(0f, 3.4f, 0.02f), b + new Vector3(0f, 0.6f, 0f), 640, 640);
            }
        // CHAOS foot down: the same sweep with the left foot on the ground (speed 0; outside Play mode the foot snaps),
        // from the front-left 3/4 and low from behind on the left (vat_{row}_foot34_{k} / vat_{row}_footrear_{k})
        var sweep = Object.FindObjectsByType<MotoRig>().Where(m => m.name.StartsWith("Steer_")).ToArray();
        foreach (var mr in sweep) mr.Drive(0f, SweepFractions[mr.name[8] - '0'] * mr.maxSteer, 0f, 0f);
        for (int row = 0; row < 2; row++)
            for (int k = 0; k < SweepFractions.Length; k++)
            {
                var b = SweepPos(row, k);
                HanoiSetup.ShotSized(cam, $"vat_{row}_foot34_{k}", b + new Vector3(-1.9f, 1.3f, 2.4f), b + new Vector3(-0.1f, 0.6f, 0.1f), 640, 640);
                HanoiSetup.ShotSized(cam, $"vat_{row}_footrear_{k}", b + new Vector3(-0.9f, 0.6f, -2.9f), b + new Vector3(-0.15f, 0.35f, 0f), 640, 640);
            }
        foreach (var mr in sweep) mr.Drive(0f, SweepFractions[mr.name[8] - '0'] * mr.maxSteer, 0f);
        foreach (var lg in lods) lg.ForceLOD(-1);
    }

    /// The VAT applied on the CPU (texture rows, like the shader) must keep the hand vertices on a point carried by
    /// the turned handlebar: catches axis / sign mismatches between Blender and Unity.
    static void CheckVatGrips()
    {
        var pos = AssetDatabase.LoadAssetAtPath<Texture2D>(VatPosAsset);
        var mat = LoadMaterial(0, 0);
        if (pos == null || mat == null || !mat.IsKeywordEnabled("_VAT")) { Debug.LogWarning("[Riders] VAT check skipped: VAT off"); return; }
        var go = (GameObject)PrefabUtility.InstantiatePrefab(HanoiMotos.LoadPrefab("SM_Moto_SH_Rig"));
        var mr = go.GetComponent<MotoRig>();
        var rider = Ride(go.transform, 0, 0);
        int frames = Mathf.RoundToInt(mat.GetFloat("_VatFrames"));               // steering frames per foot set
        int sets = Mathf.Max(1, Mathf.RoundToInt(mat.GetFloat("_VatSets")));
        float lockDeg = mat.GetFloat("_VatLock");
        // outside Play mode MotoRig snaps the foot: speed 0 = foot down (bike leaned onto it), default = feet up
        float SpeedOf(int set) => set == 0 ? float.PositiveInfinity : 0f;
        Vector3 Delta(Vector2 uvId, int row)
        {
            int id = Mathf.RoundToInt(uvId.x) + 1024 * Mathf.RoundToInt(uvId.y);
            var c = pos.GetPixel(id, row);
            return new Vector3(c.r, c.g, c.b);
        }
        var msg = new System.Text.StringBuilder("[Riders] VAT grip check (hand vertices vs a point on the turned grip, m):");
        foreach (var mf in rider.GetComponentsInChildren<MeshFilter>())
        {
            var m = mf.sharedMesh;
            var uv = new System.Collections.Generic.List<Vector2>();
            m.GetUVs(1, uv);
            var vs = m.vertices;
            foreach (float side in new[] { -1f, 1f })
            {
                // the grip: the rest-pose vertex of this LOD nearest to the grip anchor (x = +-0.32, rider's hands)
                var grip = new Vector3(0.32f * side, 0.988f, 0.197f);
                var sel = Enumerable.Range(0, vs.Length).Where(i => Vector3.Distance(vs[i], grip) < 0.05f).ToArray();
                if (sel.Length == 0) { msg.Append($" {m.name} {(side > 0 ? "R" : "L")}: no vertex near the grip;"); continue; }
                foreach (int set in sets > 1 ? new[] { 0, sets - 1 } : new[] { 0 })
                    foreach (float frac in new[] { -1f, 1f })
                    {
                        // the straight frame of this set (foot set: bike leaned) carried by the handlebar
                        mr.Drive(0f, 0f, 0f, SpeedOf(set));
                        float worst = 0f;
                        int f = set * frames + (frac < 0 ? 0 : frames - 1), mid = set * frames + frames / 2;
                        var local = new Vector3[sel.Length];
                        for (int j = 0; j < sel.Length; j++)
                            local[j] = mr.steer.InverseTransformPoint(mr.lean.TransformPoint(vs[sel[j]] + Delta(uv[sel[j]], mid)));
                        mr.Drive(0f, frac * lockDeg, 0f, SpeedOf(set));
                        for (int j = 0; j < sel.Length; j++)
                        {
                            int i = sel[j];
                            var moved = mr.lean.TransformPoint(vs[i] + Delta(uv[i], f));
                            var want = mr.steer.TransformPoint(local[j]);
                            worst = Mathf.Max(worst, Vector3.Distance(moved, want));
                        }
                        msg.Append($" {m.name.Substring(m.name.Length - 4)} {(side > 0 ? "R" : "L")}{(set > 0 ? " foot" : "")} " +
                                   $"{frac * lockDeg:+0;-0} deg: {worst:F3} ({sel.Length} v);");
                    }
            }
        }
        Debug.Log(msg.Append(" (< 0.02 ok)").ToString());
        if (sets > 1)
        {
            // foot down: lowest left-leg vertex on the ground (bike leaned by MotoRig.footLean), right foot unmoved
            var foot = new System.Text.StringBuilder($"[Riders] VAT foot check (foot weight 1, lean {mr.footLean:F1} deg; " +
                                                     "lowest left shoe vertex above the ground / right leg moved, m):");
            foreach (var mf in rider.GetComponentsInChildren<MeshFilter>())
            {
                var m = mf.sharedMesh;
                var uv = new System.Collections.Generic.List<Vector2>();
                m.GetUVs(1, uv);
                var vs = m.vertices;
                foreach (float frac in new[] { -1f, 0f, 1f })
                {
                    mr.Drive(0f, frac * lockDeg, 0f, 0f);
                    int f = (sets - 1) * frames + Mathf.RoundToInt((frac * 0.5f + 0.5f) * (frames - 1));
                    float low = float.MaxValue, rightMoved = 0f;
                    for (int i = 0; i < vs.Length; i++)
                    {
                        if (vs[i].y > 0.45f || Mathf.Abs(vs[i].x) < 0.03f) continue;
                        var d = Delta(uv[i], f);
                        if (vs[i].x < 0f) low = Mathf.Min(low, mr.lean.TransformPoint(vs[i] + d).y - go.transform.position.y);
                        else rightMoved = Mathf.Max(rightMoved, d.magnitude);
                    }
                    foot.Append($" {m.name.Substring(m.name.Length - 4)} {frac * lockDeg:+0;-0} deg: {low:F3} / {rightMoved:F3};");
                }
            }
            mr.Drive(0f, 0f, 0f);
            Debug.Log(foot.Append(" (|ground| < 0.01, right < 0.01 ok)").ToString());
        }
        Object.DestroyImmediate(go);
    }

    /// Rolling forward (+z) must move the top of each wheel forward; leaning right must move the head to +x.
    static void CheckWheelSpin()
    {
        var go = (GameObject)PrefabUtility.InstantiatePrefab(HanoiMotos.LoadPrefab("SM_Moto_SH_Rig"));
        var mr = go.GetComponent<MotoRig>();
        Ride(go.transform, 0, 0);
        Vector3 TopF() => mr.wheelF.TransformPoint(Vector3.up * mr.wheelRadiusF);
        Vector3 TopR() => mr.wheelR.TransformPoint(Vector3.up * mr.wheelRadiusR);
        var head0 = go.GetComponentsInChildren<Renderer>().First(r => r.name.Contains("Rider")).bounds.max;
        var f0 = TopF(); var r0 = TopR();
        mr.Drive(0.05f, 0f, 0f);
        var f1 = TopF(); var r1 = TopR();
        mr.Drive(0f, 0f, 20f);
        var head1 = go.GetComponentsInChildren<Renderer>().First(r => r.name.Contains("Rider")).bounds.max;
        mr.Drive(0f, 10f, 0f);
        var nose = mr.wheelF.position + mr.wheelF.forward;          // wheel forward after steering right
        Debug.Log($"[Riders] T2 check: wheel tops move forward F {f1.z - f0.z:+0.000;-0.000} R {r1.z - r0.z:+0.000;-0.000} m " +
                  $"(both > 0 ok); lean right 20 deg moves the rider's top x {head1.x - head0.x:+0.00;-0.00} m (> 0 ok); " +
                  $"steer right 10 deg turns the front wheel to x {nose.x - mr.wheelF.position.x:+0.00;-0.00} (> 0 ok)");
        Object.DestroyImmediate(go);
    }

    /// CHAOS foot down check (batch: -executeMethod HanoiRiders.RunFootBatch): rider import with the VAT, wheel / grip /
    /// foot checks, the steering + foot sweep shots in the existing gallery scene and a queue of the hust_tdn traffic.
    /// Nothing is saved but the rider assets of ImportRiders (no scene).
    public static void RunFootBatch()
    {
        ImportRiders();
        CheckWheelSpin();
        CheckVatGrips();
        EditorSceneManager.OpenScene(GalleryScene, OpenSceneMode.Single);
        SteerShots(Camera.main);
        FootTrafficShots();
    }

    /// hust_tdn traffic run a few minutes (edit mode: the foot snaps to the speed), then the stopped bike with the most
    /// stopped bikes around it (a queue) from the left (the foot side), from behind and from above: foot_queue_*.
    /// Logs how many bikes show the foot as their speed says (down below MotoRig.footDownBelow, up above footUpAbove).
    [MenuItem("Hanoi/Dev/Riders/Foot Down Traffic Shots (hust_tdn)")]
    public static void FootTrafficShots() => CityTarget.With(CityTarget.Area("hust_tdn"), () =>
    {
        if (Application.isPlaying) { Debug.LogWarning("[Riders] foot shots: stop Play mode first"); return; }
        TrafficBuilder.OpenInTarget();
        EditorSettings.asyncShaderCompilation = false;
        var sys = Object.FindAnyObjectByType<TrafficSystem>();
        if (sys == null) { Debug.LogWarning("[Riders] foot shots: no TrafficSystem in hust_tdn"); return; }
        var roster = AssetDatabase.LoadAssetAtPath<TrafficRoster>(CityTarget.Dir + "/Roster.asset");
        if (roster != null) sys.roster = roster;                 // in memory only
        sys.seed = 7;
        sys.measure = false;
        sys.Init();
        sys.Simulate(6f * 60f, 0.05f);
        int pick = -1, most = 0;
        for (int t = 0; t < 40 && most < 4; t++)
        {
            var stopped = new System.Collections.Generic.List<(int i, Vector3 p)>();
            for (int i = 0; i < sys.VehicleCount; i++)
                if (sys.GetInfo(i, out var inf) && inf.active && !inf.car && inf.speed < 0.3f) stopped.Add((i, inf.pos));
            foreach (var s in stopped)
            {
                int n = stopped.Count(o => (o.p - s.p).sqrMagnitude < 25f);
                if (n > most) { most = n; pick = s.i; }
            }
            if (most < 4) sys.Simulate(5f, 0.05f);
        }
        sys.Pose();
        // foot vs speed over every active bike (the MotoRig nearest to the vehicle's position)
        var rigs = Object.FindObjectsByType<MotoRig>(FindObjectsSortMode.None).Where(m => m.isActiveAndEnabled).ToArray();
        int slow = 0, slowDown = 0, fast = 0, fastUp = 0, mid = 0;
        MotoRig pickRig = null;
        for (int i = 0; i < sys.VehicleCount; i++)
        {
            if (!sys.GetInfo(i, out var inf) || !inf.active || inf.car) continue;
            MotoRig best = null;
            float bd = 0.25f;
            foreach (var m in rigs)
            {
                float d = (m.transform.position - inf.pos).sqrMagnitude;
                if (d < bd) { bd = d; best = m; }
            }
            if (best == null) continue;
            if (i == pick) pickRig = best;
            if (inf.speed < best.footDownBelow) { slow++; if (best.FootWeight > 0.99f) slowDown++; }
            else if (inf.speed > best.footUpAbove) { fast++; if (best.FootWeight < 0.01f) fastUp++; }
            else mid++;
        }
        Debug.Log($"[Riders] foot in traffic: {slow} bikes below {(rigs.Length > 0 ? rigs[0].footDownBelow : 0f):F1} m/s, {slowDown} " +
                  $"with the foot down; {fast} above {(rigs.Length > 0 ? rigs[0].footUpAbove : 0f):F1} m/s, {fastUp} with the feet " +
                  $"up; {mid} in between (hysteresis)");
        if (pick < 0 || !sys.GetInfo(pick, out var q)) { Debug.LogWarning("[Riders] foot shots: no stopped bike found"); return; }
        var f = new Vector3(q.fwd.x, 0f, q.fwd.z).normalized;
        var right = new Vector3(f.z, 0f, -f.x);
        var cam = Camera.main;
        if (cam == null) cam = new GameObject("FootCam").AddComponent<Camera>();
        cam.nearClipPlane = 0.05f; cam.farClipPlane = 2000f; cam.fieldOfView = 50f;
        var p = q.pos;
        HanoiSetup.ShotSized(cam, "foot_queue_1_left", p - right * 3.4f + f * 1.6f + Vector3.up * 1.3f, p + Vector3.up * 0.5f, 1200, 800);
        HanoiSetup.ShotSized(cam, "foot_queue_2_leftlow", p - right * 2.2f - f * 0.6f + Vector3.up * 0.55f, p - right * 0.3f + Vector3.up * 0.35f, 1200, 800);
        HanoiSetup.ShotSized(cam, "foot_queue_3_chase", p - f * 7f - right * 1.5f + Vector3.up * 2.6f, p + f * 2f + Vector3.up * 0.6f, 1200, 800);
        HanoiSetup.ShotSized(cam, "foot_queue_4_top", p + Vector3.up * 14f + f * 0.1f, p, 1000, 1000);
        Debug.Log($"[Riders] foot shots around bike {pick} at {p:F1} ({most} stopped bikes within 5 m), foot weight " +
                  $"{(pickRig != null ? pickRig.FootWeight : -1f):F2}, in {HanoiSetup.ShotsDir}");
    });

    public static void RunBatch()
    {
        ImportRiders();
        BuildGallery();
    }

    /// CHAOS B1-B4: bike rig (steering lock) + riders with the VAT + gallery, steering sweep and shots.
    public static void RunVatBatch()
    {
        HanoiMotos.ImportMotos();
        RunBatch();
    }
}
