using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Unity tags of the map objects (see docs/map-objects-tags.md): one tag per kind of object, so whoever takes over a
/// generated area can find what is what (FindGameObjectsWithTag, filters) before adding detail objects.
/// TagScene tags by the structure of the scene (the root an object hangs under) and is called at the end of
/// CityPlacer.Run (chunk scenes + main scene), ChunkBuilder.Run (HLOD), FlyoverBuilder.Build and TrafficBuilder, so every
/// area of the City Generator comes out tagged. Only objects still "Untagged" are touched: a tag set by hand stays.
/// Menus Hanoi/Dev/Tags/... tag scenes that already exist; batch: -executeMethod MapTags.RunBatch -area &lt;slug&gt; | -main | -flyovertest.
/// </summary>
public static class MapTags
{
    public const string Building = "Building", BuildingTower = "BuildingTower";
    public const string Road = "Road", Sidewalk = "Sidewalk", BlockGround = "BlockGround", Green = "Green", Water = "Water";
    public const string Tree = "Tree", StreetProp = "StreetProp", ParkedMoto = "ParkedMoto", ParkedCar = "ParkedCar";
    public const string Flyover = "Flyover", MetroViaduct = "MetroViaduct", Planter = "Planter";
    public const string TrafficVehicle = "TrafficVehicle", HLOD = "HLOD";

    public static readonly string[] All =
    {
        Building, BuildingTower, Road, Sidewalk, BlockGround, Green, Water, Tree, StreetProp, ParkedMoto, ParkedCar,
        Flyover, MetroViaduct, Planter, TrafficVehicle, HLOD,
    };

    /// Declares the tags in the TagManager (a tag must exist before an object can use it).
    public static void EnsureTags()
    {
        var have = new HashSet<string>(InternalEditorUtility.tags);
        foreach (var t in All)
            if (have.Add(t)) InternalEditorUtility.AddTag(t);
    }

    // ------------------------------------------------------------------ what gets which tag
    static void Each(Scene scene, Action<GameObject, string> visit)
    {
        foreach (var root in scene.GetRootGameObjects())
        {
            switch (root.name)
            {
                case "Buildings":
                    foreach (Transform c in root.transform)
                    {
                        var v = c.GetComponent<BuildingVariant>();
                        visit(c.gameObject, (v != null && v.type == "tower") || c.name.StartsWith("Poly_") ? BuildingTower : Building);
                    }
                    break;
                case "Trees": case "TreesManual": Children(root, Tree, visit); break;
                case "Motos": case "MotosManual": Children(root, ParkedMoto, visit); break;
                case "Props": case "PropsManual": Children(root, StreetProp, visit); break;
                case "Ground":
                    foreach (Transform c in root.transform)
                    {
                        string n = c.name;
                        string tag = n.EndsWith("_Road") ? Road : n.EndsWith("_Sidewalk") || n.EndsWith("_Kerb") ? Sidewalk
                                   : n.EndsWith("_Green") ? Green : n.EndsWith("_Water") ? Water : null;
                        if (tag != null) visit(c.gameObject, tag);
                    }
                    break;
                case "BlockGround": visit(root, BlockGround); break;
                case "HLOD": Children(root, HLOD, visit); break;
                case "Flyovers":
                    foreach (var t in root.GetComponentsInChildren<Transform>(true)) visit(t.gameObject, Flyover);
                    break;
                case "Traffic":                                   // pooled bikes + cars of TrafficBuilder
                    var pool = root.transform.Find("Pool");
                    if (pool != null) Children(pool.gameObject, TrafficVehicle, visit);
                    var signals = root.transform.Find("Signals");    // traffic light poles
                    if (signals != null) Children(signals.gameObject, StreetProp, visit);
                    break;
            }
        }
    }

    static void Children(GameObject parent, string tag, Action<GameObject, string> visit)
    {
        foreach (Transform c in parent.transform) visit(c.gameObject, tag);
    }

    /// Tags the objects of a scene that are still Untagged; returns how many were changed. `counts` (optional) gets
    /// the number of objects per tag, changed or not.
    public static int TagScene(Scene scene, Dictionary<string, int> counts = null)
    {
        EnsureTags();
        int changed = 0;
        Each(scene, (go, tag) =>
        {
            if (counts != null) counts[tag] = counts.TryGetValue(tag, out int n) ? n + 1 : 1;
            if (!go.CompareTag("Untagged")) return;
            go.tag = tag;
            changed++;
        });
        if (changed > 0) EditorSceneManager.MarkSceneDirty(scene);
        return changed;
    }

    // ------------------------------------------------------------------ existing scenes
    /// Opens every scene of a target (chunks, main, flyovers, traffic), tags it and saves what changed.
    public static Dictionary<string, int> TagTarget(CityTarget.T target)
    {
        var counts = new Dictionary<string, int>();
        int changed = 0, scenes = 0;
        CityTarget.With(target, () =>
        {
            var paths = new List<string>();
            string dir = Path.Combine(HanoiSetup.ProjectDir, CityTarget.ChunkDir);
            if (Directory.Exists(dir))
                paths.AddRange(Directory.GetFiles(dir, "*.unity").Select(f => CityTarget.ChunkDir + "/" + Path.GetFileName(f)).OrderBy(p => p));
            paths.Add(CityTarget.MainScene);
            paths.Add(FlyoverBuilder.ScenePath);
            if (target == CityTarget.FlyoverTest) paths.Add(TrafficBuilder.ScenePath);
            foreach (var p in paths)
            {
                if (!File.Exists(Path.Combine(HanoiSetup.ProjectDir, p))) continue;
                var scene = EditorSceneManager.OpenScene(p, OpenSceneMode.Single);
                int n = TagScene(scene, counts);
                scenes++;
                if (n > 0) { EditorSceneManager.SaveScene(scene); changed += n; }
            }
        });
        Debug.Log($"[Tags] {target.name}: {scenes} scenes, {changed} objects newly tagged; per tag: " +
                  string.Join(", ", counts.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key} {kv.Value}")));
        return counts;
    }

    [MenuItem("Hanoi/Dev/Tags/Tag all areas (Assets/Hanoi/Areas)")]
    public static void TagAreas()
    {
        string root = Path.Combine(HanoiSetup.ProjectDir, "Assets/Hanoi/Areas");
        if (!Directory.Exists(root)) return;
        foreach (var d in Directory.GetDirectories(root)) TagTarget(CityTarget.Area(Path.GetFileName(d)));
    }

    [MenuItem("Hanoi/Dev/Tags/Tag main map")]
    public static void TagMain() => TagTarget(CityTarget.Main);

    [MenuItem("Hanoi/Dev/Tags/Tag Flyover Test area")]
    public static void TagFlyoverTest() => TagTarget(CityTarget.FlyoverTest);

    [MenuItem("Hanoi/Dev/Tags/Declare tags only")]
    public static void DeclareTags() => EnsureTags();

    public static void RunBatch()
    {
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, "-area");
        if (i >= 0) TagTarget(CityTarget.Area(args[i + 1]));
        else if (Array.IndexOf(args, "-main") >= 0) TagMain();
        else if (Array.IndexOf(args, "-flyovertest") >= 0) TagFlyoverTest();
        else TagAreas();
    }
}
