using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Plan GAME (traffic behaviour research prototype): game-theory decisions at unsignalised junction conflicts, on top of
/// the normal traffic. Everything here runs only with `gameOn`; off, the traffic is exactly the one of the release.
///
///  - every driver has a cognitive level L0..L3 (Level-k / Cognitive Hierarchy, Camerer et al.), drawn from Poisson(tau)
///    (levels above 3 count as 3) or from fixed shares;
///  - approaching a junction link (gameLook s before the stop line) a driver looks for rivals on the links that conflict
///    with its own: someone inside the junction (everyone stops for that), someone committed (holds a conflicting link:
///    has "nosed in"), someone still arriving. Arrival times further apart than criticalGap s are no conflict: the
///    earlier one goes. Inside that window it is a game of Chicken;
///  - L0 (naive) ignores everyone who is not already in the junction. L1..L3 best-respond with payoffs:
///    go if P(rival goes) &lt; (gain + delay) / (gain + crash), gain = s won by going first, delay = s lost by giving way,
///    crash = cost of a collision. P(rival goes) comes from a belief over the rival's type
///    {distracted (= L0, goes), cautious (= L1, gives way), aggressive (= L2, goes)}:
///      Level-k: Lk believes every rival is L(k-1);  Cognitive Hierarchy: Lk believes rivals are Poisson(tau) over 0..k-1;
///  - Bayes (bayesOn): the belief starts from that prior (mixed with bayesPriorMix of uniform) and is updated every step from
///    what the rival does: its acceleration (standing at the line counts as braking) and whether it noses in, each type
///    having a Gaussian likelihood of the acceleration; one full likelihood factor per bayesRate s of watching;
///  - commitment (commitOn): L2+ who decided to go reserve the link early (commitTime s before the line) and speed up a
///    little; while waiting they nose noseIn m past the stop line. A committed rival is credible: L1+ give way to it;
///  - Leader / Follower switching (switchCostOn): every flip go <-> give way costs switchCost s of hesitation (decision frozen,
///    no acceleration); 3+ flips in one approach count as "cognitive paralysis";
///  - outcomes: gave way / went first per level pair, deadlocks (two drivers standing, each giving way to the other, more
///    than 1.5 s), emergency braking of a committed driver for someone already in the junction (near miss, needs
///    more than 3 m/s2), contact frames on junction links (the normal Measure).
/// Cost: every driver in the game zone scans all active vehicles (O(N^2) near junctions): fine for the test areas.
/// </summary>
public partial class TrafficSystem
{
    public enum GameModel { LevelK, CognitiveHierarchy }

    [Header("Game theory (Plan GAME)")]
    [Tooltip("Game-theory decisions at junction conflicts (Level-k, Bayes, commitment). Off = the normal traffic.")]
    public bool gameOn;
    public GameModel gameModel = GameModel.LevelK;
    [Range(0.1f, 4f), Tooltip("Mean cognitive level of the population (Poisson), usually 1.5 .. 2.2.")]
    public float gameTau = 1.5f;
    [Tooltip("Fixed shares of L0..L3 (any > 0 = used instead of Poisson(tau)).")]
    public float[] levelShares = new float[0];
    public bool bayesOn = true, commitOn = true, switchCostOn = true;
    [Tooltip("Payoffs in seconds: gained by going first, lost by giving way, cost of a collision.")]
    public float payoffGain = 2f, payoffDelay = 2f, payoffCrash = 30f;
    [Tooltip("s: arrivals further apart than this are no conflict (the earlier one goes).")]
    public float criticalGap = 2f;
    [Tooltip("s before the stop line the game starts.")]
    public float gameLook = 4f;
    [Tooltip("s before the stop line an L2+ driver commits (reserves) when it goes.")]
    public float commitTime = 2.5f;
    [Tooltip("m an L2+ driver waiting at the line noses past it.")]
    public float noseIn = 0.6f;
    [Tooltip("s of hesitation for every flip between going and giving way.")]
    public float switchCost = 0.6f;
    [Tooltip("s of watching that count as one full likelihood factor (smaller = faster belief changes).")]
    public float bayesRate = 0.5f;
    [Range(0f, 1f), Tooltip("Share of a uniform belief mixed into the prior (so that evidence can move it).")]
    public float bayesPriorMix = 0.15f;
    [Tooltip("Noise (m/s2) on the acceleration a driver sees of a rival.")]
    public float bayesNoise = 0.4f;
    [Tooltip("s before others see a commitment (reaction time): two drivers can commit at the same moment.")]
    public float commitSeen = 0.4f;
    [Tooltip("Patience of a driver = profile patience x a factor drawn in 1 -/+ this (two drivers do not force in together).")]
    [Range(0f, 0.9f)] public float patienceSpread = 0.3f;
    [Tooltip("Paint bikes / cars and helmets by level while the game is on (L0 grey, L1 blue, L2 red, L3 purple).")]
    public bool gameColors = true;
    [Tooltip("s: a junction entry closer than this after the last vehicle left a conflicting link (PET) is a serious conflict.")]
    public float petSerious = 1f;

    // ---- size-speed illusion (Plan GAME step 4)
    [Range(0f, 1f), Tooltip("Share of the cars that are big vehicles (a scaled car ~8 m, weaker brakes) while the game is on.")]
    public float bigShare = 0f;
    [Tooltip("Bikes judge the time-to-collision of a vehicle rolling up behind before moving in front of it (gap acceptance).")]
    public bool gapRuleOn = true;
    [Tooltip("s of TTC a calm / the boldest rider wants before moving in front of a vehicle behind.")]
    public float acceptCalm = 3f, acceptBold = 1.2f;
    [Range(0f, 2f), Tooltip("Size-speed illusion: perceived expansion rate x (bike size / vehicle size)^k, so bigger = TTC looks longer. 0 = correct.")]
    public float illusionK = 0f;
    [Tooltip("s: a cut-in whose real TTC is below this is dangerous.")]
    public float cutDanger = 1.5f;

