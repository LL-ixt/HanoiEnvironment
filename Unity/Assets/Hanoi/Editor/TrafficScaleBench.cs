using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Profiling;
using Debug = UnityEngine.Debug;

/// <summary>
/// How far the traffic scales on one PC (user 2026-11-18: 1k .. 10k vehicles at once, measure before deciding). The lanes of
/// Thanh Xuân (Map/out_tx_bench/city.json, made with
///   python Map/osm_pipeline.py Map/raw/thanhxuan.osm --out Map/out_tx_bench --no-trees --no-motos --no-props)
/// replace the lanes of the HUST traffic scene in memory; its pool, materials and behaviour are reused. Random traffic, every
/// chaos rule on, the count kept up by placing vehicles again every second (outside the timing), nothing saved.
/// Per count: time + memory to grow the pool, Init / Populate time, then after a warm-up the ms per Step split in its parts,
/// ms of Pose (moving the GameObjects) and ms to render the vehicles (no city) from a street camera and a high camera, CPU only
/// and until the GPU is done. Results: Unity_logs/scale_bench.txt (appended) and the Console ([Scale]).
/// Not measured: people with routes (Plan SPREAD fields / new ways only run with a roster).
/// Batch: -executeMethod TrafficScaleBench.RunBatch [-benchCounts 1000,2000,5000,10000] [-benchSeconds 60]
/// </summary>
public static class TrafficScaleBench
{
    const string Area = "tx_bench", Gate = "hust_tdn";
    const float Dt = 0.05f, Warmup = 20f, CarShare = 0.15f;
    const int Frames = 10, W = 1920, H = 1080;

