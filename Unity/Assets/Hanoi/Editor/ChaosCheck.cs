using System.Diagnostics;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Plan CHAOS: measurements of the traffic on the HUST / Trần Đại Nghĩa area (Areas/hust_tdn, normal roster ~400
/// people) so every step can be compared with the one before. Nothing is saved (the scene keeps its own roster).
/// Batch: -executeMethod ChaosCheck.Run [-chaosTag name] [-chaosClosedLanes] [-chaosRoster Roster_1000xe] ; log lines start
/// with [Chaos].
/// </summary>
public static class ChaosCheck
{
    const string Area = "hust_tdn";
    const float Minutes = 20f, Dt = 0.05f;

    [MenuItem("Hanoi/Dev/Traffic test/Chaos Check (hust_tdn, 20 min)")]
    public static void Run() => CityTarget.With(CityTarget.Area(Area), RunInTarget);

    /// One measuring run from code (MCP): nothing saved, no pictures. minGap / headway <= 0 = what the scene has.
    public static string Measure(string rosterName, int seed, int off, bool oncoming, float minutes, float minGap, float headway)
    {
        if (Application.isPlaying) return "stop Play mode first";
        string result = "";
        CityTarget.With(CityTarget.Area(Area), () =>
        {
            TrafficBuilder.OpenInTarget();
            var sys = Object.FindAnyObjectByType<TrafficSystem>();
            var roster = AssetDatabase.LoadAssetAtPath<TrafficRoster>(CityTarget.Dir + "/" + rosterName + ".asset");
            if (roster != null) sys.roster = roster;
            sys.GrowPoolForTools();
            sys.seed = seed;
            sys.measure = true;
            sys.experimentOff = off;
            sys.fillOncoming = oncoming;
            sys.fillQueue = (off & 32) == 0 && (off & 4096) != 0;   // 4096 = with the filling up to the stop line
            if (minGap > 0f) sys.motoProfile.minGap = minGap;
            if (headway > 0f) sys.motoProfile.headway = headway;
            sys.Init();
            var sw = Stopwatch.StartNew();
            int steps = 0;
            var idle = new System.Text.StringBuilder();
            for (int m = 1; m <= minutes; m++)
            {
                for (float t = 0f; t < 60f; t += Dt) { sys.Step(Dt); steps++; }
                if (m % 5 == 0) idle.Append($" || {m} min IDLE: {sys.IdleSummary()} || DENSITY: {sys.DensitySummary()}");
            }
            result = $"seed {seed} off {off} oncoming {oncoming} gap {sys.motoProfile.minGap}/{sys.motoProfile.headway}: {sys.ScheduleSummary()}{idle} || LATERAL: {sys.LateralSummary()} || cost {sw.Elapsed.TotalMilliseconds / steps:F2} ms/step";
        });
        return result;
    }

    /// Own behaviour of a person (Scene-view card): on a copy of the normal roster (nothing saved), every 10th bike person gets
    /// an own profile capped at 12 km/h and one in 10 of those no detours; the vehicles must obey from their start, and an
    /// edit through RefreshPerson must reach a running vehicle. Batch: -executeMethod ChaosCheck.RunOwnBehaviour
    public static void RunOwnBehaviour() => CityTarget.With(CityTarget.Area(Area), () =>
    {
        if (Application.isPlaying) { Debug.LogWarning("[Chaos] stop Play mode first"); return; }
        TrafficBuilder.OpenInTarget();
        var sys = Object.FindAnyObjectByType<TrafficSystem>();
        var src = AssetDatabase.LoadAssetAtPath<TrafficRoster>(CityTarget.Dir + "/Roster.asset");
        var roster = Object.Instantiate(src);                  // in memory only
        roster.profiles.Clear();
        var slow = sys.KindProfile(false).Clone();
        slow.maxKmh = 12f;
        roster.profiles.Add(slow);
        var marked = new System.Collections.Generic.HashSet<RosterPerson>();
        for (int i = 0; i < roster.people.Count; i += 10)
            if (!roster.people[i].car) { roster.people[i].profile = 1; marked.Add(roster.people[i]); }
        var keep = sys.roster;
        sys.roster = roster;
        sys.GrowPoolForTools();
        sys.seed = 7;
        sys.measure = false;
        sys.Init();
        float maxMarked = 0f, maxOther = 0f;
        int samples = 0, edited = -1;
        RosterPerson editedP = null;
        float editT = 0f, before = 0f;
        var trace = new System.Text.StringBuilder();
        for (int step = 0; step < 12 * 60 * 20; step++)
        {
            sys.Step(Dt);
            if (step % 10 != 0) continue;
            for (int i = 0; i < sys.VehicleCount; i++)
            {
                if (!sys.GetTrip(i, out var trip) || !sys.GetInfo(i, out var inf) || inf.car) continue;
                if (trip.person == editedP)
                {
                    float t = step * Dt - editT;
                    if (t <= 10.01f && Mathf.Abs(t - Mathf.Round(t)) < 0.03f) trace.Append($" {t:F0}s {inf.speed * 3.6f:F1}");
                    continue;
                }
                if (marked.Contains(trip.person)) { maxMarked = Mathf.Max(maxMarked, inf.speed * 3.6f); samples++; }
                else maxOther = Mathf.Max(maxOther, inf.speed * 3.6f);
                if (editedP == null && step > 6 * 60 * 20 && inf.speed > 6f && !inf.isLink)
                {
                    trip.person.profile = 1;                    // live edit, as the card does
                    sys.RefreshPerson(i);
                    editedP = trip.person; edited = i; editT = step * Dt; before = inf.speed * 3.6f;
                }
            }
        }
        Debug.Log($"[Chaos] OWN: capped-from-start bikes max {maxMarked:F1} km/h ({samples} samples, cap 12), others max {maxOther:F1} km/h; " +
                  $"live edit of vehicle {edited} at {before:F1} km/h, then (km/h):{trace} || {sys.ScheduleSummary()}");
        sys.roster = keep;                                    // the scene keeps its own roster
        sys.Init();
        Object.DestroyImmediate(roster);
    });

    /// Cars against bikes (do cars get stuck because bikes squeeze in front of them?): every experimentOff value of -carsOffs x
    /// every seed of -chaosSeeds on one roster, nothing saved. Lines start with [Cars]. -carsCutIn = with the cut-in rule
    /// (TrafficSystem.carCutInRule); 16384 = cars do not pick their place (as before 2026-11-18).
    /// Batch: -executeMethod ChaosCheck.RunCars [-chaosRoster Roster_1000xe] [-chaosSeeds 7,8] [-carsOffs 0,16384] [-chaosMinutes 20] [-carsCutIn]
    public static void RunCars() => CityTarget.With(CityTarget.Area(Area), () =>
    {
        if (Application.isPlaying) { Debug.LogWarning("[Cars] stop Play mode first"); return; }
        TrafficBuilder.OpenInTarget();
        var sys = Object.FindAnyObjectByType<TrafficSystem>();
        string rosterName = Arg("-chaosRoster", "Roster_1000xe");
        var roster = AssetDatabase.LoadAssetAtPath<TrafficRoster>(CityTarget.Dir + "/" + rosterName + ".asset");
        if (roster != null) sys.roster = roster;             // in memory only
        sys.GrowPoolForTools();
        sys.fillQueue = sys.fillOncoming = false;
        sys.carCutInRule = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-carsCutIn") >= 0;
        float minutes = float.Parse(Arg("-chaosMinutes", "20"), System.Globalization.CultureInfo.InvariantCulture);
        foreach (var off in Arg("-carsOffs", "0").Split(','))
            foreach (var seed in Arg("-chaosSeeds", "7,8").Split(','))
            {
                sys.seed = int.Parse(seed);
                sys.measure = true;
                sys.experimentOff = int.Parse(off);
                sys.Init();
                var sw = Stopwatch.StartNew();
                string tag = $"{rosterName} off {off} seed {seed}";
                for (int m = 1; m <= minutes; m++)
                {
                    for (float t = 0f; t < 60f; t += Dt) sys.Step(Dt);
                    if (m % 5 == 0) Debug.Log($"[Cars] {tag} {m} min NOW: {sys.CarNow()}");
                }
                Debug.Log($"[Cars] {tag} RESULT: trips done {sys.stats.tripsDone}, {sys.Summary()} || {sys.KindSummary()} || {sw.Elapsed.TotalSeconds:F0} s");
                foreach (var c in sys.stats.carContactLog) Debug.Log($"[Cars] {tag} car contact {c}");
            }
    });

    static string Arg(string name, string fallback)
    {
        var args = System.Environment.GetCommandLineArgs();
        int i = System.Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
    }

    static string Tag() => Arg("-chaosTag", "now");

    static void RunInTarget()
    {
        if (Application.isPlaying) { Debug.LogWarning("[Chaos] stop Play mode first"); return; }
        string tag = Tag();
        TrafficBuilder.OpenInTarget();
        EditorSettings.asyncShaderCompilation = false;
        var sys = Object.FindAnyObjectByType<TrafficSystem>();
        var roster = AssetDatabase.LoadAssetAtPath<TrafficRoster>(CityTarget.Dir + "/" + Arg("-chaosRoster", "Roster") + ".asset");
        if (roster != null) sys.roster = roster;              // the normal roster unless asked, in memory only
        sys.GrowPoolForTools();
        sys.seed = int.Parse(Arg("-chaosSeed", "7"));
        sys.measure = true;
        if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-chaosClosedLanes") >= 0) sys.openRoad = false;
        sys.experimentOff = int.Parse(Arg("-chaosOff", "0"));
        sys.fillOncoming = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-chaosOncoming") >= 0;
        sys.fillQueue = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-chaosQueue") >= 0;
        sys.Init();
        Debug.Log($"[Chaos] {tag} roster {(roster != null ? roster.name : "-")} ({sys.slots.Count} vehicles in the pool), roads: {sys.RoadInfo()}");
        var sw = new Stopwatch();
        int steps = 0;
        for (int m = 1; m <= Minutes; m++)
        {
            sw.Start();
            for (float t = 0f; t < 60f; t += Dt) { sys.Step(Dt); steps++; }
            sw.Stop();
            if (m % 5 == 0) { Debug.Log($"[Chaos] {tag} {m} min: {sys.ScheduleSummary()}"); Debug.Log($"[Chaos] {tag} {m} min IDLE: {sys.IdleSummary()}"); Debug.Log($"[Chaos] {tag} {m} min DENSITY: {sys.DensitySummary()}"); }
        }
        sys.Pose();
        Debug.Log($"[Chaos] {tag} RESULT: {sys.ScheduleSummary()}");
        Debug.Log($"[Chaos] {tag} LATERAL: {sys.LateralSummary()}");
        Debug.Log($"[Chaos] {tag} cost {sw.Elapsed.TotalMilliseconds / steps:F3} ms per step, {sys.ActiveCount} active at the end");
        foreach (var o in sys.stats.overlaps.Take(8)) Debug.Log($"[Chaos] {tag} overlap {o}");
        Shots(sys, tag);
    }

    /// Random traffic of the Chùa Bộc test area (no roster): 6 seeds x 120 s like TrafficBuilder.RunSeeds, with the sideways
    /// numbers. -chaosNoWeave = only roster bikes look for gaps (as before step 4).
    [MenuItem("Hanoi/Dev/Traffic test/Chaos Check (Chùa Bộc random traffic)")]
    public static void RunRandom() => CityTarget.With(CityTarget.FlyoverTest, () =>
    {
        if (Application.isPlaying) { Debug.LogWarning("[Chaos] stop Play mode first"); return; }
        string tag = Tag();
        UnityEditor.SceneManagement.EditorSceneManager.OpenScene(TrafficBuilder.ScenePath, UnityEditor.SceneManagement.OpenSceneMode.Single);
        var sys = Object.FindAnyObjectByType<TrafficSystem>();
        sys.measure = true;
        sys.weaveAll = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-chaosNoWeave") < 0;
        foreach (var off in Arg("-chaosOff", "0").Split(','))    // several experimentOff values: "0,24576"
            foreach (int seed in new[] { 1, 2, 3, 4, 5, 6 })
            {
                sys.experimentOff = int.Parse(off);
                sys.seed = seed;
                sys.Init();
                sys.Populate(32);
                sys.Simulate(120f);
                Debug.Log($"[Chaos] {tag} off {off} seed {seed}: {sys.Summary()}");
                Debug.Log($"[Chaos] {tag} off {off} seed {seed} CARS: {sys.KindSummary()}");
            }
        sys.experimentOff = 0;
    });

    /// One bike sent across its lane, followed by a camera: frames every 0.3 s (nose off the lane, handlebar, lean,
    /// arms on the grips). A fast bike (> 5 m/s) and a slow one (1.5-3 m/s). Shots chaos_swerve_{fast|slow}_{k}.
    [MenuItem("Hanoi/Dev/Traffic test/Chaos Swerve Shots (hust_tdn)")]
    public static void RunSwerve() => CityTarget.With(CityTarget.Area(Area), SwerveInTarget);

    static void SwerveInTarget()
    {
        if (Application.isPlaying) { Debug.LogWarning("[Chaos] stop Play mode first"); return; }
        TrafficBuilder.OpenInTarget();
        EditorSettings.asyncShaderCompilation = false;
        var sys = Object.FindAnyObjectByType<TrafficSystem>();
        var roster = AssetDatabase.LoadAssetAtPath<TrafficRoster>(CityTarget.Dir + "/Roster.asset");
        if (roster != null) sys.roster = roster;
        sys.seed = 7;
        sys.measure = false;
        sys.Init();
        sys.Simulate(9f * 60f, Dt);
        var cam = Camera.main;
        if (cam == null) cam = new GameObject("ChaosCam").AddComponent<Camera>();
        cam.nearClipPlane = 0.05f; cam.farClipPlane = 2000f; cam.fieldOfView = 40f;
        foreach (var (name, lo, hi) in new[] { ("fast", 5f, 12f), ("slow", 1.5f, 3f) })
        {
            int pick = -1;
            for (int t = 0; t < 600 && pick < 0; t++)                // look for one, letting the traffic run meanwhile
            {
                for (int i = 0; i < sys.VehicleCount && pick < 0; i++)
                    if (sys.GetInfo(i, out var inf) && !inf.car && !inf.isLink && inf.speed > lo && inf.speed < hi &&
                        Mathf.Abs(inf.yaw) < 1f && sys.ForceSide(i, inf.lat >= 0f ? -1f : 1f, 25f))
                        pick = i;
                if (pick < 0) sys.Simulate(0.5f, Dt);
            }
            if (pick < 0) { Debug.LogWarning($"[Chaos] swerve {name}: no bike found"); continue; }
            sys.GetInfo(pick, out var i0);
            var f0 = new Vector3(i0.fwd.x, 0f, i0.fwd.z).normalized;
            var side = new Vector3(f0.z, 0f, -f0.x);
            float sideSign = i0.lat >= 0f ? -1f : 1f;                    // camera on the side the bike swerves to
            var log = new System.Text.StringBuilder($"[Chaos] swerve {name} bike {pick}:");
            for (int k = 0; k < 6; k++)
            {
                if (!sys.GetInfo(pick, out var inf)) break;
                sys.Pose();
                HanoiSetup.ShotSized(cam, $"chaos_swerve_{name}_{k}", inf.pos + f0 * 6.5f + side * sideSign * 2.5f + Vector3.up * 1.9f,
                                     inf.pos + Vector3.up * 0.8f, 640, 640);
                log.Append($" [{k * 0.3f:F1} s v {inf.speed * 3.6f:F0} km/h lat {inf.lat:+0.00;-0.00} yaw {inf.yaw:+0;-0}° steer {inf.steer:+0;-0}° lean {inf.lean:+0;-0}°]");
                for (int n = 0; n < 6; n++) sys.Step(Dt);
            }
            Debug.Log(log.ToString());
        }
    }

    /// Close shots of the bike with the most neighbours (chase, side, front) and the area around it from above.
    static void Shots(TrafficSystem sys, string tag)
    {
        var pts = sys.ActivePositions(false);
        if (pts.Count == 0) return;
        int best = 0, most = -1;
        for (int i = 0; i < pts.Count; i++)
        {
            int n = pts.Count(q => (q.pos - pts[i].pos).sqrMagnitude < 36f);
            if (n > most) { most = n; best = i; }
        }
        var p = pts[best].pos;
        var f = pts[best].fwd;
        var side = new Vector3(f.z, 0f, -f.x);
        var cam = Camera.main;
        if (cam == null) cam = new GameObject("ChaosCam").AddComponent<Camera>();
        cam.nearClipPlane = 0.05f; cam.farClipPlane = 2000f; cam.fieldOfView = 60f;
        HanoiSetup.Shot(cam, $"chaos_{tag}_1_chase", p - f * 8f + Vector3.up * 3.2f, p + f * 3f + Vector3.up * 0.8f);
        HanoiSetup.Shot(cam, $"chaos_{tag}_2_side", p + side * 7f + f * 1.5f + Vector3.up * 1.6f, p + Vector3.up * 0.8f);
        HanoiSetup.Shot(cam, $"chaos_{tag}_3_front", p + f * 10f + Vector3.up * 1.8f, p + Vector3.up * 0.9f);
        HanoiSetup.ShotSized(cam, $"chaos_{tag}_4_top", p + Vector3.up * 26f + f * 0.1f, p, 1200, 1200);
        Debug.Log($"[Chaos] {tag} shots around {p:F1} ({most} vehicles within 6 m) in {HanoiSetup.ShotsDir}");
    }
}