    // ---- red lights: own strategy + descriptive norms (Plan GAME step 5)
    [Tooltip("Red-light running as a strategy (violators) and as a descriptive norm (others follow when enough are seen doing it).")]
    public bool redLightOn;
    [Range(0f, 1f), Tooltip("Share of drivers whose own strategy is to run red lights.")]
    public float violShare = 0.1f;
    [Tooltip("Per second near the line facing red: chance a violator goes / anyone goes on their own.")]
    public float violRate = 0.3f, baseRedRate = 0.001f;
    [Tooltip("Descriptive norm (Granovetter threshold model): a driver goes when the share of runners among those facing red nearby reaches its own threshold.")]
    public bool normsOn = true;
    public float normRadius = 20f;
    [Tooltip("Thresholds are drawn uniformly in this range (lower = follows the crowd sooner).")]
    public Vector2 normThreshold = new Vector2(0.15f, 1f);
    [Tooltip("At least this many others facing red nearby before the crowd counts.")]
    public int normMinSeen = 2;
    // ---- evolutionary game (editor tool GameEvolution, read here only for the window)
    [Tooltip("EGT payoffs in seconds: the fine for a red light, P(caught), cost of one near miss; learning rate per s of cost; mutation.")]
    public float egtFine = 60f, egtCatch = 0.1f, egtNearMiss = 10f, egtEta = 0.15f, egtMutation = 0.02f;
    public int egtGenerations = 25;
    public float egtMinutes = 4f;

    static readonly Vector3 BigScale = new Vector3(1.25f, 1.6f, 1.75f);
    const float BigLen = 8f;
    const float BigMaxBrake = 5f;      // m/s2: emergency braking of a heavy vehicle (cars and bikes: 7)
    // visible size sqrt(width x height), m: the rider's own world is bikes
    const float SizeBike = 0.95f, SizeCar = 1.62f, SizeBig = 2.27f;
    const float WidthBike = 0.7f, WidthCar = 1.8f, WidthBig = 2.25f;
    TrafficProfile bigProfile;

    public static readonly Color[] LevelColors =
    {
        new Color(0.55f, 0.55f, 0.55f), new Color(0.15f, 0.45f, 0.95f), new Color(0.92f, 0.12f, 0.08f), new Color(0.62f, 0.22f, 0.88f),
    };
    public static readonly string[] LevelNames = { "L0 ngây thơ", "L1 thận trọng", "L2 ép làn", "L3 đoán L2" };

    public const int MaxLevel = 3;
    public static readonly string[] TypeNames = { "Lơ đễnh", "Thận trọng", "Hung hăng" };
    static readonly float[] TypeAccel = { 0f, -1.5f, 0.6f };       // mean acceleration seen of each type, m/s2
    const float TypeSigma = 1.0f;
    static readonly float[] TypeNose = { 0.05f, 0.02f, 0.8f };     // P(nosing in | type)
    const float StandAccel = -1.5f;     // a rival standing at its line looks like this much braking
    const float ArriveSpeed = 2f;       // m/s: arrival time = distance / max(v, this)
    const float PushSpeed = 1.1f;       // a committed L2+ speeds up this much (signal)
    const float EmergencyDecel = 3f;    // m/s2: braking harder than this for someone in the junction = near miss
    const float DeadlockWait = 1.5f;    // s both standing

    partial class Veh
    {
        public int level;                  // cognitive level 0..MaxLevel
        public int gTgt = -1;              // junction link of the running approach, -1 = none
        public float gT0, gWaitT, gHes, gPgo, gCommitT, gPat = 1f;   // gCommitT: when it committed; gPat: own patience factor
        public bool gGo, gDecided, gPush, gNose, gContested, gYielded, gDeadlock, gLastRival;
        public int gFlips, gEmerg = -1, gEvent = -1;   // gEvent: index of its last GameEvent (PET is filled in at the entry)
        public bool gTinted, gLevelSet;
        public bool big;                   // a big vehicle (scaled car)
        public bool gViol;                 // own strategy: runs red lights
        public float gThresh = 2f, gRunT = -1e9f, gNormNext;   // norm threshold, when it last ran a red, next look
        public Veh gLastLead;              // car: leader of the last step (cut-in statistics)
        public Veh gOpp, gYieldTo;         // the rival the belief is about / the one it last gave way to
        public readonly float[] gPost = new float[3];
    }

    [Serializable]
    public class GameStats
    {
        public int approaches, contested, yielded, wentFirst, deadlocks, emergencies, flips, paralysis, forced;
        public int[] spawnedBy = new int[MaxLevel + 1], approachesBy = new int[MaxLevel + 1], contestedBy = new int[MaxLevel + 1];
        public int[] yieldedBy = new int[MaxLevel + 1], wonBy = new int[MaxLevel + 1], emergBy = new int[MaxLevel + 1];
        public float[] waitBy = new float[MaxLevel + 1];
        public int bigSpawned;
        public int cutCar, cutBig, cutCarDanger, cutBigDanger;    // bikes moving in front of a rolling car / big vehicle, of them dangerous
        public double cutCarTtc, cutBigTtc;                      // sums of the real TTC at those cut-ins (finite ones)
        public int cutCarTtcN, cutBigTtcN;
        public double carTime, bigTime;                          // s on the road (rates per vehicle-hour)
        public int gapAsked, gapVetoed;                          // diagnostics: gap-acceptance checks (per step, not per event)
        // red lights by own strategy [0 complier, 1 violator]
        public int[] sigApproachBy = new int[2], redRunsBy = new int[2], emergByStrat = new int[2], petSeriousByStrat = new int[2];
        public double[] redWaitBy = new double[2];
        public int redRunsSpont, redRunsSocial, violSpawned;
        public List<RedRun> redRuns = new List<RedRun>();
        public int entries, petSerious;                          // junction entries with a PET, of them under petSerious s
        public int[] petSeriousBy = new int[MaxLevel + 1];
        public double petSum;
        public int[] yieldTo = new int[(MaxLevel + 1) * (MaxLevel + 1)];   // [mine * 4 + rival]: lost a contest against a rival of that level
        public int[] wins = new int[(MaxLevel + 1) * (MaxLevel + 1)];      // [mine * 4 + rival]: won a contest against a rival of that level
        public List<GameEvent> events = new List<GameEvent>();
    }

