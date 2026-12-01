using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Plan GAME experiments (game-theory traffic behaviour, Runtime/TrafficGame.cs), on the traffic scene of an area
/// (default the synthetic crossroads Areas/xroad). Nothing is saved; results go to Unity_logs/game/.
///
///  Scenarios: two vehicles on crossing straight links, arriving together, for pairs of levels, Bayes off / on:
///    Unity.exe -batchmode -quit -projectPath Unity -executeMethod GameExperiment.RunScenarios [-gameArea xroad] [-gameModel ch]
///  Sweep: random traffic, tau x seeds, game off baseline first:
///    Unity.exe -batchmode -quit -projectPath Unity -executeMethod GameExperiment.RunSweep [-gameArea xroad]
///              [-gameTaus 0.5,1,1.5,2,3] [-gameSeeds 1,2,3] [-gameMinutes 10] [-gameModel ch] [-gameCount 40]
/// </summary>
public static class GameExperiment
{
    static string OutDir => Path.GetFullPath(Path.Combine(HanoiSetup.ProjectDir, "../Unity_logs/game"));
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static string Arg(string name)
    {
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    static float[] Floats(string s, float[] def) =>
        s == null ? def : Array.ConvertAll(s.Split(','), x => float.Parse(x, Inv));

    static string ScenePath(string area) => $"Assets/Hanoi/Areas/{area}/Traffic.unity";

    static TrafficSystem Open(string area)
    {
        EditorSceneManager.OpenScene(ScenePath(area), OpenSceneMode.Single);
        var sys = UnityEngine.Object.FindAnyObjectByType<TrafficSystem>();
        if (sys == null) throw new Exception("no TrafficSystem in " + ScenePath(area));
        sys.measure = true;
        string m = Arg("-gameModel");
        sys.gameModel = m != null && m.ToLowerInvariant().StartsWith("c") ? TrafficSystem.GameModel.CognitiveHierarchy : TrafficSystem.GameModel.LevelK;
        return sys;
    }

    static void Finish(string file, string text, bool batch)
    {
        Directory.CreateDirectory(OutDir);
        File.WriteAllText(Path.Combine(OutDir, file), text, new UTF8Encoding(false));
        Debug.Log($"[Game] {Path.Combine(OutDir, file)}\n{text}");
        if (batch) EditorApplication.Exit(0);
    }

    // ------------------------------------------------------------------ two-vehicle scenarios
    class Run { public float enterA = -1f, enterB = -1f, leaveA = -1f, leaveB = -1f; public string text; public int emerg, dead, flips, contacts; public float minD; }

    static Run Scenario(TrafficSystem sys, int levelA, int levelB, bool bayes, float aheadB)
    {
        if (!sys.FindCrossing(out int la, out int ka, out int lb, out int kb)) throw new Exception("no crossing straight links in this area");
        sys.targetCount = 0;
        sys.gameOn = true;
        sys.bayesOn = bayes;
        sys.Init();
        sys.SpawnPair(levelA, levelB, out int a, out int b, 40f, 8f, aheadB);
        var r = new Run();
        const float dt = 0.05f;
        for (float t = 0f; t < 40f; t += dt)
        {
            sys.Step(dt);
            bool onA = sys.GetInfo(a, out var ia), onB = sys.GetInfo(b, out var ib);
            if (r.enterA < 0f && (!onA || ia.lane == ka)) r.enterA = t;
            if (r.enterB < 0f && (!onB || ib.lane == kb)) r.enterB = t;
            if (r.enterA >= 0f && r.leaveA < 0f && (!onA || ia.lane != ka)) r.leaveA = t;
            if (r.enterB >= 0f && r.leaveB < 0f && (!onB || ib.lane != kb)) r.leaveB = t;
            if (r.enterA >= 0f && r.enterB >= 0f && t > Mathf.Max(r.enterA, r.enterB) + 4f) break;
        }
        var g = sys.gameStats;
        r.emerg = g.emergencies; r.dead = g.deadlocks; r.flips = g.flips; r.contacts = sys.stats.contactsLink; r.minD = sys.stats.minDist;
        string first = r.enterA < 0f || r.enterB < 0f ? "—" : r.enterA <= r.enterB ? $"A(L{levelA})" : $"B(L{levelB})";
        string outcome = r.contacts > 0 ? "VA CHẠM" : r.dead > 0 ? "deadlock" : r.emerg > 0 ? "phanh gấp" : "trơn tru";
        r.text = $"A L{levelA} vs B L{levelB}  bayes {(bayes ? "on " : "off")} B {(aheadB >= 0 ? "+" : "")}{aheadB:F0} m | trước: {first,-6} " +
                 $"vào/ra A {r.enterA,4:F1}/{r.leaveA,4:F1}s B {r.enterB,4:F1}/{r.leaveB,4:F1}s | {outcome,-9} | phanh gấp {r.emerg} deadlock {r.dead} đổi ý {r.flips} " +
                 $"chạm {r.contacts} d_min {r.minD:F2} m";
        return r;
    }

    [MenuItem("Hanoi/Dev/Game/Kịch bản 2 xe (xroad)")]
    static void ScenariosMenu() => Scenarios(false);
    public static void RunScenarios() => Scenarios(true);

    static void Scenarios(bool batch)
    {
        string area = Arg("-gameArea") ?? "xroad";
        var sys = Open(area);
        var sb = new StringBuilder();
        sb.AppendLine($"Plan GAME scenarios, area {area}, model {sys.gameModel}, threshold P(go) < {sys.GoThreshold:F3}, " +
                      $"payoffs gain {sys.payoffGain} delay {sys.payoffDelay} crash {sys.payoffCrash}, critical gap {sys.criticalGap} s");
        if (sys.FindCrossing(out int la, out int ka, out int lb, out int kb))
            sb.AppendLine($"A: lane {la} -> link {ka} ({sys.net.lanes[ka].Length:F1} m), B: lane {lb} -> link {kb} ({sys.net.lanes[kb].Length:F1} m), both start 40 m before the line at 8 m/s");
        var pairs = new (int, int)[] { (0, 0), (0, 1), (0, 2), (1, 1), (1, 2), (2, 2), (1, 3), (2, 3), (3, 3) };
        foreach (float ahead in new[] { 0f, 6f })
        {
            sb.AppendLine(ahead == 0f ? "-- cùng lúc tới vạch" : $"-- B gần vạch hơn {ahead} m");
            foreach (var (x, y) in pairs)
                foreach (bool bayes in new[] { false, true })
                    sb.AppendLine(Scenario(sys, x, y, bayes, ahead).text);
        }
        EditorSceneManager.OpenScene(ScenePath(area), OpenSceneMode.Single);    // drop the simulated state
        Finish("scenarios.txt", sb.ToString(), batch);
    }

    /// Check pictures with the level colours: random traffic after 60 s (drone over the junction) and an L2-vs-L1 pair
    /// just before the junction. Files Unity_logs/shots/game_*.png.
    public static void RunShots()
    {
        string area = Arg("-gameArea") ?? "xroad";
        CityTarget.With(CityTarget.Area(area), () =>
        {
            TrafficBuilder.OpenInTarget();
            EditorSettings.asyncShaderCompilation = false;
            var cam = Camera.main;
            var sys = UnityEngine.Object.FindAnyObjectByType<TrafficSystem>();
            if (!sys.FindCrossing(out _, out int ka, out _, out _)) throw new Exception("no crossing in " + area);
            var link = sys.net.lanes[ka].pts;
            var c = link[link.Length / 2];                                    // the junction (roads are narrow: look from above)
            sys.gameOn = true;
            sys.Init();
            sys.Populate(30);
            sys.Simulate(60f);
            HanoiSetup.Shot(cam, "game_1_drone", c + new Vector3(-4f, 55f, -14f), c);
            sys.targetCount = 0;
            sys.Init();
            sys.SpawnPair(1, 2, out int va, out int vb);
            sys.Simulate(3.6f);
            sys.GetInfo(va, out var ia); sys.GetInfo(vb, out var ib);
            var mid = (ia.pos + ib.pos + c) / 3f;                               // both riders and the junction in the frame
            HanoiSetup.Shot(cam, "game_2_pair", mid + new Vector3(-2f, 30f, -8f), mid);
            // size-speed illusion: a cautious bike crosses in front of a big vehicle that arrives 1.5 s earlier (k = 1)
            sys.illusionK = 1f;
            sys.Init();
            sys.SpawnPair(1, 0, out va, out vb, 40f, 8f, 12f, 2);
            sys.Simulate(4.4f);
            sys.GetInfo(va, out ia); sys.GetInfo(vb, out ib);
            mid = (ia.pos + ib.pos) / 2f;
            HanoiSetup.Shot(cam, "game_3_big", mid + new Vector3(-6f, 9f, -12f), mid);
        });
        Debug.Log($"[Game] shots game_* in {HanoiSetup.ShotsDir}");
        EditorApplication.Exit(0);
    }

    /// Game off: the same 120 s check as CityGenerator's smoke test (must print exactly what the release prints).
    public static void RunBaseline()
    {
        string area = Arg("-gameArea") ?? "xroad";
        EditorSceneManager.OpenScene(ScenePath(area), OpenSceneMode.Single);
        var sys = UnityEngine.Object.FindAnyObjectByType<TrafficSystem>();
        sys.gameOn = false;
        sys.Init();
        sys.Simulate(120f);
        Finish("baseline.txt", sys.Summary(), true);
    }

    // ------------------------------------------------------------------ random-traffic sweep
    [MenuItem("Hanoi/Dev/Game/Quét tau (xroad, 3 phút)")]
    static void SweepMenu() => Sweep(false, 3f);
    public static void RunSweep() => Sweep(true, -1f);

    static void Sweep(bool batch, float minutesOverride)
    {
        string area = Arg("-gameArea") ?? "xroad";
        float[] taus = Floats(Arg("-gameTaus"), new[] { 0.5f, 1f, 1.5f, 2f, 3f });
        float[] seeds = Floats(Arg("-gameSeeds"), new[] { 1f, 2f, 3f });
        float minutes = minutesOverride > 0f ? minutesOverride : float.Parse(Arg("-gameMinutes") ?? "10", Inv);
        int count = int.Parse(Arg("-gameCount") ?? "40", Inv);
        var csv = new StringBuilder("area,model,bayes,commit,switch,tau,seed,minutes,game,left_map,avg_kmh,collision_frames,link_contacts," +
                                    "approaches,contested,went_first,gave_way,deadlocks,emergencies,flips,paralysis,forced," +
                                    "wait_L0,wait_L1,wait_L2,wait_L3,share_L0,share_L1,share_L2,share_L3," +
                                    "won_L0,won_L1,won_L2,won_L3,lost_L0,lost_L1,lost_L2,lost_L3,entries_with_pet,pet_serious,pet_mean_s\n");
        bool events = Array.IndexOf(Environment.GetCommandLineArgs(), "-gameEvents") >= 0;
        var log = new StringBuilder();
        var sys = Open(area);
        foreach (float seedF in seeds)
            foreach (float tau in new[] { -1f }.Concat(taus))
            {
                sys = Open(area);
                sys.seed = (int)seedF;
                sys.targetCount = count;
                sys.gameOn = tau > 0f;
                if (tau > 0f) sys.gameTau = tau;
                sys.Restart();
                sys.Simulate(minutes * 60f);
                var g = sys.gameStats;
                var st = sys.stats;
                int spawned = 0; foreach (int n in g.spawnedBy) spawned += n;
                string W(int k) => g.approachesBy[k] > 0 ? (g.waitBy[k] / g.approachesBy[k]).ToString("F2", Inv) : "";
                string S(int k) => spawned > 0 ? ((float)g.spawnedBy[k] / spawned).ToString("F3", Inv) : "";
                csv.Append(string.Join(",", area, sys.gameModel, sys.bayesOn, sys.commitOn, sys.switchCostOn, tau > 0f ? tau.ToString(Inv) : "", (int)seedF,
                                       minutes.ToString(Inv), sys.gameOn ? 1 : 0, st.finished, st.AvgKmh.ToString("F2", Inv), st.collisionFrames, st.contactsLink,
                                       g.approaches, g.contested, g.wentFirst, g.yielded, g.deadlocks, g.emergencies, g.flips, g.paralysis, g.forced,
                                       W(0), W(1), W(2), W(3), S(0), S(1), S(2), S(3),
                                       g.wonBy[0], g.wonBy[1], g.wonBy[2], g.wonBy[3], g.yieldedBy[0], g.yieldedBy[1], g.yieldedBy[2], g.yieldedBy[3],
                                       g.entries, g.petSerious, (g.entries > 0 ? g.petSum / g.entries : 0).ToString("F2", Inv))).Append('\n');
                if (events && tau > 0f)
                {
                    Directory.CreateDirectory(OutDir);
                    File.WriteAllText(Path.Combine(OutDir, $"events_seed{(int)seedF}_tau{tau.ToString(Inv)}.csv"), sys.EventsCsv(), new UTF8Encoding(false));
                }
                log.AppendLine($"seed {(int)seedF} {(tau > 0f ? $"tau {tau}" : "game OFF")}: {sys.Summary()}");
                if (tau > 0f) log.AppendLine(sys.GameSummary());
            }
        EditorSceneManager.OpenScene(ScenePath(area), OpenSceneMode.Single);
        Directory.CreateDirectory(OutDir);
        File.WriteAllText(Path.Combine(OutDir, "sweep.csv"), csv.ToString(), new UTF8Encoding(false));
        Finish("sweep.txt", log.ToString(), batch);
    }

    // ------------------------------------------------------------------ size-speed illusion (step 4)
    /// Straight road (default Areas/road2), cars + big vehicles among weaving bikes: cut-ins in front of cars vs big vehicles for
    /// the gap rule off (no judging at all), then illusion k = 0 (correct judgement) and larger k.
    ///   -executeMethod GameExperiment.RunIllusion [-gameArea road2] [-gameKs 0,0.5,1] [-gameSeeds 1,2,3] [-gameMinutes 10]
    ///   [-gameCount 40] [-gameCarShare 0.3] [-gameBigShare 0.5]
    public static void RunIllusion()
    {
        string area = Arg("-gameArea") ?? "road2";
        float[] ks = Floats(Arg("-gameKs"), new[] { 0f, 0.5f, 1f });
        float[] seeds = Floats(Arg("-gameSeeds"), new[] { 1f, 2f, 3f });
        float minutes = float.Parse(Arg("-gameMinutes") ?? "10", Inv);
        int count = int.Parse(Arg("-gameCount") ?? "40", Inv);
        float carShare = float.Parse(Arg("-gameCarShare") ?? "0.3", Inv), bigShare = float.Parse(Arg("-gameBigShare") ?? "0.5", Inv);
        // cars / big vehicles faster than the bikes, so that they roll up behind them (city streets: 50-60 vs 30-35 km/h)
        float carKmh = float.Parse(Arg("-gameCarKmh") ?? "60", Inv), bikeKmh = float.Parse(Arg("-gameBikeKmh") ?? "35", Inv);
        var csv = new StringBuilder("area,seed,gap_rule,k,big_spawned,car_hours,big_hours,cut_car,cut_car_danger,cut_car_ttc_mean,cut_big,cut_big_danger,cut_big_ttc_mean," +
                                    "cuts_per_car_h,cuts_per_big_h,danger_per_car_h,danger_per_big_h,collision_frames,car_contacts,avg_kmh,left_map\n");
        var log = new StringBuilder($"Plan GAME illusion, area {area}, {count} vehicles, car share {carShare}, big share of cars {bigShare}, {minutes} min, " +
                                    $"cars up to {carKmh} km/h, bikes up to {bikeKmh} km/h\n");
        var rows = new List<(bool rule, float k)> { (false, 0f) };
        foreach (float k in ks) rows.Add((true, k));
        foreach (float seedF in seeds)
            foreach (var (rule, k) in rows)
            {
                var sys = Open(area);
                sys.seed = (int)seedF;
                sys.targetCount = count;
                sys.carShare = carShare;
                sys.gameOn = true;
                sys.bigShare = bigShare;
                sys.gapRuleOn = rule;
                sys.illusionK = k;
                sys.carProfile.maxKmh = carKmh; sys.carProfile.limitFactor = 2f;    // above the 40 km/h of the lane
                sys.motoProfile.maxKmh = bikeKmh;
                sys.Restart();
                sys.Simulate(minutes * 60f);
                var g = sys.gameStats;
                var st = sys.stats;
                double ch = g.carTime / 3600.0, bh = g.bigTime / 3600.0;
                string R(double n, double h) => h > 0 ? (n / h).ToString("F1", Inv) : "";
                string M(double s, int n) => n > 0 ? (s / n).ToString("F2", Inv) : "";
                csv.Append(string.Join(",", area, (int)seedF, rule ? 1 : 0, rule ? k.ToString(Inv) : "", g.bigSpawned, ch.ToString("F3", Inv), bh.ToString("F3", Inv),
                                       g.cutCar, g.cutCarDanger, M(g.cutCarTtc, g.cutCarTtcN), g.cutBig, g.cutBigDanger, M(g.cutBigTtc, g.cutBigTtcN),
                                       R(g.cutCar, ch), R(g.cutBig, bh), R(g.cutCarDanger, ch), R(g.cutBigDanger, bh),
                                       st.collisionFrames, st.carContacts, st.AvgKmh.ToString("F2", Inv), st.finished)).Append('\n');
                log.AppendLine($"seed {(int)seedF} {(rule ? $"gap rule, k {k}" : "no gap rule")}: cut-ins/h car {R(g.cutCar, ch)} big {R(g.cutBig, bh)}, " +
                               $"dangerous/h car {R(g.cutCarDanger, ch)} big {R(g.cutBigDanger, bh)}, mean TTC car {M(g.cutCarTtc, g.cutCarTtcN)} big {M(g.cutBigTtc, g.cutBigTtcN)} s, " +
                               $"car contacts {st.carContacts}, {st.AvgKmh:F1} km/h, left {st.finished}, gap checks {g.gapAsked} vetoed {g.gapVetoed}");
            }
        EditorSceneManager.OpenScene(ScenePath(area), OpenSceneMode.Single);
        Directory.CreateDirectory(OutDir);
        File.WriteAllText(Path.Combine(OutDir, "illusion.csv"), csv.ToString(), new UTF8Encoding(false));
        Finish("illusion.txt", log.ToString(), true);
    }

    /// Controlled junction test of the size-speed illusion: a cautious bike (L1) from one side, a car or big vehicle (L0: does not
    /// give way) from the crossing side that arrives `lead` s BEFORE the bike. Correct judgement: the bike waits once the gap is
    /// short; with the illusion the big one seems to arrive later and the bike crosses in front of it.
    ///   -executeMethod GameExperiment.RunIllusionJunction [-gameArea xroad] [-gameKs 0,0.5,1]
    public static void RunIllusionJunction()
    {
        string area = Arg("-gameArea") ?? "xroad";
        float[] ks = Floats(Arg("-gameKs"), new[] { 0f, 0.5f, 1f });
        float[] leads = { 0.5f, 1f, 1.5f, 2f, 2.5f, 3f, 4f };
        var sys = Open(area);
        if (!sys.FindCrossing(out int la, out int ka, out int lb, out int kb)) throw new Exception("no crossing in " + area);
        var sb = new StringBuilder($"Plan GAME illusion at a junction, area {area}: bike L1 40 m before the line at 8 m/s (5 s), vehicle L0 at 10 m/s " +
                                   $"arriving `lead` s earlier; critical gap {sys.criticalGap} s\n");
        var csv = new StringBuilder("vehicle,k,lead_s,bike_first,bike_waited_s,pet_s,vehicle_max_brake_ms2,emergency,contacts,min_dist_m\n");
        foreach (bool big in new[] { false, true })
            foreach (float k in ks)
            {
                sb.Append($"{(big ? "XE LỚN" : "Ô TÔ  ")} k {k:F1} (x{(big ? Mathf.Pow(2.27f / 0.95f, k) : Mathf.Pow(1.62f / 0.95f, k)):F2}) |");
                foreach (float lead in leads)
                {
                    sys = Open(area);
                    sys.targetCount = 0;
                    sys.gameOn = true;
                    sys.illusionK = k;
                    sys.Init();
                    int a = sys.SpawnScripted(la, sys.net.lanes[la].Length - 40f, 8f, ka, 1);
                    float tB = Mathf.Max(0.3f, 5f - lead);
                    int b = sys.SpawnScripted(lb, sys.net.lanes[lb].Length - 10f * tB, 10f, kb, 0, true, big);
                    float enterA = -1f, enterB = -1f, brakeB = 0f;
                    for (float t = 0f; t < 30f; t += 0.05f)
                    {
                        sys.Step(0.05f);
                        bool onA = sys.GetInfo(a, out var ia), onB = sys.GetInfo(b, out var ib);
                        if (onB && enterB < 0f) brakeB = Mathf.Max(brakeB, -ib.accel);
                        if (enterA < 0f && (!onA || ia.lane == ka)) enterA = t;
                        if (enterB < 0f && (!onB || ib.lane == kb)) enterB = t;
                        if (enterA >= 0f && enterB >= 0f && t > Mathf.Max(enterA, enterB) + 3f) break;
                    }
                    var ev = sys.gameStats.events.Find(e => e.veh == a);
                    var evB = sys.gameStats.events.Find(e => e.veh == b);
                    bool bikeFirst = enterA >= 0f && (enterB < 0f || enterA < enterB);
                    float petV = bikeFirst ? evB.pet : ev.pet;                       // PET of whoever entered second
                    string pet = petV >= 0f ? petV.ToString("F1", Inv) : "-";
                    sb.Append($" {lead:F1}s: {(bikeFirst ? "XM CẮT ĐẦU" : "xm nhường")}{(sys.stats.contactsLink > 0 ? " +CHẠM" : "")} PET {pet}" +
                              $"{(bikeFirst ? $" xe phanh {brakeB:F1}" : "")} |");
                    csv.Append(string.Join(",", big ? "big" : "car", k.ToString(Inv), lead.ToString(Inv), bikeFirst ? 1 : 0, ev.wait.ToString("F2", Inv), pet,
                                           brakeB.ToString("F2", Inv), sys.gameStats.emergencies, sys.stats.contactsLink, sys.stats.minDist.ToString("F2", Inv))).Append('\n');
                }
                sb.AppendLine();
            }
        EditorSceneManager.OpenScene(ScenePath(area), OpenSceneMode.Single);
        Directory.CreateDirectory(OutDir);
        File.WriteAllText(Path.Combine(OutDir, "illusion_junction.csv"), csv.ToString(), new UTF8Encoding(false));
        Finish("illusion_junction.txt", sb.ToString(), true);
    }

    // ------------------------------------------------------------------ descriptive norms + EGT (step 5)
    /// Red-light running at the signalled crossroads with and without the descriptive norm: runs per hour on their own /
    /// following the crowd, and the size of the "waves" (runners on one approach in one red phase).
    ///   -executeMethod GameExperiment.RunNorms [-gameArea xroad_sig] [-gameSeeds 1,2,3] [-gameMinutes 15] [-gameCount 50]
    public static void RunNorms()
    {
        string area = Arg("-gameArea") ?? "xroad_sig";
        float[] seeds = Floats(Arg("-gameSeeds"), new[] { 1f, 2f, 3f });
        float minutes = float.Parse(Arg("-gameMinutes") ?? "15", Inv);
        int count = int.Parse(Arg("-gameCount") ?? "30", Inv);
        var configs = new (string name, bool norms, float viol)[]
        {
            ("không ai vượt (đối chứng)", false, -1f), ("chỉ tự phát, 0% người vượt", false, 0f), ("chỉ tự phát, 10% người vượt", false, 0.1f),
            ("có quy chuẩn, 0% người vượt", true, 0f), ("có quy chuẩn, 10% người vượt", true, 0.1f), ("có quy chuẩn, 25% người vượt", true, 0.25f),
        };
        var csv = new StringBuilder("config,norms,violators,seed,minutes,runs_own,runs_crowd,runs_per_h,crossed_on_red,waves,mean_wave,max_wave,waves_3plus,stop_line_passes,avg_kmh,link_contacts,pet_serious\n");
        var log = new StringBuilder($"Plan GAME descriptive norms, area {area}, {count} vehicles, {minutes} min per run\n");
        foreach (var (name, norms, viol) in configs)
            foreach (float seedF in seeds)
            {
                var sys = Open(area);
                sys.seed = (int)seedF;
                sys.targetCount = count;
                sys.gameOn = true;
                sys.redLightOn = viol >= 0f;
                sys.normsOn = norms;
                sys.violShare = Mathf.Max(0f, viol);
                sys.Restart();
                sys.Simulate(minutes * 60f);
                var g = sys.gameStats;
                var waves = new Dictionary<(int, int), int>();
                foreach (var rr in g.redRuns) { waves.TryGetValue((rr.lane, rr.cycle), out int k); waves[(rr.lane, rr.cycle)] = k + 1; }
                int max = 0, big3 = 0, sum = 0;
                foreach (var w in waves.Values) { max = Mathf.Max(max, w); sum += w; if (w >= 3) big3++; }
                float mean = waves.Count > 0 ? (float)sum / waves.Count : 0f;
                int runs = g.redRunsSpont + g.redRunsSocial;
                csv.Append(string.Join(",", $"\"{name}\"", norms ? 1 : 0, viol.ToString(Inv), (int)seedF, minutes.ToString(Inv), g.redRunsSpont, g.redRunsSocial,
                                       (runs / (minutes / 60f)).ToString("F1", Inv), sys.stats.redCrossed, waves.Count, mean.ToString("F2", Inv), max, big3,
                                       g.sigApproachBy[0] + g.sigApproachBy[1], sys.stats.AvgKmh.ToString("F2", Inv), sys.stats.contactsLink, g.petSerious)).Append('\n');
                log.AppendLine($"{name,-30} seed {(int)seedF}: vượt đỏ {g.redRunsSpont} tự phát + {g.redRunsSocial} theo đám đông ({runs / (minutes / 60f):F0}/giờ), " +
                               $"đợt vượt {waves.Count}, TB {mean:F1} xe, lớn nhất {max}, đợt ≥3 xe {big3}; {sys.stats.AvgKmh:F1} km/h, PET nguy {g.petSerious}");
            }
        EditorSceneManager.OpenScene(ScenePath(area), OpenSceneMode.Single);
        Directory.CreateDirectory(OutDir);
        File.WriteAllText(Path.Combine(OutDir, "norms.csv"), csv.ToString(), new UTF8Encoding(false));
        Finish("norms.txt", log.ToString(), true);
    }

    /// Evolution of strategies over generations (GameEvolution). Red-light mode sweeps P(caught).
    ///   -executeMethod GameExperiment.RunEvolution [-egtMode red|levels] [-gameArea xroad_sig|xroad] [-egtCatch 0,0.1,0.3,0.6]
    ///   [-egtGens 20] [-egtMinutes 3] [-gameCount 50] [-egtStart 0.1]
    public static void RunEvolution()
    {
        var mode = (Arg("-egtMode") ?? "red").StartsWith("l") ? GameEvolution.Mode.Levels : GameEvolution.Mode.RedLight;
        string area = Arg("-gameArea") ?? (mode == GameEvolution.Mode.RedLight ? "xroad_sig" : "xroad");
        float[] catches = mode == GameEvolution.Mode.RedLight ? Floats(Arg("-egtCatch"), new[] { 0f, 0.1f, 0.3f, 0.6f }) : new[] { 0f };
        int gens = int.Parse(Arg("-egtGens") ?? "20", Inv);
        float minutes = float.Parse(Arg("-egtMinutes") ?? "3", Inv);
        int count = int.Parse(Arg("-gameCount") ?? "50", Inv);
        float start = float.Parse(Arg("-egtStart") ?? "0.1", Inv);
        var log = new StringBuilder($"Plan GAME evolution {mode}, area {area}, {gens} generations x {minutes} min, {count} vehicles\n");
        foreach (float pc in catches)
        {
            var sys = Open(area);
            sys.targetCount = count;
            sys.egtCatch = pc;
            if (Arg("-egtNearMiss") != null) sys.egtNearMiss = float.Parse(Arg("-egtNearMiss"), Inv);
            if (Arg("-egtFine") != null) sys.egtFine = float.Parse(Arg("-egtFine"), Inv);
            if (mode == GameEvolution.Mode.RedLight) { sys.violShare = start; sys.normsOn = Array.IndexOf(Environment.GetCommandLineArgs(), "-egtNoNorms") < 0; }
            var r = GameEvolution.Run(sys, mode, gens, minutes, 100);
            string tag = mode == GameEvolution.Mode.RedLight ? $"red_catch{pc.ToString(Inv)}" : $"levels_nearmiss{sys.egtNearMiss.ToString(Inv)}";
            log.Append($"[chi phí suýt va chạm {sys.egtNearMiss:F0} s] ");
            Directory.CreateDirectory(OutDir);
            File.WriteAllText(Path.Combine(OutDir, $"evolution_{tag}.csv"), GameEvolution.Csv(r), new UTF8Encoding(false));
            var first = r.shares[0];
            var last = r.shares[r.shares.Count - 1];
            log.Append(mode == GameEvolution.Mode.RedLight
                ? $"P(bị bắt) {pc:F2} × phạt {sys.egtFine:F0} s: vượt đèn {first[1] * 100f:F0}% → {last[1] * 100f:F0}%; chi phí TB (tuân thủ / vượt) " +
                  $"{Mean(r, 0):F1} / {Mean(r, 1):F1} s\n"
                : $"L0..L3 {Pct(first)} → {Pct(last)}; chi phí TB L0..L3 {Mean(r, 0):F1} / {Mean(r, 1):F1} / {Mean(r, 2):F1} / {Mean(r, 3):F1} s\n");
        }
        EditorSceneManager.OpenScene(ScenePath(area), OpenSceneMode.Single);
        Finish($"evolution_{mode}.txt", log.ToString(), true);
    }

    static float Mean(GameEvolution.Result r, int i)
    {
        double s = 0; int n = 0;
        foreach (var c in r.costs) if (!float.IsNaN(c[i])) { s += c[i]; n++; }
        return n > 0 ? (float)(s / n) : float.NaN;
    }

    static string Pct(float[] x) => string.Join("/", Array.ConvertAll(x, v => (v * 100f).ToString("F0", Inv))) + "%";

    static IEnumerable<float> Concat(this float[] a, float[] b) { foreach (var x in a) yield return x; foreach (var x in b) yield return x; }
}
