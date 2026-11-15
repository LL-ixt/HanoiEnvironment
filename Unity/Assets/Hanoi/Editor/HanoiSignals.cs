using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Traffic light from Blender (Export/Signals: build_signal.py -> SM_TrafficLight.fbx, 3 LODs, 7 material slots) as a prefab
/// with a LODGroup and a TrafficSignal. Materials (URP/Lit): M_SigBody / M_SigGrey, and for each lamp colour an Off and an
/// On (emissive, blooms) variant shared by all poles. Menu "Hanoi/Signals/Import Signal", batch -executeMethod HanoiSignals.RunBatch.
/// Model: "City Traffic Light" by ghhhpoka, CC-BY 4.0 (Export/Signals/CREDIT.txt).
/// </summary>
public static class HanoiSignals
{
    const string Root = "Assets/Hanoi/Signals";
    const string ModelPath = Root + "/Models/SM_TrafficLight.fbx";
    public const string PrefabPath = Root + "/Prefabs/SM_TrafficLight.prefab";
    // LODGroup heights of the 5.8 m pole: LOD1 from ~170 m, LOD2 from ~450 m, culled beyond ~900 m
    static readonly float[] LodHeights = { 0.08f, 0.025f, 0.008f, 0.004f };
    // lamp order = TrafficSignal.lampOn: vehicle red, yellow, green, pedestrian red, pedestrian green
    static readonly string[] LampSlots = { "SIG_VR", "SIG_VY", "SIG_VG", "SIG_PR", "SIG_PG" };
    static readonly string[] LampNames = { "Red", "Yellow", "Green", "PedRed", "PedGreen" };
    static readonly Color[] LampColours =
    {
        new Color(0.95f, 0.05f, 0.03f), new Color(1f, 0.62f, 0f), new Color(0.03f, 0.9f, 0.12f),
        new Color(0.95f, 0.05f, 0.03f), new Color(0.03f, 0.9f, 0.12f),
    };
    const float EmissionIntensity = 2.2f;

    static string ExportDir => Path.GetFullPath(Path.Combine(HanoiSetup.ProjectDir, "../Export/Signals"));

    static Color Opaque(Color c, float k) => new Color(c.r * k, c.g * k, c.b * k, 1f);