    /// One approach to a junction link that ended with the driver entering it (Step 3 writes these to CSV).
    [Serializable]
    public struct GameEvent
    {
        public float t, wait, pGo, pet;                   // pet: s, -1 = no conflicting link used before / not entered yet
        public int veh, level, rivalLevel, link, flips;   // rivalLevel -1 = nobody contested
        public bool car, contested, yielded, deadlock, emergency, forced;
    }

    /// One red light run: when, on which lane, which cycle of its junction clock, whether the crowd made the driver do it.
    [Serializable]
    public struct RedRun { public float t, seenShare; public int lane, cycle, veh, level; public bool social, violator; }

    [NonSerialized] public GameStats gameStats = new GameStats();
    System.Random normRng;         // own generator: the red-light draws do not shift the level draws of the other steps
    System.Random gameRng;
    const int MaxEvents = 50000;

    void GameInit()
    {
        gameRng = new System.Random(seed * 7919 + 13);
        normRng = new System.Random(seed * 31 + 7);
        gameStats = new GameStats();
        linkLeft = new float[net.lanes.Count];
        for (int i = 0; i < linkLeft.Length; i++) linkLeft[i] = float.NegativeInfinity;
    }

    float[] linkLeft;              // per link: when the last vehicle drove off it

    /// Move: a vehicle drove off link `lane`.
    void GameLeftLink(int lane) { if (linkLeft != null && lane < linkLeft.Length) linkLeft[lane] = time; }

    /// Move: vehicle a drove onto junction link `lane`: post-encroachment time against the conflicting links (0 = one is
    /// still occupied).
    void GameEnteredLink(Veh a, int lane)
    {
        var conf = net.lanes[lane].conflicts;
        if (conf == null || conf.Length == 0 || linkLeft == null) return;
        float last = float.NegativeInfinity;
        bool occupied = false;
        foreach (int c in conf)
        {
            if (byLane[c].Count > 0) foreach (var o in byLane[c]) if (o != a && o.active && o.lane == c) { occupied = true; break; }
            last = Mathf.Max(last, linkLeft[c]);
        }
        float pet = occupied ? 0f : time - last;
        if (float.IsInfinity(pet) || pet > 30f) return;                // nobody used a conflicting link lately
        var g = gameStats;
        g.entries++;
        g.petSum += pet;
        if (pet < petSerious) { g.petSerious++; g.petSeriousBy[a.level]++; g.petSeriousByStrat[a.gViol ? 1 : 0]++; }
        if (a.gEvent >= 0 && a.gEvent < g.events.Count && g.events[a.gEvent].link == lane)
        {
            var ev = g.events[a.gEvent];
            ev.pet = pet;
            g.events[a.gEvent] = ev;
        }
    }

    // ------------------------------------------------------------------ big vehicles + size-speed illusion (step 4)
    /// The longest vehicle there can be (search windows that assume the longest leader).
    float MaxLen => gameOn && bigShare > 0f ? BigLen : CarLen;

    /// Body half width (contact statistics).
    static float HalfWidth(Veh a) => a.big ? 0.5f * WidthBig : a.car ? 0.9f : 0.35f;

    static float SizeOf(Veh a) => a.big ? SizeBig : a.car ? SizeCar : SizeBike;
    static float WidthOf(Veh a) => a.big ? WidthBig : a.car ? WidthCar : WidthBike;

    /// A car of random traffic becomes a big vehicle (bigShare, game on) or back to a car.
    void GameSize(Veh a)
    {
        bool big = gameOn && bigShare > 0f && a.car && a.route == null && gameRng.NextDouble() < bigShare;
        if (big == a.big) { if (big) a.own = BigProfile(); return; }
        a.big = big;
        a.len = big ? BigLen : CarLen;
        if (big) a.own = BigProfile();                     // back to a car: own was already reset (ResetVeh) or is the person's
        Go(a.slot).transform.localScale = big ? BigScale : Vector3.one;
        if (big) gameStats.bigSpawned++;
    }

    TrafficProfile BigProfile()
    {
        bigProfile = carProfile.Clone();                   // follows edits of the car behaviour
        bigProfile.accel *= 0.6f;
        bigProfile.brake *= 0.6f;
        bigProfile.maxKmh *= 0.9f;
        bigProfile.sideGap += 0.5f * (WidthBig - WidthCar);
        return bigProfile;
    }

    /// Optical time-to-contact (David Lee's tau) of a vehicle of width w, d m away, closing at v m/s: theta / dtheta/dt,
    /// theta = 2 atan(w / 2d). The size-speed illusion scales the perceived expansion rate by (bike size / its size)^illusionK.
    public float PerceivedTtc(float w, float size, float d, float v)
    {
        if (v <= 0.01f) return float.PositiveInfinity;
        d = Mathf.Max(d, 0.05f);
        float theta = 2f * Mathf.Atan(w / (2f * d));
        float rate = w * v / (d * d + 0.25f * w * w);      // d(theta)/dt for d' = -v
        float tau = theta / rate;
        return tau * Mathf.Pow(size / SizeBike, illusionK);
    }

    /// Perceived / real TTC of a car and of a big vehicle with the current illusionK (window).
    public float IllusionCar => Mathf.Pow(SizeCar / SizeBike, illusionK);
    public float IllusionBig => Mathf.Pow(SizeBig / SizeBike, illusionK);

    /// Factor by which a rider overestimates the arrival time of vehicle o (1 = correct).
    float IllusionFactor(Veh o) => illusionK > 0f ? Mathf.Pow(SizeOf(o) / SizeBike, illusionK) : 1f;