    [MenuItem("Hanoi/Dev/Traffic test/Scale Bench (Thanh Xuân 1k-10k)")]
    public static void Run()
    {
        if (Application.isPlaying) { Debug.LogWarning("[Scale] stop Play mode first"); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        var setup = EditorSceneManager.GetSceneManagerSetup();
        try { Bench(new[] { 1000, 2000, 5000, 10000 }, 60f); }
        finally
        {
            EditorUtility.ClearProgressBar();
            if (setup.Length > 0) EditorSceneManager.RestoreSceneManagerSetup(setup);   // the scenes as they were (the pool copies were never saved)
        }
    }

    public static void RunBatch()
    {
        var counts = Arg("-benchCounts", "1000,2000,5000,10000").Split(',').Select(int.Parse).ToArray();
        Bench(counts, float.Parse(Arg("-benchSeconds", "60"), CultureInfo.InvariantCulture));
    }

    static void Bench(int[] counts, float seconds)
    {
        string json = Path.GetFullPath(Path.Combine(HanoiSetup.ProjectDir, "../Map/out_" + Area + "/city.json"));
        if (!File.Exists(json)) { Debug.LogError($"[Scale] {json} missing: run the pipeline first (see TrafficScaleBench)"); return; }
        EditorSettings.asyncShaderCompilation = false;
        var log = new StringBuilder();
        System.Action<string> Out = s => { log.AppendLine(s); Debug.Log("[Scale] " + s); };

        EditorSceneManager.OpenScene(CityTarget.Area(Gate).dir + "/Traffic.unity", OpenSceneMode.Single);
        var sys = Object.FindAnyObjectByType<TrafficSystem>();
        var sw = Stopwatch.StartNew();
        TrafficNet net = null;
        CityTarget.With(CityTarget.Area(Area), () => net = TrafficBuilder.LoadNet());
        double loadS = sw.Elapsed.TotalSeconds;
        sys.net = net;
        sys.roster = null;                 // random traffic
        sys.poles.Clear();                 // the HUST poles mean nothing here (the lanes keep the Thanh Xuân lights)
        sys.measure = false;               // as in Play
        sys.fillQueue = sys.fillOncoming = false;
        sys.carShare = CarShare;
        sys.spawnInterval = new Vector2(0.02f, 0.05f);
        float km = 0f, area = 0f;
        int roadLanes = 0;
        foreach (var l in net.lanes) if (!l.link) { roadLanes++; km += l.Length / 1000f; area += l.Length * l.width; }
        Out($"==== {System.DateTime.Now:yyyy-MM-dd HH:mm} {(Application.isBatchMode ? "batch" : "editor")}, code optimization {UnityEditor.Compilation.CompilationPipeline.codeOptimization}, " +
            $"{SystemInfo.processorType} ({SystemInfo.processorCount} threads), {SystemInfo.graphicsDeviceName}");
        Out($"Thanh Xuân lanes: {roadLanes} road lanes + {net.lanes.Count - roadLanes} junction links, {km:F1} km, {area / 1e6f:F2} km2 of lanes " +
            $"(10k vehicles = {10000f / area:F3} per m2), loaded in {loadS:F1} s; pool before: {sys.slots.Count}");

        var sun = new GameObject("BenchSun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.shadows = LightShadows.Soft;
        sun.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
        var cam = new GameObject("BenchCam").AddComponent<Camera>();
        cam.enabled = false;
        cam.farClipPlane = 2000f;
        var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 1 };
        var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        cam.targetTexture = rt;

        var stepMs = new List<float>();
        foreach (int count in counts)
        {
            Progress($"{count} vehicles: pool", 0f);
            System.GC.Collect();
            long mem0 = Profiler.GetTotalAllocatedMemoryLong(), gc0 = System.GC.GetTotalMemory(true);
            sw.Restart();
            int added = sys.GrowPool(count, Mathf.CeilToInt(count * CarShare) + 20);
            double growS = sw.Elapsed.TotalSeconds;
            System.GC.Collect();
            long mem1 = Profiler.GetTotalAllocatedMemoryLong(), gc1 = System.GC.GetTotalMemory(true);
            sys.targetCount = count;
            sw.Restart();
            sys.Init();
            double initS = sw.Elapsed.TotalSeconds;
            sw.Restart();
            sys.Populate(count, 6f);
            double popS = sw.Elapsed.TotalSeconds;
            int placed = sys.ActiveCount;

            Progress($"{count} vehicles: warm-up", 0.1f);
            for (float t = 0f; t < Warmup; t += Dt) { sys.Step(Dt); if (Mathf.Repeat(t, 1f) < Dt) TopUp(sys, count); }

            System.Array.Clear(sys.phaseMs, 0, sys.phaseMs.Length);
            sys.profile = true;
            stepMs.Clear();
            double activeSum = 0, carSum = 0, kmhSum = 0;
            int samples = 0;
            for (float t = 0f; t < seconds; t += Dt)
            {
                long t0 = Stopwatch.GetTimestamp();
                sys.Step(Dt);
                stepMs.Add((float)((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency));
                if (Mathf.Repeat(t, 1f) < Dt)
                {
                    activeSum += sys.ActiveCount; carSum += sys.ActiveCars; kmhSum += sys.CurrentKmh; samples++;
                    sys.profile = false;
                    TopUp(sys, count);                            // not timed
                    sys.profile = true;
                    Progress($"{count} vehicles: {t:F0}/{seconds:F0} s", 0.1f + 0.7f * t / seconds);
                }
            }
            sys.profile = false;
            int n = stepMs.Count;
            stepMs.Sort();
            float avg = stepMs.Average(), p95 = stepMs[(int)(0.95f * (n - 1))], max = stepMs[n - 1];
            string parts = string.Join(" / ", Enumerable.Range(0, TrafficSystem.PhaseNames.Length)
                .Select(k => $"{TrafficSystem.PhaseNames[k]} {sys.phaseMs[k] / n:F2}"));

            Progress($"{count} vehicles: pose + render", 0.85f);
            sys.Pose();
            sw.Restart();
            for (int i = 0; i < Frames; i++) sys.Pose();
            double poseMs = sw.Elapsed.TotalMilliseconds / Frames;
            var views = Views(sys);
            var render = new StringBuilder();
            double streetDone = 0;
            foreach (var v in views)
            {
                cam.transform.SetPositionAndRotation(v.pos, Quaternion.LookRotation(v.target - v.pos));
                for (int i = 0; i < 3; i++) cam.Render();                         // warm-up: LOD, shadows, shaders
                Sync(rt, tex);
                double cpu = 0;
                sw.Restart();
                for (int i = 0; i < Frames; i++)
                {
                    long t0 = Stopwatch.GetTimestamp();
                    cam.Render();
                    cpu += (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                }
                Sync(rt, tex);
                double all = sw.Elapsed.TotalMilliseconds / Frames;
                if (v.name == "street") streetDone = all;
                render.Append($"{v.name} cpu {cpu / Frames:F1} / done {all:F1} ms; ");
                HanoiSetup.ShotWith(cam, $"scale_{count}_{v.name}", rt);
            }
            float active = (float)(activeSum / samples);
            Out($"N={count}: placed {placed}, active avg {active:F0} ({carSum / samples:F0} cars), avg {kmhSum / samples:F1} km/h | pool +{added} in {growS:F1} s, " +
                $"memory +{(mem1 - mem0) / 1048576f:F0} MB native / +{(gc1 - gc0) / 1048576f:F0} MB managed, Init {initS:F1} s, Populate {popS:F1} s");
            Out($"   Step avg {avg:F2} ms (p95 {p95:F2}, max {max:F1}) = {parts} | {avg / Mathf.Max(active, 1f) * 1000f:F2} us per vehicle");
            Out($"   Pose {poseMs:F2} ms | render {render}");
            Out($"   frame estimate (1 Step + Pose + street render done): {avg + poseMs + streetDone:F1} ms");
        }
        Object.DestroyImmediate(rt);
        string file = Path.Combine(HanoiSetup.ProjectDir, "../Unity_logs/scale_bench.txt");
        File.AppendAllText(file, log.ToString());
        Debug.Log($"[Scale] written to {Path.GetFullPath(file)}");
    }

    struct View { public string name; public Vector3 pos, target; }

    /// A street camera (3 m up, looking along the road) and a high camera (150 m up, 50 deg down) at the busiest 50 m cell.
    static List<View> Views(TrafficSystem sys)
    {
        var all = sys.ActivePositions(false);
        var cells = new Dictionary<Vector2Int, int>();
        foreach (var (p, _) in all)
        {
            var c = new Vector2Int(Mathf.FloorToInt(p.x / 50f), Mathf.FloorToInt(p.z / 50f));
            cells.TryGetValue(c, out int k);
            cells[c] = k + 1;
        }
        var best = cells.OrderByDescending(kv => kv.Value).First().Key;
        var centre = new Vector3((best.x + 0.5f) * 50f, 0f, (best.y + 0.5f) * 50f);
        var near = all.OrderBy(x => (x.pos - centre).sqrMagnitude).First();
        var fwd = new Vector3(near.fwd.x, 0f, near.fwd.z).normalized;
        var street = near.pos - fwd * 6f + Vector3.up * 3f;
        return new List<View>
        {
            new View { name = "street", pos = street, target = street + fwd * 20f - Vector3.up * 1f },
            new View { name = "high", pos = centre + new Vector3(0f, 150f, -125f), target = centre },
        };
    }

    /// Back up to the count with vehicles placed anywhere (those that left at the map edge are replaced at once).
    static void TopUp(TrafficSystem sys, int count)
    {
        int missing = count - sys.ActiveCount;
        if (missing > count / 50) sys.Populate(missing, 6f);
    }

    static void Sync(RenderTexture rt, Texture2D tex)
    {
        RenderTexture.active = rt;
        tex.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
        RenderTexture.active = null;
    }

    static void Progress(string what, float f)
    {
        if (!Application.isBatchMode) EditorUtility.DisplayProgressBar("Scale bench", what, f);
    }

    static string Arg(string name, string fallback)
    {
        var args = System.Environment.GetCommandLineArgs();
        int i = System.Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
    }
}