    static Material Mat(string name, Color baseColour, float smoothness, Color emission)
    {
        string path = $"{Root}/Materials/{name}.mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = name };
            AssetDatabase.CreateAsset(m, path);
        }
        m.SetColor("_BaseColor", baseColour);
        m.SetFloat("_Smoothness", smoothness);
        m.SetFloat("_Metallic", 0f);
        m.SetColor("_EmissionColor", emission);
        bool lit = emission.maxColorComponent > 0f;
        m.globalIlluminationFlags = lit ? MaterialGlobalIlluminationFlags.RealtimeEmissive : MaterialGlobalIlluminationFlags.EmissiveIsBlack;
        if (lit) m.EnableKeyword("_EMISSION"); else m.DisableKeyword("_EMISSION");
        EditorUtility.SetDirty(m);
        return m;
    }

    [MenuItem("Hanoi/Signals/Import Signal")]
    public static void ImportSignal()
    {
        foreach (var d in new[] { "Models", "Materials", "Prefabs" })
            Directory.CreateDirectory(Path.Combine(HanoiSetup.ProjectDir, Root, d));
        File.Copy(Path.Combine(ExportDir, "FBX", "SM_TrafficLight.fbx"), Path.Combine(HanoiSetup.ProjectDir, ModelPath), true);
        File.Copy(Path.Combine(ExportDir, "CREDIT.txt"), Path.Combine(HanoiSetup.ProjectDir, Root, "CREDIT.txt"), true);
        AssetDatabase.ImportAsset(ModelPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);

        var body = Mat("M_SigBody", new Color(0.05f, 0.05f, 0.055f), 0.35f, Color.black);
        var grey = Mat("M_SigGrey", new Color(0.3f, 0.3f, 0.32f), 0.4f, Color.black);
        var on = new Material[5];
        var off = new Material[5];
        // the pedestrian lamps use the same materials as the vehicle ones of that colour
        for (int i = 0; i < 5; i++)
        {
            int c = i == 3 ? 0 : i == 4 ? 2 : i;
            string n = LampNames[c];
            on[i] = Mat($"M_Sig{n}_On", Opaque(LampColours[c], 0.6f), 0.8f, LampColours[c] * EmissionIntensity);
            off[i] = Mat($"M_Sig{n}_Off", Opaque(LampColours[c], 0.12f), 0.8f, Color.black);
        }

        var imp = (ModelImporter)AssetImporter.GetAtPath(ModelPath);
        imp.importNormals = ModelImporterNormals.Import;
        imp.importTangents = ModelImporterTangents.None;
        imp.importAnimation = false; imp.importCameras = false; imp.importLights = false;
        imp.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
        imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "SIG_Body"), body);
        imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "SIG_Grey"), grey);
        for (int i = 0; i < 5; i++)
            imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), LampSlots[i]), off[i]);
        imp.SaveAndReimport();

        var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath));
        go.name = "SM_TrafficLight";
        var lg = HanoiSetup.SetupLods(go, LodHeights);
        var rends = go.GetComponentsInChildren<MeshRenderer>().OrderBy(r => r.name).ToArray();
        foreach (var r in rends) r.shadowCastingMode = ShadowCastingMode.On;
        var sig = go.AddComponent<TrafficSignal>();
        sig.renderers = rends;
        sig.lampOn = on;
        sig.lampOff = off;
        string[] expect = { "M_SigBody", "M_SigGrey", "M_SigRed_Off", "M_SigYellow_Off", "M_SigGreen_Off", "M_SigRed_Off", "M_SigGreen_Off" };
        foreach (var r in rends)
            if (!r.sharedMaterials.Select(m => m.name).SequenceEqual(expect))
                Debug.LogError($"[Signals] {r.name}: material slots {string.Join(", ", r.sharedMaterials.Select(m => m.name))} are not in the expected order (build_signal.py merges in slot order)");
        var tris = string.Join(", ", lg.GetLODs().Select((l, i) =>
            $"LOD{i} {l.renderers.Sum(r => { var m = r.GetComponent<MeshFilter>().sharedMesh; return Enumerable.Range(0, m.subMeshCount).Sum(k => (int)m.GetIndexCount(k)) / 3; })}"));
        Debug.Log($"[Signals] SM_TrafficLight: {lg.lodCount} LODs ({tris}), size {lg.size:F2} m, slots {rends[0].sharedMaterials.Length}");
        PrefabUtility.SaveAsPrefabAsset(go, PrefabPath);
        Object.DestroyImmediate(go);
        AssetDatabase.SaveAssets();
    }

    /// Shots in a throw-away scene added next to whatever is open (far away from the city, own camera and sun): the three
    /// vehicle states with the pedestrian head, and the three LODs side by side. Nothing of the open scenes is touched.
    [MenuItem("Hanoi/Signals/Gallery Shots")]
    public static void GalleryShots()
    {
        EditorSettings.asyncShaderCompilation = false;
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        var prev = EditorSceneManager.GetActiveScene();
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
        EditorSceneManager.SetActiveScene(scene);
        var o = new Vector3(50000f, 0f, 50000f);
        var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
        ground.transform.position = o;
        ground.transform.localScale = new Vector3(8f, 1f, 4f);
        var gm = HanoiSetup.MaterialAsset("M_SigGround", "Universal Render Pipeline/Lit");
        gm.SetColor("_BaseColor", new Color(0.35f, 0.35f, 0.33f));
        ground.GetComponent<Renderer>().sharedMaterial = gm;
        var sun = new GameObject("Sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
        var cam = new GameObject("Cam").AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.55f, 0.65f, 0.8f);
        cam.nearClipPlane = 0.1f;
        var states = new[] { (TrafficSignal.Light.Green, false), (TrafficSignal.Light.Yellow, false), (TrafficSignal.Light.Red, true) };
        for (int i = 0; i < 3; i++)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            go.transform.position = o + new Vector3(i * 4f, 0f, 0f);
            var s = go.GetComponent<TrafficSignal>();
            s.auto = false;
            s.SetState(states[i].Item1, states[i].Item2);
        }
        for (int lod = 0; lod < 3; lod++)          // each LOD forced
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            go.transform.position = o + new Vector3(lod * 3f, 0f, 8f);
            var s = go.GetComponent<TrafficSignal>();
            s.auto = false;
            s.SetState(TrafficSignal.Light.Green, false);
            go.GetComponent<LODGroup>().ForceLOD(lod);
        }
        HanoiSetup.Shot(cam, "sig_s2_warmup", o + new Vector3(4f, 4.8f, -9f), o + new Vector3(4f, 4.4f, 0f));   // first render of a new scene comes out empty
        HanoiSetup.Shot(cam, "sig_s2_states", o + new Vector3(4f, 4.8f, 9f), o + new Vector3(4f, 4.4f, 0f));
        HanoiSetup.Shot(cam, "sig_s2_head", o + new Vector3(1.2f, 5.1f, 3.6f), o + new Vector3(0.1f, 4.9f, 0.3f));
        HanoiSetup.Shot(cam, "sig_s2_lods", o + new Vector3(3f, 3.6f, 14.5f), o + new Vector3(3f, 3.2f, 8f));
        EditorSceneManager.SetActiveScene(prev);
        EditorSceneManager.CloseScene(scene, true);
        Debug.Log($"[Signals] shots in {HanoiSetup.ShotsDir}");
    }

    public static void RunBatch()
    {
        ImportSignal();
        GalleryShots();
    }
}