    /// Gap acceptance (gameOn + gapRuleOn): bike b does not move in front of vehicle c, `gap` m behind it in that column, when the
    /// TTC it perceives (tau + illusion) is shorter than it accepts (calm .. bold).
    bool GameCutVeto(Veh b, Veh c, float gap)
    {
        gameStats.gapAsked++;
        float closing = c.v - b.v;
        if (closing <= 0.1f) return false;
        bool veto = gap <= 0f || PerceivedTtc(WidthOf(c), SizeOf(c), gap, closing) < Mathf.Lerp(acceptCalm, acceptBold, Bold(b));
        if (veto) gameStats.gapVetoed++;
        return veto;
    }

    /// Car / big vehicle a (Accel, after the leaders are known): a bike that came sideways into its column this step is a cut-in;
    /// its real TTC is recorded.
    void GameCutInCheck(Veh a)
    {
        var nb = a.leadKind == 1 ? a.leadVeh : null;
        var last = a.gLastLead;
        a.gLastLead = nb;
        if (nb == null || nb.car || nb == last || a.v < 1f) return;
        float off = LatOffset(a, nb);
        if (float.IsNaN(off)) return;
        float g = SideGap(a, nb);
        float before = nb.latPrev + off - a.latPrev, now = nb.lat + off - a.lat;   // bike - car, sideways
        if (Mathf.Abs(before) < g || Mathf.Abs(now) >= g) return;   // was already in front / is not in front
        // the bike moved in (towards the car's centre line, faster than the car moved sideways), not the car onto it
        if (nb.latV * now >= 0f || Mathf.Abs(nb.latV) < 0.15f || Mathf.Abs(a.latV) >= Mathf.Abs(nb.latV)) return;
        float closing = a.v - nb.v;
        if (a.leadGap > 30f || closing < 0.3f) return;              // far, or not rolling up on it
        float ttc = a.leadGap / closing;
        var s = gameStats;
        bool danger = ttc < cutDanger;
        if (a.big)
        {
            s.cutBig++; if (danger) s.cutBigDanger++;
            if (!float.IsInfinity(ttc)) { s.cutBigTtc += Mathf.Min(ttc, 20f); s.cutBigTtcN++; }
        }
        else
        {
            s.cutCar++; if (danger) s.cutCarDanger++;
            if (!float.IsInfinity(ttc)) { s.cutCarTtc += Mathf.Min(ttc, 20f); s.cutCarTtcN++; }
        }
    }

    // ------------------------------------------------------------------ red lights: strategy + descriptive norms (step 5)
    /// Own red-light strategy and norm threshold of a new driver (own generator). u: fixed draws for a roster person.
    void RollNorm(Veh a, double u1 = -1, double u2 = -1)
    {
        a.gViol = (u1 >= 0 ? u1 : normRng.NextDouble()) < violShare;
        a.gThresh = Mathf.Lerp(normThreshold.x, normThreshold.y, (float)(u2 >= 0 ? u2 : normRng.NextDouble()));
        a.gRunT = -1e9f;
        a.gNormNext = 0f;
        if (a.gViol) gameStats.violSpawned++;
    }

    bool Running(Veh o) => time - o.gRunT < 4f;           // crossing on red now (seen by the others)

    /// StopsAtLight (game on, light not green, `dist` m before the stop line of lane `sl`): does the driver go anyway? Looked at
    /// once a second near the line: spontaneously (violators often, others rarely), or because enough of those facing red
    /// around it are already going (its own threshold).
    bool GameRunsRed(Veh a, int sl, float dist)
    {
        if (!redLightOn || dist > 12f || time < a.gNormNext) return false;
        a.gNormNext = time + 1f;
        float share = 0f;
        bool social = false;
        if (normsOn)
        {
            int facing = 0, running = 0;
            float r2 = normRadius * normRadius;
            var pa = net.Pos(a.lane, a.s, a.lat);
            foreach (var o in vehs)
            {
                if (!o.active || o == a) continue;
                bool run = Running(o);
                if (!run && !o.atRed) continue;
                if ((net.Pos(o.lane, o.s, o.lat) - pa).sqrMagnitude > r2) continue;
                facing++;
                if (run) running++;
            }
            share = facing > 0 ? (float)running / facing : 0f;
            social = facing >= normMinSeen && share >= a.gThresh;
        }
        bool spont = !social && normRng.NextDouble() < (a.gViol ? violRate : baseRedRate);
        if (!social && !spont) return false;
        a.gRunT = time;
        var g = gameStats;
        g.redRunsBy[a.gViol ? 1 : 0]++;
        if (social) g.redRunsSocial++; else g.redRunsSpont++;
        var ln = net.lanes[sl];
        float half = signalGreen + signalYellow + signalAllRed;
        if (g.redRuns.Count < MaxEvents)
            g.redRuns.Add(new RedRun
            {
                t = time, lane = sl, veh = a.index, level = a.level, social = social, violator = a.gViol, seenShare = share,
                cycle = Mathf.FloorToInt((time + (ln.signal - 1) * JunctionOffset) / (2f * half)),
            });
        return true;
    }

    /// Move: the vehicle passes the stop line of a signalled lane.
    void GameStopLine(Veh a) => gameStats.sigApproachBy[a.gViol ? 1 : 0]++;

    // ------------------------------------------------------------------ colours
    static MaterialPropertyBlock tintBlock;

    /// Bike / car paint and helmet in the colour of the level while the game is on; back to the materials otherwise.
    void GameTint(Veh a)
    {
        bool want = gameOn && gameColors;
        if (!want && !a.gTinted) return;
        if (tintBlock == null) tintBlock = new MaterialPropertyBlock();
        tintBlock.Clear();
        if (want)
        {
            var c = LevelColors[Mathf.Clamp(a.level, 0, MaxLevel)];
            tintBlock.SetColor("_PaintColor", c);
            tintBlock.SetColor("_BaseColor", Color.white);
        }
        var paint = a.car ? a.slot.paint : a.slot.moto != null ? a.slot.moto.paintRenderers : null;
        if (paint != null) foreach (var r in paint) if (r) r.SetPropertyBlock(want ? tintBlock : null);
        if (a.slot.rider != null)
        {
            if (want) { tintBlock.Clear(); tintBlock.SetColor("_PaintColor2", LevelColors[Mathf.Clamp(a.level, 0, MaxLevel)]); }
            foreach (var r in a.slot.rider) if (r) r.SetPropertyBlock(want ? tintBlock : null);
        }
        a.gTinted = want;
    }

    /// After gameOn / gameColors changed while running: every active vehicle (re)gets a level and its colours.
    public void GameRetint()
    {
        foreach (var a in vehs)
        {
            if (!a.active) continue;
            if (gameOn && !a.gLevelSet) { a.level = RollLevel(); a.gPat = rolledPat; RollNorm(a); a.gLevelSet = true; }
            GameTint(a);
        }
    }

    void GameReset(Veh a)
    {
        a.gTgt = -1; a.gEmerg = -1;
        a.gOpp = a.gYieldTo = null;
        a.gPush = a.gNose = false;
        a.gHes = 0f;
        a.gCommitT = -1e9f;                // a hold that did not come from the game is seen at once
        a.gEvent = -1;
        a.gLevelSet = false;
        a.gRunT = -1e9f;
        a.gViol = false;
    }

    // ------------------------------------------------------------------ levels
    /// Level (and own patience factor) of a new driver, from the game's own generator.
    int RollLevel()
    {
        rolledPat = 1f + patienceSpread * (float)(gameRng.NextDouble() * 2 - 1);
        return LevelFromU(gameRng.NextDouble());
    }
    float rolledPat = 1f;

    /// Level for a uniform draw u: fixed shares if any is set, else Poisson(gameTau) with the tail lumped into MaxLevel.
    int LevelFromU(double u)
    {
        var w = LevelWeights();
        double acc = 0;
        for (int k = 0; k < MaxLevel; k++) if (u < (acc += w[k])) return k;
        return MaxLevel;
    }

    /// Share of each level L0..L3 in new drivers (sums to 1).
    public float[] LevelWeights()
    {
        var w = new float[MaxLevel + 1];
        float tot = 0f;
        if (levelShares != null) for (int k = 0; k < Mathf.Min(levelShares.Length, w.Length); k++) tot += Mathf.Max(0f, levelShares[k]);
        if (tot > 0f)
        {
            for (int k = 0; k < Mathf.Min(levelShares.Length, w.Length); k++) w[k] = Mathf.Max(0f, levelShares[k]) / tot;
            return w;
        }
        float rest = 1f;
        for (int k = 0; k < MaxLevel; k++) { w[k] = Poisson(k, gameTau); rest -= w[k]; }
        w[MaxLevel] = Mathf.Max(0f, rest);
        return w;
    }

    static float Poisson(int k, float tau)
    {
        double f = 1;
        for (int i = 2; i <= k; i++) f *= i;
        return (float)(Math.Exp(-tau) * Math.Pow(tau, k) / f);
    }

    /// Prior belief of a level-k driver over the rival's type {distracted = L0, cautious = L1, aggressive = L2}.
    void Prior(int k, float[] post)
    {
        post[0] = post[1] = post[2] = 0f;
        if (gameModel == GameModel.LevelK) post[Mathf.Clamp(k - 1, 0, 2)] = 1f;
        else
        {
            float tot = 0f;
            for (int j = 0; j < k; j++) { float pj = Poisson(j, gameTau); post[Mathf.Min(j, 2)] += pj; tot += pj; }
            if (tot <= 0f) post[0] = 1f; else for (int t = 0; t < 3; t++) post[t] /= tot;
        }
        if (bayesOn) for (int t = 0; t < 3; t++) post[t] = (1f - bayesPriorMix) * post[t] + bayesPriorMix / 3f;
    }

    static float PGoOf(float[] post) => post[0] + post[2];

    /// The belief threshold of the payoffs: a driver goes when P(rival goes) is below it.
    public float GoThreshold => (payoffGain + payoffDelay) / Mathf.Max(1e-3f, payoffGain + payoffCrash);

    // ------------------------------------------------------------------ the junction decision (called from Accel)
    float GameZone(Veh a, TrafficProfile p) => Mathf.Min(50f, Mathf.Max(a.v * a.v / (2f * p.brake) + 3f, a.v * gameLook + 3f));

    /// Distance of b to the start of link c (0 when on it), -1 if b is not heading there.
    float DistTo(Veh b, int c)
    {
        if (b.lane == c) return 0f;
        if (net.lanes[b.lane].link) return -1f;
        float d = net.lanes[b.lane].Length - b.s;
        if (b.next == c) return d;
        if (b.next2 == c && b.next >= 0) return d + net.lanes[b.next].Length;
        return -1f;
    }

    void GameStart(Veh a, int tgt)
    {
        a.gTgt = tgt;
        a.gT0 = time;
        a.gWaitT = 0f;
        a.gFlips = 0;
        a.gDecided = a.gGo = a.gContested = a.gYielded = a.gDeadlock = false;
        a.gOpp = a.gYieldTo = null;
        a.gPgo = -1f;
        a.gNose = false;
        a.gLastRival = false;
    }

    void GameJunction(Veh a, int tgt, float dStop, TrafficProfile p, ref float ratio)
    {
        if (a.gTgt != tgt) GameStart(a, tgt);
        bool room = ExitHasRoom(a, tgt);
        var conf = net.lanes[tgt].conflicts;
        float ta = dStop / Mathf.Max(a.v, ArriveSpeed);
        bool inside = false, behind = false;
        Veh urgent = null, first = null;
        bool urgentCommitted = false;
        float best = float.MaxValue, firstT = float.MaxValue;
        if (conf != null && conf.Length > 0)
            foreach (var b in vehs)
            {
                if (!b.active || b == a) continue;
                int c = -1;
                float d = -1f;
                foreach (int x in conf) { float dx = DistTo(b, x); if (dx >= 0f) { c = x; d = dx; break; } }
                if (c < 0) continue;
                if (b.lane == c) { inside = true; continue; }
                bool committed = (b.hold == c || b.hold2 == c) && time - b.gCommitT >= commitSeen;
                float tb = d / Mathf.Max(b.v, ArriveSpeed);
                if (!a.car && b.car) tb *= IllusionFactor(b);                 // a big one seems to come later than it does
                if (!committed && tb > gameLook + criticalGap) continue;      // not in its own approach yet
                float dt = tb - ta;
                if (dt > criticalGap) continue;                               // a is clearly first
                if (dt < -criticalGap) { behind = true; if (tb < firstT) { firstT = tb; first = b; } continue; }
                // contested: the most urgent rival, a committed one first
                float key = Mathf.Abs(dt) - (committed ? 100f : 0f);
                if (key < best) { best = key; urgent = b; urgentCommitted = committed; }
            }
        if (urgent != null) a.gContested = true;
        // belief about the rival
        if (urgent != null && urgent != a.gOpp) { a.gOpp = urgent; Prior(Mathf.Max(1, a.level), a.gPost); }
        bool go;
        if (inside || !room) go = false;                                      // anyone sees a vehicle in the junction
        else if (a.force) go = true;                                          // waited past its patience
        else if (a.level == 0) go = true;                                     // naive: does not look at arriving traffic
        else if (behind && urgent == null) go = false;                        // someone clearly earlier
        else if (urgent == null) go = true;
        else if (urgentCommitted) go = false;                                 // a commitment is credible
        else
        {
            a.gPgo = PGoOf(a.gPost);
            go = a.gPgo < GoThreshold;
            if (behind) go = false;
        }
        // Leader / Follower switching costs a moment of hesitation, the decision is frozen meanwhile; only a decision that was
        // made about a rival is switched (going on an empty road and then seeing someone is just a reaction)
        bool rival = urgent != null || first != null;
        if (!inside && room && !a.force && a.gDecided && a.gLastRival && go != a.gGo)
        {
            if (switchCostOn && a.gHes > 0f) go = a.gGo;
            else
            {
                a.gFlips++;
                gameStats.flips++;
                if (switchCostOn) a.gHes = switchCost;
            }
        }
        a.gGo = go;
        a.gDecided = true;
        a.gLastRival = rival;
        bool bully = commitOn && a.level >= 2;
        a.gPush = go && bully;
        if (go)
        {
            a.gNose = false;
            bool pointOfNoReturn = dStop < a.v * a.v / (2f * p.brake) + 3f;
            bool early = bully && dStop < a.v * commitTime + 3f;
            if (pointOfNoReturn || early || a.force)
            {
                Reserve(a, tgt);
                a.gCommitT = time;
                if (a.force) { stats.forced++; gameStats.forced++; }
                GameEnd(a);
            }
            return;
        }
        a.blocked = true;
        a.waitSignalled = net.lanes[tgt].signalled || !room;
        if (urgent != null || first != null) { a.gYielded = true; a.gYieldTo = urgent ?? first; }
        a.gNose = bully && a.v < 0.5f && !inside;
        Lead(a, ref ratio, dStop - 0.5f * a.len - 0.1f + (a.gNose ? noseIn : 0f), 0f, null, 3);
    }

    /// A driver that already holds its link but is not in it yet brakes for someone inside a conflicting link if it still can.
    void GameEmergency(Veh a, int tgt, float dStop, ref float ratio)
    {
        if (a.lane == tgt || (a.hold != tgt && a.hold2 != tgt)) return;
        var conf = net.lanes[tgt].conflicts;
        if (conf == null) return;
        bool inside = false;
        foreach (int c in conf) if (byLane[c].Count > 0) { inside = true; break; }
        if (!inside) return;
        float gap = dStop - 0.5f * a.len - 0.1f;
        if (gap <= 0.2f || gap < a.v * a.v / (2f * 7f)) return;               // too late to stop: goes through
        Lead(a, ref ratio, gap, 0f, null, 3);
        if (a.gEmerg != tgt && a.v * a.v / (2f * gap) > EmergencyDecel)
        {
            a.gEmerg = tgt;
            gameStats.emergencies++;
            gameStats.emergBy[a.level]++;
            gameStats.emergByStrat[a.gViol ? 1 : 0]++;
        }
    }

    /// The approach ended: the driver committed to / entered its link. A contest (a rival within criticalGap) is won when the
    /// last contested rival has not committed yet, lost when it committed / entered first.
    void GameEnd(Veh a)
    {
        if (a.gTgt < 0) return;
        var g = gameStats;
        int k = a.level;
        g.approaches++; g.approachesBy[k]++;
        g.waitBy[k] += a.gWaitT;
        var o = a.gOpp;
        bool contested = o != null;
        bool won = false;
        if (contested)
        {
            g.contested++; g.contestedBy[k]++;
            won = o.active && o.gTgt >= 0 && Array.IndexOf(net.lanes[a.gTgt].conflicts, o.gTgt) >= 0;
            if (won) { g.wentFirst++; g.wonBy[k]++; g.wins[k * (MaxLevel + 1) + o.level]++; }
            else { g.yielded++; g.yieldedBy[k]++; g.yieldTo[k * (MaxLevel + 1) + o.level]++; }
        }
        a.gYielded = contested && !won;
        if (a.gFlips >= 3) g.paralysis++;
        a.gEvent = g.events.Count < MaxEvents ? g.events.Count : -1;
        if (g.events.Count < MaxEvents)
            g.events.Add(new GameEvent
            {
                t = time, wait = a.gWaitT, pGo = a.gPgo, pet = -1f, veh = a.index, level = k, link = a.gTgt, flips = a.gFlips, car = a.car,
                rivalLevel = o != null ? o.level : -1,
                contested = contested, yielded = a.gYielded, deadlock = a.gDeadlock, emergency = a.gEmerg == a.gTgt, forced = a.force,
            });
        a.gTgt = -1;
        a.gPush = a.gNose = false;
    }

    /// Per step, before moving: hesitation clock, waiting time, Bayes update, deadlock detection.
    void GameMove(Veh a, float dt)
    {
        if (a.gHes > 0f) a.gHes -= dt;
        if (a.car) { if (a.big) gameStats.bigTime += dt; else gameStats.carTime += dt; }
        if (a.atRed && a.v < 0.5f) gameStats.redWaitBy[a.gViol ? 1 : 0] += dt;
        if (a.gTgt < 0) return;
        bool standing = a.blocked && a.v < 0.5f;
        if (standing) a.gWaitT += dt;
        var o = a.gOpp;
        if (o == null || !o.active) return;
        if (bayesOn && a.level > 0) Observe(a, o, dt);
        if (!a.gDeadlock && standing && o.blocked && o.v < 0.5f && o.gOpp == a && o.gTgt >= 0
            && a.gWaitT > DeadlockWait && o.gWaitT > DeadlockWait)
        {
            if (!o.gDeadlock) gameStats.deadlocks++;
            a.gDeadlock = o.gDeadlock = true;
        }
    }

    void Observe(Veh a, Veh o, float dt)
    {
        float x = (o.v < 0.5f ? StandAccel : o.acc) + bayesNoise * Gauss();
        float w = dt / Mathf.Max(0.05f, bayesRate);
        float tot = 0f;
        for (int t = 0; t < 3; t++)
        {
            float z = (x - TypeAccel[t]) / TypeSigma;
            float like = Mathf.Exp(-0.5f * z * z);
            if (o.gNose) like *= TypeNose[t];
            a.gPost[t] = Mathf.Max(1e-4f, a.gPost[t] * Mathf.Pow(like, w));
            tot += a.gPost[t];
        }
        for (int t = 0; t < 3; t++) a.gPost[t] /= tot;
        a.gPgo = PGoOf(a.gPost);
    }

    float Gauss()
    {
        double u1 = 1.0 - gameRng.NextDouble(), u2 = gameRng.NextDouble();
        return (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
    }

    // ------------------------------------------------------------------ tools / experiments
    /// Puts one vehicle on `lane` at `s` with speed `v`, heading to link `next`, with cognitive level `level` (scripted
    /// scenarios). Returns its index, -1 if no free vehicle of that kind.
    public int SpawnScripted(int lane, float s, float v, int next, int level, bool car = false, bool big = false)
    {
        Veh a = FreeVeh(car || big);
        if (a == null) return -1;
        Activate(a);
        ResetVeh(a, lane, s);
        a.person = -1; a.route = null;
        if (a.car)
        {
            a.big = big;
            a.len = big ? BigLen : CarLen;
            a.own = big ? BigProfile() : null;
            Go(a.slot).transform.localScale = big ? BigScale : Vector3.one;
        }
        a.next = next;
        a.roll = 0.5f;
        a.boldU = 0.5f;
        a.latT = a.lat = a.latPrev = 0f;
        a.v = v;
        a.onFly = net.lanes[lane].fly;
        RollLevel();
        a.gPat = rolledPat;
        RollNorm(a);
        a.level = Mathf.Clamp(level, 0, MaxLevel);
        a.gLevelSet = true;
        gameStats.spawnedBy[a.level]++;
        GameTint(a);
        Go(a.slot).SetActive(true);
        stats.spawned++;
        return a.index;
    }

    /// Size of the vehicle pool (indices for GetInfo / GameStateOf).
    public int PoolSize => vehs.Count;

    /// Cognitive level of vehicle i, -1 if inactive.
    public int LevelOf(int i) => i >= 0 && i < vehs.Count && vehs[i].active ? vehs[i].level : -1;

    /// What the game layer shows of one vehicle (window / Scene-view labels).
    public struct GameInfo
    {
        public int level;
        public bool inGame, going, yielding, committed, nose, contested;
        public float pGo, hesitate, wait;          // pGo: belief that its rival goes, -1 = no rival
        public float pDistracted, pCautious, pAggressive;
        public Vector3 pos, rivalPos;
        public bool hasRival, runningRed, violator;
    }

    public bool GameStateOf(int i, out GameInfo g)
    {
        g = default;
        if (i < 0 || i >= vehs.Count || !vehs[i].active) return false;
        var a = vehs[i];
        g.level = a.level;
        g.pos = net.Pos(a.lane, a.s, a.lat);
        g.committed = time - a.gCommitT < 3f && (a.hold >= 0 || net.lanes[a.lane].link);
        g.hesitate = Mathf.Max(0f, a.gHes);
        g.runningRed = Running(a);
        g.violator = a.gViol;
        if (a.gTgt < 0) return true;
        g.inGame = true;
        g.going = a.gGo;
        g.yielding = a.blocked;
        g.nose = a.gNose;
        g.contested = a.gContested;
        g.wait = a.gWaitT;
        g.hasRival = a.gOpp != null && a.gOpp.active;
        g.pGo = g.hasRival ? PGoOf(a.gPost) : -1f;
        g.pDistracted = a.gPost[0]; g.pCautious = a.gPost[1]; g.pAggressive = a.gPost[2];
        if (g.hasRival) g.rivalPos = net.Pos(a.gOpp.lane, a.gOpp.s, a.gOpp.lat);
        return true;
    }

    /// Two source lanes at right angles whose straight links cross (laneA, linkA, laneB, linkB), for scripted pairs.
    public bool FindCrossing(out int la, out int ka, out int lb, out int kb)
    {
        la = ka = lb = kb = -1;
        var straight = new List<(int lane, int link)>();
        for (int i = 0; i < net.lanes.Count; i++)
        {
            var l = net.lanes[i];
            if (l.link || l.next == null) continue;
            foreach (int n in l.next) if (net.lanes[n].link && Mathf.Abs(net.lanes[n].turn) < 30f) straight.Add((i, n));
        }
        foreach (var a in straight)
            foreach (var b in straight)
            {
                if (a.lane == b.lane || net.lanes[a.link].conflicts == null || Array.IndexOf(net.lanes[a.link].conflicts, b.link) < 0) continue;
                var da = net.Dir(a.lane, net.lanes[a.lane].Length - 1f);
                var db = net.Dir(b.lane, net.lanes[b.lane].Length - 1f);
                if (Mathf.Abs(Vector3.Dot(da, db)) > 0.3f) continue;          // not at right angles
                if (net.lanes[a.lane].Length < 50f || net.lanes[b.lane].Length < 50f) continue;
                la = a.lane; ka = a.link; lb = b.lane; kb = b.link;
                return true;
            }
        return false;
    }

    /// Demo: two vehicles of the given levels `dist` m before crossing straight links at `v` m/s (B `aheadB` m nearer).
    /// Returns false when the map has no such crossing or the pool is empty.
    /// kindB: 0 bike, 1 car, 2 big vehicle.
    public bool SpawnPair(int levelA, int levelB, out int a, out int b, float dist = 40f, float v = 8f, float aheadB = 0f, int kindB = 0)
    {
        a = b = -1;
        if (!FindCrossing(out int la, out int ka, out int lb, out int kb)) return false;
        a = SpawnScripted(la, net.lanes[la].Length - dist, v, ka, levelA);
        b = SpawnScripted(lb, net.lanes[lb].Length - dist + aheadB, v, kb, levelB, kindB >= 1, kindB == 2);
        Pose();
        return a >= 0 && b >= 0;
    }

    /// All recorded approaches as CSV (one row per driver entering a junction link).
    public string EventsCsv()
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var sb = new System.Text.StringBuilder("t_s,vehicle,kind,level,rival_level,contested,won,gave_way,wait_s,flips,p_rival_goes,deadlock,emergency_brake,forced,pet_s,link\n");
        foreach (var e in gameStats.events)
            sb.Append(string.Join(",", e.t.ToString("F2", inv), e.veh, e.car ? "car" : "bike", e.level, e.rivalLevel, e.contested ? 1 : 0,
                                  e.contested && !e.yielded ? 1 : 0, e.yielded ? 1 : 0, e.wait.ToString("F2", inv), e.flips,
                                  e.pGo >= 0f ? e.pGo.ToString("F3", inv) : "", e.deadlock ? 1 : 0, e.emergency ? 1 : 0, e.forced ? 1 : 0,
                                  e.pet >= 0f ? e.pet.ToString("F2", inv) : "", e.link)).Append('\n');
        return sb.ToString();
    }

    public string GameSummary()
    {
        var g = gameStats;
        var sb = new System.Text.StringBuilder();
        sb.Append($"game {gameModel} tau {gameTau:F1} bayes {bayesOn} commit {commitOn} switch {switchCostOn} | approaches {g.approaches}, contested {g.contested}, " +
                  $"went first {g.wentFirst}, gave way {g.yielded}, deadlocks {g.deadlocks}, emergency brakes {g.emergencies}, flips {g.flips}, " +
                  $"paralysis {g.paralysis}, forced {g.forced}, link contacts {stats.contactsLink}, " +
                  $"PET < {petSerious:F1} s {g.petSerious}/{g.entries} (mean PET {(g.entries > 0 ? g.petSum / g.entries : 0):F2} s)");
        sb.Append($"\n  illusion k {illusionK:F2} (car x{Mathf.Pow(SizeCar / SizeBike, illusionK):F2}, big x{Mathf.Pow(SizeBig / SizeBike, illusionK):F2}), " +
                  $"gap rule {gapRuleOn}, big vehicles {g.bigSpawned} | cut-ins in front of cars {g.cutCar} (TTC < {cutDanger:F1} s: {g.cutCarDanger}, " +
                  $"mean TTC {(g.cutCarTtcN > 0 ? g.cutCarTtc / g.cutCarTtcN : 0):F2} s), of big vehicles {g.cutBig} (dangerous {g.cutBigDanger}, " +
                  $"mean TTC {(g.cutBigTtcN > 0 ? g.cutBigTtc / g.cutBigTtcN : 0):F2} s)");
        if (redLightOn)
            sb.Append($"\n  red lights: violators {g.violSpawned}, runs {g.redRunsSpont} on their own + {g.redRunsSocial} following the crowd " +
                      $"(compliers {g.redRunsBy[0]}, violators {g.redRunsBy[1]}), crossed on red {stats.redCrossed}, stop-line passes " +
                      $"{g.sigApproachBy[0]} / {g.sigApproachBy[1]}, red wait {g.redWaitBy[0]:F0} / {g.redWaitBy[1]:F0} s");
        for (int k = 0; k <= MaxLevel; k++)
        {
            if (g.approachesBy[k] == 0) continue;
            sb.Append($"\n  L{k}: spawned {g.spawnedBy[k]}, approaches {g.approachesBy[k]}, contested {g.contestedBy[k]}, won {g.wonBy[k]}, gave way {g.yieldedBy[k]}, " +
                      $"emergency {g.emergBy[k]}, mean wait {g.waitBy[k] / g.approachesBy[k]:F2} s, won vs L0..L3 [");
            for (int j = 0; j <= MaxLevel; j++) sb.Append(j > 0 ? " " : "").Append(g.wins[k * (MaxLevel + 1) + j]);
            sb.Append("] lost vs [");
            for (int j = 0; j <= MaxLevel; j++) sb.Append(j > 0 ? " " : "").Append(g.yieldTo[k * (MaxLevel + 1) + j]);
            sb.Append("]");
        }
        return sb.ToString();
    }
}
