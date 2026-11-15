using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// TRAFFIC T3: all traffic of an area in ONE MonoBehaviour (no per-vehicle Update): motorbikes follow the lanes of
/// the TrafficNet (Map/pipeline/traffic.py), pooled MotoRigs with a rider each.
///  - car following: IDM (intelligent driver model) on the vehicle ahead on the lane, on the next lane and past a
///    junction link; Hanoi style: every bike keeps its own lateral offset in the lane and only follows a vehicle
///    that overlaps it sideways, so two bikes can ride side by side;
///  - junctions without lights: a vehicle reserves its link when it must stop or go (stopping distance + margin);
///    a link whose conflicting links (cross / merge) are held by someone else is a stop line; waiting more than
///    TrafficProfile.patience s forces the entry (no gridlock);
///  - traffic lights (Map/pipeline/signals.py): a lane with `signal` has a stop line at stopS, red in its phase of the
///    junction clock (two phases, opposite approaches together); the poles only show the clock. A vehicle stops unless it
///    is too close to brake when the light changes (it then clears the junction) or it rolled runRedChance; forcing a
///    junction after `patience` is about giving way, it never crosses a red;
///  - speeds: random factor of the profile's max speed, limited by the lane / link speed (curves);
///  - behaviour per vehicle kind: motoProfile / carProfile (Plan TB), read every step, editable live in the window
///    Hanoi/Flyover Test/Traffic/Behaviour;
///  - spawn at the lanes that enter at the map edge, despawn at the exits; every spawn re-rolls bike paint,
///    shirt and helmet from the pooled materials;
///  - roster (Plan GATE R1, `roster`, TrafficRoster): when it has people, a vehicle is a person: it appears at its departure
///    time at the start of the route of its leg (also in the middle of a lane), follows the stored lanes and keeps its look;
///    at the end of a leg it parks (vanishes) for the leg's dwell, then sets off again. Nobody is spawned at random and
///    Choose() is not used. No free vehicle or no room at the start = the person waits; the delay is measured.
///    Maps without a roster run exactly as before;
///  - bikes of a roster weave (Plan GATE S2): every so often a bike looks for the place across its lane with the longest clear road
///    ahead and moves there (only while rolling, never through someone beside it). Bikes going to the same junction link may
///    stay side by side up to the stop line. A bike that stays blocked moves over to a parallel lane of the same road when that one is
///    clearer and it can get back to its route (or to the same end) from there; the rest of its route is replaced by that way;
///  - changing route (Plan GATE R4): every lane keeps a smoothed mean speed (an empty lane counts as free flow). A person with
///    alternatives looks once at each lane where their route and an alternative split, shortly before the junction reservation,
///    and moves over only if the time still to go is shorter by both thresholds of the roster. No randomness: the same
///    situation gives the same answer. Smoothing, a limit per leg, a pause between changes and thresholds that differ per
///    person keep a whole column from changing at once;
///  - each bike is placed from its two axle points on the lane (slopes of the flyover), leans / steers with the
///    curvature (MotoRig.LeanFor / SteerFor).
/// Play mode: Start populates (a timetable starts empty), Update steps. Editor tools: Init / Populate / Simulate / Pose.
/// </summary>
public class TrafficSystem : MonoBehaviour
{
    [Serializable]
    public class Slot { public MotoRig moto; public Renderer[] rider; public CarRig car; public Renderer[] paint; }   // a bike + rider, or a car

    [Serializable]
    public class Stats
    {
        public int spawned, finished, deadEnds, flyEnters, forced, collisionFrames, redCrossed;
        public float minDist = 99f, speedTime, vehTime, maxWait;
        public List<string> overlaps = new List<string>();     // the first few vehicle pairs closer than 0.8 m (debug)
        // roster (Plan GATE R1); a trip = one leg of a person
        public int tripsStarted, tripsDone, offRoute, maxActive, maxWaiting, reconnected;
        public float delaySum, delayMax, tripTimeSum;
        // change of route (Plan GATE R4)
        public int switches, switchedBack, departChoices, laneChanges;
        public float savedSum;                                  // seconds of estimated gain of all the changes
        public List<string> switchLog = new List<string>();     // the first few changes (debug)
        public List<string> rosterErrors = new List<string>();  // routes that cannot be connected, people that cannot go
        public float AvgKmh => vehTime > 0f ? speedTime / vehTime * 3.6f : 0f;
    }

    public TrafficNet net = new TrafficNet();
    public List<Slot> slots = new List<Slot>();
    [Tooltip("Paint materials M_Moto_0..5; rider materials [shirt * helmets + helmet].")]
    public Material[] bikeMats, riderMats, carMats;
    public int helmets = 6;
    public float[] paintWeights, shirtWeights, helmetWeights, carWeights;
    [Range(0f, 1f)] public float carShare = 0.15f;
    public int targetCount = 40;
    public int seed = 7;
    [Tooltip("Who drives when and where (Plan GATE R1). None = random traffic.")]
    public TrafficRoster roster;
    [Tooltip("Seconds of random shift of every planned departure (0 = exactly the timetable); the shift depends on the seed.")]
    public float departJitter = 0f;
    [Range(1, 8), Tooltip("Timetable: simulated seconds per real second.")]
    public int speedUp = 1;
    public Vector2 spawnInterval = new Vector2(1f, 2.5f);
    public TrafficProfile motoProfile = TrafficProfile.Moto(), carProfile = TrafficProfile.Car();
    [Serializable]
    public class SignalPole { public TrafficSignal sig; public int junction, phase; }
    [Tooltip("The poles of Traffic.unity; they show the junction clock, the lanes carry the rule.")]
    public List<SignalPole> poles = new List<SignalPole>();
    public bool useSignals = true;
    [Tooltip("Seconds of green and yellow of a phase, and of all red between two phases.")]
    public float signalGreen = 20f, signalYellow = 3f, signalAllRed = 1f;
    [Range(0f, 1f), Tooltip("Share of the vehicles that ignore a light that is not green.")]
    public float runRedChance = 0f;
    [Tooltip("Count vehicles in contact (statistics only, O(N^2): off in play mode, on in the editor tests).")]
    public bool measure = true;

    const float BikeLen = 1.9f, CarLen = 4.6f;
    const float JunctionZone = 15f;       // m before a lane's end where bikes stop passing each other
    const float ShortLane = 20f;          // m: a lane this short before a junction link is looked through
    const float Margin = 0.55f;           // lane edge kept free by the lateral offsets (half bike width + a little)
    const float SignalLook = 60f;         // m: a stop line further than this is not looked at yet
    const float SignalHardBrake = 6f;     // m/s2: a red is obeyed up to this braking (yellow: 1.5 x the comfortable one)
    const float JunctionOffset = 13f;     // s: the clocks of neighbouring signalled junctions do not switch together

    class Veh
    {
        public Slot slot;
        public int index, laneIdx;             // place in the pool, place in the lane's list (sorted by s)
        public int lane = -1, next = -1, next2 = -1, prev = -1, hold = -1, hold2 = -1;   // links held: the one on / next, and a second one ahead
        public float s, v, acc, roll, latFrac, lat, wait, steer, lean, steerT, leanT, dist;
        public bool active, force, blocked, onFly, car;
        public float len = BikeLen;
        // what the last Accel found (read-only State of Plan TB2): the wanted speed and the tightest constraint ahead
        public float wanted, leadGap, leadV;
        public int leadKind;       // 0 free road, 1 vehicle ahead, 2 slower lane / curve ahead, 3 stop line of a junction, 4 red light
        public Veh leadVeh;
        public int sigSeen = -1, sigGo = -1;   // lane of the light already rolled for / the light this vehicle goes through
        public bool atRed, waitSignalled;      // waitSignalled: blocked by a link of a signalled junction
        public int person = -1, leg, pos;      // roster: who this is, which leg, index of `lane` in the route
        public int[] route;                    // null = random traffic (Choose)
        public float endS = -1f;               // m on the last lane where the route ends; < 0 = the end of that lane
        public LiveRoute live;                 // the route this trip is on (until it changes lane the lanes are the same)
        public int fromLane = -1, laneChanges; // lane left while still drifting across; lane changes in this leg
        public float fromOffset, lastLane;     // sideways position on fromLane = lat + fromOffset; time of the last lane change
        public LiveSet set;                    // the routes this leg can switch between; null = only one
        public int routeIdx, prevRoute, branchI, switches;   // route in the set, the one left last, next split to look at, changes in this leg
        public float lastSwitch, tripT0, startDelay;   // time of the last change, planned start of the trip, s it set off late
    }

    /// Read-only State of one vehicle (Plan TB2), see GetInfo.
    public struct VehicleInfo
    {
        public bool active, car, isLink, onFly, blocked, forced, atRed;
        public int lane, leadKind;                 // leadKind: 0 free road, 1 vehicle, 2 slower lane / curve, 3 junction stop line, 4 red light
        public float speed, wanted, accel, lat, wait, patience, leadGap, leadSpeed;
        public Vector3 pos, fwd, leadPos;
    }

    /// Changes at every Init: a vehicle index picked earlier is meaningless afterwards.
    public int generation;

    static GameObject Go(Slot sl) => sl.car != null ? sl.car.gameObject : sl.moto.gameObject;
    static float Half(Veh a, Veh o) => 0.5f * (a.len + o.len);
    TrafficProfile P(Veh a) => a.car ? carProfile : motoProfile;
    float SideGap(Veh a, Veh o) => Mathf.Max(P(a).sideGap, P(o).sideGap);
    /// Speed the vehicle wants under a lane / link speed limit.
    float Wanted(Veh a, float laneSpeed)
    {
        var p = P(a);
        return Mathf.Min(laneSpeed * p.limitFactor, p.MaxSpeed) * Mathf.Lerp(p.factorMin, p.factorMax, a.roll);
    }

    public Stats stats = new Stats();
    System.Random rng;
    readonly List<Veh> vehs = new List<Veh>();
    readonly SortedSet<int> freeBikes = new SortedSet<int>(), freeCars = new SortedSet<int>();   // lowest place first: always the same vehicle for the same situation
    int activeN;
    int[] holders;
    List<Veh>[] byLane;
    List<int> sources = new List<int>();
    float spawnTimer, time;

    class Planned { public int person, leg, route = -1; public float t; }   // route: in the set of the leg, -1 = not chosen yet
    class LiveRoute { public int[] lanes; public float startS, endS; public RosterRoute src; public HashSet<int> endLanes; }   // endLanes: lanes that also reach a node at the end
    class Adjacent { public int lane; public float offset; }                  // a parallel lane of the same road; offset: m to its centre, + = to the right
    class LanePath { public int[] route; public bool endFree; }
    class Branch { public int pos; public int[] alt, altPos; }                // at index `pos` of a route: other routes of the set, and the index there
    class LiveSet { public LiveRoute[] routes; public Branch[][] branches; }  // per route, sorted by pos; shared by everyone with the same routes
    class LiveLeg { public LiveSet set; public float dwell; }
    class LivePerson { public RosterPerson src; public LiveLeg[] legs; public int switches; }
    readonly List<LivePerson> people = new List<LivePerson>();
    bool rosterOn, anyAlternative;
    float clockStart;
    float[] laneV;                 // smoothed mean speed per lane, m/s
    float sampleLeft;
    int stepCount;
    public const float FlowBin = 30f;   // s: the lane counters are kept every so often (Plan GATE G4)
    int[] laneEntered, laneLeft;        // vehicles that came onto each lane (at its start, or setting off) / drove off its end
    readonly List<int[]> flowHistory = new List<int[]>();   // per finished bin: laneEntered then laneLeft
    float flowNext;
    Adjacent[][] adjacent;              // per lane
    readonly Dictionary<(int[], int, int), LanePath> rejoined = new Dictionary<(int[], int, int), LanePath>();
    const float LaneChangeNeed = 12f;   // m: only a bike with less clear road than this looks at the next lane
    const float LaneGain = 6f;          // m: the next lane must offer this much more clear road
    const float LaneCool = 8f;          // s between two lane changes of a bike
    const int LaneMax = 4;              // lane changes per leg
    const float LaneEndKeep = 25f;      // m before the end of a lane no one changes any more
    const float LaneMinSpeed = 1f;      // m/s: standing bikes stay where they are
    const int SeekEvery = 8;            // steps between two looks of a bike for a better place across the lane
    const float SeekLook = 30f;         // m: road clear this far ahead is as good as open
    const float SeekHysteresis = 1.5f;  // m: a new place must be this much better
    const float SeekCost = 0.5f;        // m of clear road a metre of moving sideways is worth
    const float RollingForSide = 1.5f;  // m/s: full sideways speed from this speed on, none when standing
    readonly List<float> seekPlaces = new List<float>();
    readonly HashSet<int> closed = new HashSet<int>();
    const float SampleEvery = 2f, SpeedTau = 25f;   // s: how often the lane speeds are sampled, and their smoothing time
    const float JamFloor = 0.5f;                    // m/s: a standing lane is not an infinite wait
    const float DecideDist = 30f, DecideMargin = 13f;   // m: looked at this far before the end of the lane, or the braking distance + margin
    readonly List<Planned> pending = new List<Planned>();      // not due yet, latest first (the next one is at the end)
    readonly List<Planned> due = new List<Planned>();          // due, waiting for a vehicle or for room on the lane
    readonly HashSet<int> startBlocked = new HashSet<int>();   // start lanes where someone is already waiting (first come first served)

    public int ActiveCount => activeN;
    public int ActiveCars { get { int n = 0; foreach (var a in vehs) if (a.active && a.car) n++; return n; } }

    // ------------------------------------------------------------------ setup
    public void Init()
    {
        rng = new System.Random(seed);
        generation++;
        vehs.Clear();
        freeBikes.Clear();
        freeCars.Clear();
        activeN = 0;
        foreach (var sl in slots)
        {
            if (sl.moto == null && sl.car == null) continue;
            (sl.car != null ? freeCars : freeBikes).Add(vehs.Count);
            vehs.Add(new Veh { slot = sl, index = vehs.Count, car = sl.car != null, len = sl.car != null ? CarLen : BikeLen });
            Go(sl).SetActive(false);
        }
        holders = new int[net.lanes.Count];
        byLane = new List<Veh>[net.lanes.Count];
        for (int i = 0; i < byLane.Length; i++) byLane[i] = new List<Veh>();
        sources.Clear();
        for (int i = 0; i < net.lanes.Count; i++) if (net.lanes[i].src && !net.lanes[i].link) sources.Add(i);
        stats = new Stats();
        spawnTimer = 0f;
        time = 0f;
        pending.Clear();
        due.Clear();
        closed.Clear();
        CompileRoster();
        if (rosterOn)
        {
            laneV = new float[net.lanes.Count];
            for (int i = 0; i < laneV.Length; i++) laneV[i] = FreeSpeed(i);
            sampleLeft = SampleEvery;
            BuildAdjacent();
            laneEntered = new int[net.lanes.Count];
            laneLeft = new int[net.lanes.Count];
            flowHistory.Clear();
            flowNext = FlowBin;
        }
        if (rosterOn) for (int i = 0; i < people.Count; i++) Plan(i, 0, people[i].src.depart - clockStart);
    }

    bool Scheduled => rosterOn;

    /// The roster in the form the traffic plays. Lanes stored for another lane graph are connected again here (the asset is
    /// not changed); what cannot be connected is reported in stats.rosterErrors and those people stay home.
    void CompileRoster()
    {
        people.Clear();
        rosterOn = roster != null && roster.people.Count > 0;
        if (!rosterOn) return;
        clockStart = roster.StartClock;
        int code = net.Signature();
        TrafficRouter router = null;
        var live = new Dictionary<string, LiveRoute>();
        foreach (var r in roster.routes)
        {
            bool stored = r.netCode == code && r.lanes != null && r.lanes.Length > 0 && Connected(r.lanes);
            if (stored) { live[r.id] = new LiveRoute { lanes = r.lanes, startS = r.startS, endS = r.endS, src = r }; continue; }
            if (router == null) router = new TrafficRouter(net);
            var res = router.Connect(r.points, r.forCars);
            if (!res.ok) { Report($"tuyến \"{r.name}\": {res.error}"); continue; }
            stats.reconnected++;
            live[r.id] = new LiveRoute { lanes = res.lanes, startS = res.startS, endS = res.endS, src = r };
        }
        var nodeById = new Dictionary<string, TrafficNode>();
        foreach (var n in net.nodes) nodeById[n.id] = n;
        foreach (var lr in live.Values)
        {
            var last = lr.src.points.Count > 0 ? lr.src.points[lr.src.points.Count - 1] : null;
            if (last != null && last.IsNode && nodeById.TryGetValue(last.node, out var en)) lr.endLanes = new HashSet<int>(en.inLanes);
        }
        var sets = new Dictionary<string, LiveSet>();
        anyAlternative = false;
        foreach (var p in roster.people)
        {
            var legs = new List<LiveLeg>();
            bool ok = p.legs.Count > 0;
            foreach (var g in p.legs)
            {
                var alts = new List<LiveRoute>();
                var ids = new List<string>();
                foreach (var id in g.routes)
                {
                    if (ids.Contains(id) || !live.TryGetValue(id, out var lr)) continue;
                    if (p.car && !CarFits(lr.lanes)) { Report($"{p.name}: tuyến {id} có làn quá hẹp cho ô tô"); continue; }
                    if (alts.Count > 0 && !alts[0].src.SameEnds(lr.src)) { Report($"{p.name}: tuyến thay thế {id} khác điểm đầu hoặc điểm cuối, bỏ qua"); continue; }
                    alts.Add(lr);
                    ids.Add(id);
                }
                if (alts.Count == 0) { ok = false; break; }
                string key = string.Join("|", ids);
                if (!sets.TryGetValue(key, out var set)) sets[key] = set = MakeSet(alts);
                anyAlternative |= alts.Count > 1;
                legs.Add(new LiveLeg { set = set, dwell = Mathf.Max(0f, g.dwellMin) * 60f });
            }
            if (ok) people.Add(new LivePerson { src = p, legs = legs.ToArray() });
            else Report($"{p.name}: chặng không có tuyến đi được, người này không xuất phát");
        }
    }

    static LiveSet MakeSet(List<LiveRoute> routes)
    {
        var set = new LiveSet { routes = routes.ToArray(), branches = new Branch[routes.Count][] };
        for (int i = 0; i < routes.Count; i++)
        {
            var at = new SortedDictionary<int, List<Vector2Int>>();          // index in route i -> (other route, index there)
            for (int j = 0; j < routes.Count; j++)
            {
                if (j == i) continue;
                foreach (var s in TrafficRouter.Splits(routes[i].lanes, routes[j].lanes))
                {
                    if (!at.TryGetValue(s.x, out var list)) at[s.x] = list = new List<Vector2Int>();
                    list.Add(new Vector2Int(j, s.y));
                }
            }
            var row = new List<Branch>();
            foreach (var kv in at)
            {
                var b = new Branch { pos = kv.Key, alt = new int[kv.Value.Count], altPos = new int[kv.Value.Count] };
                for (int k = 0; k < kv.Value.Count; k++) { b.alt[k] = kv.Value[k].x; b.altPos[k] = kv.Value[k].y; }
                row.Add(b);
            }
            set.branches[i] = row.ToArray();
        }
        return set;
    }

    void Report(string msg) { if (stats.rosterErrors.Count < 50) stats.rosterErrors.Add(msg); }

    bool Connected(int[] lanes)
    {
        for (int i = 0; i < lanes.Length; i++)
        {
            if (lanes[i] < 0 || lanes[i] >= net.lanes.Count) return false;
            if (i > 0 && Array.IndexOf(net.lanes[lanes[i - 1]].next, lanes[i]) < 0) return false;
        }
        return true;
    }

    bool CarFits(int[] lanes)
    {
        foreach (int l in lanes) if (net.lanes[l].width < TrafficRouter.CarMinWidth) return false;
        return true;
    }

    /// Puts a trip in the list of what is still to come, keeping the list sorted (the next one at the end).
    void Plan(int person, int leg, float t)
    {
        if (departJitter > 0f) t = Mathf.Max(0f, t + (float)(rng.NextDouble() * 2 - 1) * departJitter);
        int lo = 0, hi = pending.Count;
        while (lo < hi) { int m = (lo + hi) / 2; if (pending[m].t > t) lo = m + 1; else hi = m; }
        pending.Insert(lo, new Planned { person = person, leg = leg, t = t });
    }

    void StepSchedule()
    {
        while (pending.Count > 0 && pending[pending.Count - 1].t <= time)
        {
            due.Add(pending[pending.Count - 1]);
            pending.RemoveAt(pending.Count - 1);
        }
        startBlocked.Clear();
        for (int i = 0; i < due.Count; i++)
        {
            int lane = people[due[i].person].legs[due[i].leg].set.routes[DepartRoute(due[i])].lanes[0];
            if (startBlocked.Contains(lane)) continue;
            if (StartTrip(due[i])) due.RemoveAt(i--);
            else startBlocked.Add(lane);
        }
        stats.maxWaiting = Mathf.Max(stats.maxWaiting, due.Count);
    }

    /// True if the person could set off: a vehicle of their kind is free and the start of the route has room beside / ahead.
    bool StartTrip(Planned d)
    {
        var pe = people[d.person];
        var src = pe.src;
        var set = pe.legs[d.leg].set;
        var r = set.routes[d.route];
        var route = r.lanes;
        Veh a = FreeVeh(src.car);
        if (a == null) return false;
        int lane = route[0];
        float lat = src.lat * LatMax(lane);
        float behind = r.startS > 0f ? 10f : 0f;     // leaving the kerb in the middle of a lane: nobody may be just about to arrive
        var there = byLane[lane];
        for (int i = 0; i < there.Count; i++)
        {
            var o = there[i];
            if (o.s < r.startS + 0.5f * (a.len + o.len) + 2f && o.s > r.startS - behind - 0.5f * (a.len + o.len) - 2f
                && Mathf.Abs(o.lat - lat) < SideGap(a, o)) return false;
        }
        Activate(a);
        ResetVeh(a, lane, r.startS);
        there.Add(a);
        laneEntered[lane]++;
        a.person = d.person; a.leg = d.leg; a.route = route; a.pos = 0; a.endS = r.endS;
        a.set = set.routes.Length > 1 ? set : null;
        a.live = r; a.laneChanges = 0; a.lastLane = float.NegativeInfinity;
        a.routeIdx = d.route; a.prevRoute = -1; a.branchI = 0; a.switches = 0;
        a.lastSwitch = float.NegativeInfinity; a.tripT0 = d.t;
        a.next = route.Length > 1 ? route[1] : -1;
        a.roll = src.roll;
        a.latFrac = src.lat;
        a.lat = lat;
        a.v = r.startS > 0f ? 0f : 0.9f * Mathf.Max(2.5f, Wanted(a, net.lanes[lane].speed));
        for (int i = 0; i < there.Count; i++)                 // no flying start into the back of a queue
        {
            var o = there[i];
            if (o == a || o.s <= a.s || Mathf.Abs(o.lat - lat) >= SideGap(a, o)) continue;
            a.v = Mathf.Min(a.v, Mathf.Sqrt(2f * P(a).brake * Mathf.Max(0f, o.s - a.s - Half(a, o) - 1f)));
        }
        a.onFly = net.lanes[lane].fly;
        if (a.car) { if (HasCarPaint(a)) PaintCar(a, src.paint); }
        else
        {
            if (HasBikePaint) PaintBike(a, src.paint);
            if (HasRiderLook(a)) PaintRider(a, src.shirt, src.helmet);
        }
        Go(a.slot).SetActive(true);
        stats.spawned++;
        stats.tripsStarted++;
        float delay = Mathf.Max(0f, time - d.t);
        a.startDelay = delay;
        stats.delaySum += delay;
        stats.delayMax = Mathf.Max(stats.delayMax, delay);
        return true;
    }

    void FinishTrip(Veh a)
    {
        var pe = people[a.person];
        stats.tripsDone++;
        stats.tripTimeSum += time - a.tripT0;
        int next = a.leg + 1;
        if (next < pe.legs.Length) Plan(a.person, next, time + pe.legs[a.leg].dwell);
        a.person = -1;
        a.route = null;
    }

    /// The lane `ahead` steps after the vehicle's current one: from its route, or at random from `lane`.
    int After(Veh a, int lane, int ahead)
    {
        if (a.route == null) return Choose(lane, P(a));
        int i = a.pos + ahead;
        return i < a.route.Length ? a.route[i] : -1;
    }

    /// Initial traffic: `count` bikes at random spots of the lanes (not on links), at least 8 m apart.
    public void Populate(int count, float minGap = 8f)
    {
        var cum = new List<float>();
        float tot = 0f;
        foreach (var l in net.lanes) { tot += l.link ? 0f : l.Length; cum.Add(tot); }
        int placed = 0;
        for (int tries = 0; tries < count * 60 && placed < count; tries++)
        {
            float u = (float)rng.NextDouble() * tot;
            int lane = cum.FindIndex(c => c >= u);
            if (lane < 0 || net.lanes[lane].link) continue;
            float s = (float)rng.NextDouble() * net.lanes[lane].Length;
            if (Occupied(lane, s, minGap)) continue;
            if (TrySpawn(lane, s, 0.7f)) placed++;
        }
        Pose();
    }

    /// The free vehicle of that kind with the lowest place in the pool, null if there is none.
    Veh FreeVeh(bool car)
    {
        var set = car ? freeCars : freeBikes;
        return set.Count > 0 ? vehs[set.Min] : null;
    }

    void Activate(Veh a)
    {
        a.active = true;
        (a.car ? freeCars : freeBikes).Remove(a.index);
        activeN++;
    }

    bool Occupied(int lane, float s, float dist)
    {
        foreach (var a in vehs) if (a.active && a.lane == lane && Mathf.Abs(a.s - s) < dist) return true;
        return false;
    }

    static int Pick(float[] w, double u)
    {
        if (w == null || w.Length == 0) return 0;
        double acc = 0;
        for (int i = 0; i < w.Length; i++) if (u < (acc += w[i])) return i;
        return w.Length - 1;
    }

    bool TrySpawn(int lane, float s, float vFrac)
    {
        // cars only on lanes wide enough; when the car pool is used up a bike takes the place
        bool wantCar = rng.NextDouble() < carShare && net.lanes[lane].width >= 3.0f;
        Veh a = FreeVeh(wantCar) ?? FreeVeh(false);
        if (a == null) return false;
        Activate(a);
        ResetVeh(a, lane, s);
        a.person = -1; a.route = null;
        a.next = Choose(lane, P(a));
        a.roll = (float)rng.NextDouble();
        a.latFrac = a.car ? 0f : (float)(rng.NextDouble() * 2 - 1);      // cars keep the lane centre
        a.lat = a.latFrac * LatMax(lane);
        a.v = vFrac * Mathf.Max(2.5f, Wanted(a, net.lanes[lane].speed));
        a.onFly = net.lanes[lane].fly;
        if (a.car)
        {
            // random look: car paint
            if (HasCarPaint(a)) PaintCar(a, rng.NextDouble());
        }
        else
        {
            // random look: bike paint, shirt, helmet
            if (HasBikePaint) PaintBike(a, rng.NextDouble());
            if (HasRiderLook(a)) { double shirt = rng.NextDouble(), helmet = rng.NextDouble(); PaintRider(a, shirt, helmet); }
        }
        Go(a.slot).SetActive(true);
        stats.spawned++;
        return true;
    }

    void ResetVeh(Veh a, int lane, float s)
    {
        a.lane = lane; a.s = s; a.prev = -1; a.hold = a.hold2 = -1; a.next2 = -1;
        a.acc = a.wait = a.steer = a.lean = a.steerT = a.leanT = a.dist = 0f;
        a.force = a.blocked = a.atRed = false;
        a.sigSeen = a.sigGo = -1;
        a.endS = -1f;
        a.set = null;
        a.fromLane = -1;
    }

    bool HasCarPaint(Veh a) => carMats != null && carMats.Length > 0 && a.slot.paint != null;
    bool HasBikePaint => bikeMats != null && bikeMats.Length > 0;
    bool HasRiderLook(Veh a) => riderMats != null && riderMats.Length > 0 && a.slot.rider != null;

    void PaintCar(Veh a, double u)
    {
        var m = carMats[Mathf.Min(Pick(carWeights, u), carMats.Length - 1)];
        foreach (var r in a.slot.paint) if (r) r.sharedMaterial = m;
    }

    void PaintBike(Veh a, double u) => a.slot.moto.SetPaint(bikeMats[Mathf.Min(Pick(paintWeights, u), bikeMats.Length - 1)]);

    void PaintRider(Veh a, double shirt, double helmet)
    {
        int idx = Pick(shirtWeights, shirt) * helmets + Pick(helmetWeights, helmet);
        var m = riderMats[Mathf.Min(idx, riderMats.Length - 1)];
        foreach (var r in a.slot.rider) if (r) r.sharedMaterial = m;
    }

    float LatMax(int lane) => Mathf.Max(0f, net.lanes[lane].width / 2f - Margin) * (net.lanes[lane].link ? (Scheduled ? 0.8f : 0.4f) : 1f);   // tight inside junctions

    /// Next lane of `lane` for a vehicle: random, straight ahead is preferred.
    int Choose(int lane, TrafficProfile p)
    {
        var nx = net.lanes[lane].next;
        if (nx == null || nx.Length == 0) return -1;
        float tot = 0f;
        foreach (var n in nx) tot += Weight(n, p);
        float u = (float)rng.NextDouble() * tot;
        foreach (var n in nx) { if ((u -= Weight(n, p)) <= 0f) return n; }
        return nx[nx.Length - 1];
    }

    float Weight(int lane, TrafficProfile p) => Mathf.Abs(net.lanes[lane].turn) < 35f ? p.straightBias : 1f;

    // ------------------------------------------------------------------ simulation
    void Start()
    {
        if (!Application.isPlaying) return;
        measure = false;
        GrowPoolForPlay();
        Restart();
    }

    /// Play mode only: a roster that needs more vehicles than the scene keeps (TrafficRoster.poolBikes / poolCars) gets copies of
    /// the first bike and car of the pool. They are never saved: the scene stays small, a big test load costs a few seconds at Play.
    void GrowPoolForPlay()
    {
        if (roster == null) return;
        int bikes = GrowKind(false, roster.poolBikes), cars = GrowKind(true, roster.poolCars);
        if (bikes + cars > 0) Debug.Log($"[Traffic] {bikes} bikes + {cars} cars added for this play session ({slots.Count} in the pool)");
    }

    int GrowKind(bool car, int want)
    {
        var t = slots.Find(s => car ? s.car != null : s.moto != null);
        if (t == null) return 0;
        int have = slots.FindAll(s => car ? s.car != null : s.moto != null).Count, added = 0;
        var src = Go(t).transform;
        for (int i = have; i < want; i++, added++)
        {
            var go = Instantiate(src.gameObject, src.parent);
            go.name = (car ? "Car_" : "Bike_") + i;
            slots.Add(new Slot
            {
                moto = car ? null : go.GetComponent<MotoRig>(), car = car ? go.GetComponent<CarRig>() : null,
                rider = Same(t.rider, src, go.transform), paint = Same(t.paint, src, go.transform),
            });
            go.SetActive(false);
        }
        return added;
    }

    /// The renderers of a copy that sit where `found` sit under `from` (by child index, names repeat).
    static Renderer[] Same(Renderer[] found, Transform from, Transform to)
    {
        if (found == null) return null;
        var res = new Renderer[found.Length];
        var path = new List<int>();
        for (int i = 0; i < found.Length; i++)
        {
            if (found[i] == null) continue;
            path.Clear();
            for (var x = found[i].transform; x != from && x != null; x = x.parent) path.Add(x.GetSiblingIndex());
            var y = to;
            for (int k = path.Count - 1; k >= 0 && y != null; k--) y = path[k] < y.childCount ? y.GetChild(path[k]) : null;
            res[i] = y != null ? y.GetComponent<Renderer>() : null;
        }
        return res;
    }

    /// New traffic with the current settings.
    public void Restart()
    {
        Init();
        if (!Scheduled) Populate(Mathf.RoundToInt(targetCount * 0.8f));
    }

    void Update()
    {
        if (!Application.isPlaying || vehs.Count == 0) return;
        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        for (int i = 0, n = Scheduled ? Mathf.Max(1, speedUp) : 1; i < n; i++) Step(dt);
        Pose();
    }

    /// Runs the traffic for `seconds` in `dt` steps (tools / tests); call Pose() afterwards.
    public void Simulate(float seconds, float dt = 0.05f)
    {
        for (float t = 0f; t < seconds; t += dt) Step(dt);
        Pose();
    }

    public void Step(float dt)
    {
        time += dt;
        // spawn at the map edge
        spawnTimer -= dt;
        if (Scheduled)
        {
            if (time >= flowNext) FlowSnapshot();
            FillLanes();          // the start of a route looks at who is on its lane
            StepSchedule();
        }
        else if (spawnTimer <= 0f && ActiveCount < targetCount && sources.Count > 0)
        {
            int lane = sources[rng.Next(sources.Count)];
            if (!Occupied(lane, 6f, 14f) && TrySpawn(lane, 0f, 0.9f))
                spawnTimer = Mathf.Lerp(spawnInterval.x, spawnInterval.y, (float)rng.NextDouble());
            else
                spawnTimer = 0.3f;
        }
        if (!Scheduled) FillLanes();
        SortLanes();
        if (Scheduled)
        {
            stepCount++;
            foreach (var a in vehs) if (a.active && !a.car && (stepCount + a.index) % SeekEvery == 0) SeekPlace(a);
        }
        if (Rerouting)
        {
            if ((sampleLeft -= dt) <= 0f) { sampleLeft += SampleEvery; SampleLanes(); }
            foreach (var a in vehs) if (a.active && a.set != null) ConsiderSwitch(a);
        }
        foreach (var a in vehs) if (a.active) a.acc = Accel(a);
        foreach (var a in vehs) if (a.active) Move(a, dt);
        if (measure) Measure(dt);
        if (Scheduled) stats.maxActive = Mathf.Max(stats.maxActive, ActiveCount);
    }

    void FillLanes()
    {
        foreach (var l in byLane) l.Clear();
        foreach (var a in vehs) if (a.active) byLane[a.lane].Add(a);
    }

    static readonly Comparison<Veh> ByPosition = (x, y) => x.s.CompareTo(y.s);

    void SortLanes()
    {
        foreach (var l in byLane)
        {
            if (l.Count > 1) l.Sort(ByPosition);
            for (int i = 0; i < l.Count; i++) l[i].laneIdx = i;
        }
    }

    /// True when everything from this gap on is too far to be the tightest constraint: the lists are sorted by position, so the
    /// scan stops there. `reach` is the largest desired gap of the vehicle (a standing leader), `gap` the smallest possible gap.
    static bool TooFar(float ratio, float reach, float gap) => ratio > 0f && gap > 0f && reach <= ratio * gap;

    float Accel(Veh a)
    {
        var p = P(a);
        var ln = net.lanes[a.lane];
        float v0 = Mathf.Max(2.5f, Wanted(a, ln.speed));
        float dEnd = ln.Length - a.s;
        float ratio = 0f;
        a.wanted = v0;
        a.leadKind = 0; a.leadVeh = null; a.leadGap = a.leadV = 0f;
        TrafficLane nl = a.next >= 0 ? net.lanes[a.next] : null;
        int beyond = nl != null && nl.link && nl.next.Length > 0 ? nl.next[0] : -1;   // lane after a junction link
        bool atSplit = nl != null && nl.link && !ln.link;             // the links of this lane share its end
        // only the lanes that matter are looked at (per-lane lists, rebuilt every step): the own lane, the next lane,
        // the lane past a junction link and the sibling links of this lane
        float reach = p.minGap + a.v * p.headway + a.v * a.v / (2f * Mathf.Sqrt(p.accel * p.brake));
        float widest = 0.5f * (a.len + CarLen);                       // the longest vehicle ahead: smallest gap at a position
        var same = byLane[a.lane];
        for (int i = a.laneIdx + 1; i < same.Count; i++)
        {
            var o = same[i];
            if (TooFar(ratio, reach, o.s - a.s - widest)) break;
            if (o == a || o.s <= a.s) continue;
            // no passing side by side near the end of a lane: the paths of the junction ahead split / merge there
            if ((dEnd >= JunctionZone || (Scheduled && o.next == a.next)) && Mathf.Abs(o.lat - a.lat) >= SideGap(a, o)) continue;
            Lead(a, ref ratio, o.s - a.s - Half(a, o), o.v, o, 1);
        }
        if (a.next >= 0)
        {
            var ahead = byLane[a.next];
            for (int i = 0; i < ahead.Count; i++)
            {
                var o = ahead[i];
                if (TooFar(ratio, reach, dEnd + o.s - widest)) break;
                if (Mathf.Abs(o.lat - a.lat) >= SideGap(a, o)) continue;
                Lead(a, ref ratio, dEnd + o.s - Half(a, o), o.v, o, 1);
            }
            if (atSplit)
            {
                // another link out of the same lane: it starts where this one starts, so whoever is on it is ahead
                foreach (int sib in ln.next)
                {
                    if (sib == a.next) continue;
                    var other = byLane[sib];
                    for (int i = 0; i < other.Count; i++)
                    {
                        if (TooFar(ratio, reach, dEnd + other[i].s - widest)) break;
                        Lead(a, ref ratio, dEnd + other[i].s - Half(a, other[i]), other[i].v, other[i], 1);
                    }
                }
            }
        }
        if (beyond >= 0)
        {
            var past = byLane[beyond];
            for (int i = 0; i < past.Count; i++)
            {
                var o = past[i];
                if (TooFar(ratio, reach, dEnd + nl.Length + o.s - widest)) break;
                if (Mathf.Abs(o.lat - a.lat) >= SideGap(a, o)) continue;
                Lead(a, ref ratio, dEnd + nl.Length + o.s - Half(a, o), o.v, o, 1);
            }
        }
        if (a.fromLane >= 0)                       // still partly on the lane it left: what is ahead there still counts
        {
            var old = byLane[a.fromLane];
            float sOld = a.s * net.lanes[a.fromLane].Length / ln.Length, latOld = a.lat + a.fromOffset;
            for (int i = 0; i < old.Count; i++)
            {
                var o = old[i];
                if (o.s <= sOld || Mathf.Abs(o.lat - latOld) >= SideGap(a, o)) continue;
                Lead(a, ref ratio, o.s - sOld - Half(a, o), o.v, o, 1);
            }
        }
        a.blocked = false;
        if (a.endS >= 0f && a.pos == a.route.Length - 1) Lead(a, ref ratio, a.endS - a.s + p.minGap, 0f, null, 2);   // parks at the end of the route
        a.atRed = StopsAtLight(a, ln, nl, dEnd, p, ref ratio);
        if (closed.Count > 0 && a.next >= 0 && closed.Contains(a.next)) Lead(a, ref ratio, dEnd - 0.5f * a.len - 0.1f, 0f, null, 3);
        if (nl != null)
        {
            float vn = Wanted(a, nl.speed);    // slow down for the curve / lane ahead
            if (vn < a.v) Lead(a, ref ratio, dEnd - 0.5f * a.len, vn, null, 2);
            // the junction ahead: its link is the next lane, or the one after a short lane between two junctions
            int tgt = -1;
            float dStop = dEnd;
            if (nl.link) tgt = a.next;
            else if (nl.Length < ShortLane && nl.next.Length > 0)
            {
                if (a.next2 < 0) a.next2 = After(a, a.next, 2);
                if (a.next2 >= 0 && net.lanes[a.next2].link) { tgt = a.next2; dStop = dEnd + nl.Length; }
            }
            if (!a.atRed && tgt >= 0 && a.hold != tgt && a.hold2 != tgt && dStop < a.v * a.v / (2f * p.brake) + 3f)
            {
                bool room = ExitHasRoom(a, tgt);
                if (a.force || (room && CanEnter(tgt))) { Reserve(a, tgt); if (a.force) stats.forced++; }
                else
                {
                    a.blocked = true;
                    a.waitSignalled = net.lanes[tgt].signalled || !room;   // a queue ahead clears by itself: same long patience as under a light
                    Lead(a, ref ratio, dStop - 0.5f * a.len - 0.1f, 0f, null, 3);
                }
            }
        }
        float free = 1f - Mathf.Pow(a.v / v0, 4f);
        return Mathf.Clamp(p.accel * (free - ratio * ratio), -7f, p.accel);
    }

    /// IDM interaction with something `gap` m ahead going `vl` m/s; the tightest one is remembered on the vehicle (State view).
    void Lead(Veh a, ref float ratio, float gap, float vl, Veh o, int kind)
    {
        var p = P(a);
        float v = a.v;
        gap = Mathf.Max(gap, 0.1f);
        float star = p.minGap + Mathf.Max(0f, v * p.headway + v * (v - vl) / (2f * Mathf.Sqrt(p.accel * p.brake)));
        float r = star / gap;
        if (r > ratio) { ratio = r; a.leadGap = gap; a.leadV = vl; a.leadVeh = o; a.leadKind = kind; }
    }

    // ------------------------------------------------------------------ traffic lights
    /// State of phase `phase` of junction clock `junction` now.
    public TrafficSignal.Light LightOf(int junction, int phase)
    {
        if (!useSignals) return TrafficSignal.Light.Off;
        float half = signalGreen + signalYellow + signalAllRed;
        float t = Mathf.Repeat(time + junction * JunctionOffset + (phase == 0 ? 0f : half), 2f * half);
        return t < signalGreen ? TrafficSignal.Light.Green : t < signalGreen + signalYellow ? TrafficSignal.Light.Yellow : TrafficSignal.Light.Red;
    }

    /// Seconds until phase `phase` of `junction` changes colour (for the window).
    public float LightLeft(int junction, int phase)
    {
        float half = signalGreen + signalYellow + signalAllRed;
        float t = Mathf.Repeat(time + junction * JunctionOffset + (phase == 0 ? 0f : half), 2f * half);
        return t < signalGreen ? signalGreen - t : t < signalGreen + signalYellow ? signalGreen + signalYellow - t : 2f * half - t;
    }

    /// The next stop line ahead; true = the vehicle stops for it (it is then treated as a vehicle standing there).
    bool StopsAtLight(Veh a, TrafficLane ln, TrafficLane nl, float dEnd, TrafficProfile p, ref float ratio)
    {
        if (!useSignals) return false;
        int sl;
        float dist;
        if (ln.signal > 0 && a.s < ln.stopS) { sl = a.lane; dist = ln.stopS - a.s; }
        else if (nl != null && nl.signal > 0) { sl = a.next; dist = dEnd + nl.stopS; }
        else return false;
        if (dist > SignalLook || a.sigGo == sl) return false;
        var sg = net.lanes[sl];
        var st = LightOf(sg.signal - 1, sg.phase);
        if (st == TrafficSignal.Light.Green) return false;
        if (a.sigSeen != sl)
        {
            a.sigSeen = sl;
            if (rng.NextDouble() < runRedChance) { a.sigGo = sl; return false; }
        }
        float front = dist - 0.5f * a.len;
        float brake = st == TrafficSignal.Light.Yellow ? 1.5f * p.brake : SignalHardBrake;
        if (a.v > 1f && front < a.v * a.v / (2f * brake)) { a.sigGo = sl; return false; }   // cannot stop: clears the junction
        // a reservation of the junction behind the stop line would block the cross traffic for the whole red
        if (a.hold2 >= 0 && a.hold2 != a.lane) { holders[a.hold2]--; a.hold2 = -1; }
        if (a.hold >= 0 && a.hold != a.lane) { holders[a.hold]--; a.hold = a.hold2; a.hold2 = -1; }
        a.force = false;
        Lead(a, ref ratio, front - 0.1f, 0f, null, 4);
        return true;
    }

    void ShowLights()
    {
        foreach (var pole in poles)
        {
            if (pole.sig == null) continue;
            var l = LightOf(pole.junction, pole.phase);
            // pedestrians cross this road while its vehicles have red and the other phase runs
            pole.sig.SetState(l, l == TrafficSignal.Light.Red && LightOf(pole.junction, 1 - pole.phase) == TrafficSignal.Light.Green);
        }
    }

    public string LightStatus(int junction) =>
        $"pha 1: {LightName(LightOf(junction, 0))} ({LightLeft(junction, 0):F0} s), pha 2: {LightName(LightOf(junction, 1))} ({LightLeft(junction, 1):F0} s)";

    static string LightName(TrafficSignal.Light l) =>
        l == TrafficSignal.Light.Green ? "xanh" : l == TrafficSignal.Light.Yellow ? "vàng" : l == TrafficSignal.Light.Red ? "đỏ" : "tắt";

    void Reserve(Veh a, int link)
    {
        holders[link]++;
        if (a.hold < 0) a.hold = link; else a.hold2 = link;
    }

    /// Timetable only: a link is not entered while a queue stands at the start of its exit lane or on the link itself. Vehicles
    /// standing inside a junction hold it against the cross traffic; two junctions next to each other then lock each other.
    bool ExitHasRoom(Veh a, int link)
    {
        if (!Scheduled) return true;
        var nx = net.lanes[link].next;
        return QueueFree(a, byLane[link], float.MaxValue) && (nx.Length == 0 || QueueFree(a, byLane[nx[0]], a.len + 2f));
    }

    bool QueueFree(Veh a, List<Veh> lane, float within)
    {
        const float Standing = 2f;   // m/s
        for (int i = 0; i < lane.Count; i++)
        {
            var o = lane[i];
            if (o != a && o.v < Standing && o.s - 0.5f * o.len < within && Mathf.Abs(o.lat - a.lat) < SideGap(a, o)) return false;
        }
        return true;
    }

    bool CanEnter(int link)
    {
        foreach (int c in net.lanes[link].conflicts) if (holders[c] > 0) return false;
        return true;
    }

    void Move(Veh a, float dt)
    {
        a.v = Mathf.Max(0f, a.v + a.acc * dt);
        float ds = a.v * dt;
        var cur = net.lanes[a.lane];
        if (useSignals && cur.signal > 0 && a.s < cur.stopS && a.s + ds >= cur.stopS && LightOf(cur.signal - 1, cur.phase) == TrafficSignal.Light.Red)
        {
            stats.redCrossed++;
            if (stats.overlaps.Count < 14) stats.overlaps.Add($"t {time:F1}s RED lane {a.lane} v {a.v:F1} go {a.sigGo}");
        }
        a.s += ds;
        a.dist += ds;
        if (a.endS >= 0f && a.pos == a.route.Length - 1 && (a.s >= a.endS || (a.v < 1.5f && a.endS - a.s < 2f))) { Despawn(a); return; }
        if (a.blocked && a.v < 0.5f)
        {
            a.wait += dt;
            stats.maxWait = Mathf.Max(stats.maxWait, a.wait);
            // under a light the stream that blocks ends with its phase: only a real gridlock (a whole cycle) forces the entry
            float limit = P(a).patience + (useSignals && a.waitSignalled ? 2f * (signalGreen + signalYellow + signalAllRed) : 0f);
            if (a.wait > limit && !a.force)
            {
                a.force = true;
                if (stats.overlaps.Count < 14)
                    stats.overlaps.Add($"t {time:F1}s FORCED lane {a.lane} s {a.s:F1}/{net.lanes[a.lane].Length:F1} next {a.next} next2 {a.next2} hold {a.hold}/{a.hold2} " +
                                       $"conflicts held: {string.Join(",", System.Array.FindAll(net.lanes[a.next >= 0 && net.lanes[a.next].link ? a.next : a.next2 >= 0 ? a.next2 : 0].conflicts, c => holders[c] > 0))}");
            }
        }
        else if (!a.blocked) a.wait = 0f;
        var ln = net.lanes[a.lane];
        while (a.s > ln.Length)
        {
            a.s -= ln.Length;
            if (Scheduled) laneLeft[a.lane]++;
            if (a.hold == a.lane) { holders[a.lane]--; a.hold = a.hold2; a.hold2 = -1; a.force = false; a.wait = 0f; }
            if (a.next < 0)
            {
                if (!ln.sink && a.person < 0) stats.deadEnds++;
                Despawn(a);
                return;
            }
            if (a.sigGo == a.lane) a.sigGo = -1;
            if (a.sigSeen == a.lane) a.sigSeen = -1;
            a.prev = a.lane;
            a.lane = a.next;
            if (Scheduled) laneEntered[a.lane]++;
            ln = net.lanes[a.lane];
            if (a.route != null && (++a.pos >= a.route.Length || a.route[a.pos] != a.lane)) stats.offRoute++;
            a.next = a.next2 >= 0 ? a.next2 : After(a, a.lane, 1);
            a.next2 = -1;
            if (ln.link && a.hold != a.lane)                                      // could not stop in time
            {
                if (!CanEnter(a.lane) && stats.overlaps.Count < 14)
                    stats.overlaps.Add($"t {time:F1}s OVERRUN link {a.lane} from {a.prev} v {a.v:F1} blk {a.blocked} red {a.atRed} go {a.sigGo} hold {a.hold}/{a.hold2}");
                holders[a.lane]++;
                if (a.hold < 0) a.hold = a.lane; else { a.hold2 = a.hold; a.hold = a.lane; }
            }
            if (ln.fly && !a.onFly) stats.flyEnters++;
            a.onFly = ln.fly;
        }
        a.lat = Mathf.MoveTowards(a.lat, a.latFrac * LatMax(a.lane), P(a).lateralSpeed * dt * (Scheduled ? (a.fromLane >= 0 ? 2f : Mathf.Clamp01(a.v / RollingForSide)) : 1f));   // a lane change is finished even when the queue stops
        if (a.fromLane >= 0 && (Mathf.Abs(a.lat) <= LatMax(a.lane) + 0.05f || net.lanes[a.lane].link)) a.fromLane = -1;
        float k = net.Curvature(a.lane, a.s);
        a.steerT = a.car ? Mathf.Clamp(Mathf.Atan(a.slot.car.wheelbase * k) * Mathf.Rad2Deg, -30f, 30f) : a.slot.moto.SteerFor(k);
        a.leanT = a.car ? 0f : MotoRig.LeanFor(a.v, k);
        a.steer = Mathf.MoveTowards(a.steer, a.steerT, 90f * dt);
        a.lean = Mathf.MoveTowards(a.lean, a.leanT, 40f * dt);
    }

    void Despawn(Veh a)
    {
        if (a.hold >= 0) { holders[a.hold]--; a.hold = -1; }
        if (a.hold2 >= 0) { holders[a.hold2]--; a.hold2 = -1; }
        a.active = false;
        (a.car ? freeCars : freeBikes).Add(a.index);
        activeN--;
        Go(a.slot).SetActive(false);
        stats.finished++;
        if (a.person >= 0) FinishTrip(a);
    }

    const float GridCell = 5f;       // m: only pairs closer than this are looked at; statistics only care about near pairs
    int[] gridHead = new int[0], gridNext = new int[0];
    Vector3[] gridPos = new Vector3[0];

    void Measure(float dt)
    {
        if (gridNext.Length < vehs.Count) { gridNext = new int[vehs.Count]; gridPos = new Vector3[vehs.Count]; }
        float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
        for (int i = 0; i < vehs.Count; i++)
        {
            var a = vehs[i];
            if (!a.active) continue;
            stats.speedTime += a.v * dt;
            stats.vehTime += dt;
            var pa = gridPos[i] = net.Pos(a.lane, a.s, a.lat);
            minX = Mathf.Min(minX, pa.x); maxX = Mathf.Max(maxX, pa.x);
            minZ = Mathf.Min(minZ, pa.z); maxZ = Mathf.Max(maxZ, pa.z);
        }
        if (minX > maxX) return;
        int cols = Mathf.FloorToInt((maxX - minX) / GridCell) + 1, rows = Mathf.FloorToInt((maxZ - minZ) / GridCell) + 1;
        if (gridHead.Length < cols * rows) gridHead = new int[cols * rows];
        Array.Clear(gridHead, 0, cols * rows);                              // 0 = empty, otherwise vehicle index + 1
        for (int i = 0; i < vehs.Count; i++)
        {
            if (!vehs[i].active) continue;
            int c = (int)((gridPos[i].x - minX) / GridCell) + (int)((gridPos[i].z - minZ) / GridCell) * cols;
            gridNext[i] = gridHead[c];
            gridHead[c] = i + 1;
        }
        for (int i = 0; i < vehs.Count; i++)
        {
            var a = vehs[i];
            if (!a.active) continue;
            var pa = gridPos[i];
            int cx = (int)((pa.x - minX) / GridCell), cz = (int)((pa.z - minZ) / GridCell);
            for (int gz = Mathf.Max(0, cz - 1); gz <= Mathf.Min(rows - 1, cz + 1); gz++)
            for (int gx = Mathf.Max(0, cx - 1); gx <= Mathf.Min(cols - 1, cx + 1); gx++)
            for (int j1 = gridHead[gx + gz * cols]; j1 != 0; j1 = gridNext[j1 - 1])
            {
                int j = j1 - 1;
                if (j <= i) continue;
                var b = vehs[j];
                var pb = gridPos[j];
                if (Mathf.Abs(pa.y - pb.y) > 2f) continue;                 // flyover over the street
                float d = Mathf.Sqrt((pa.x - pb.x) * (pa.x - pb.x) + (pa.z - pb.z) * (pa.z - pb.z));
                if (d < stats.minDist) stats.minDist = d;
                if (d < (a.car ? 0.9f : 0.35f) + (b.car ? 0.9f : 0.35f))      // body half widths
                {
                    stats.collisionFrames++;
                    if (stats.overlaps.Count < 14)
                        stats.overlaps.Add($"t {time:F1}s d {d:F2}: A lane {a.lane}{(net.lanes[a.lane].link ? " link" : "")} s {a.s:F1}/{net.lanes[a.lane].Length:F1} v {a.v:F1} " +
                                           $"hold {a.hold} blk {a.blocked} frc {a.force} next {a.next} lat {a.lat:F1} | B lane {b.lane}{(net.lanes[b.lane].link ? " link" : "")} " +
                                           $"s {b.s:F1}/{net.lanes[b.lane].Length:F1} v {b.v:F1} hold {b.hold} blk {b.blocked} frc {b.force} next {b.next} lat {b.lat:F1}");
                }
            }
        }
    }

    // ------------------------------------------------------------------ weaving (Plan GATE S2)
    /// Metres of clear road ahead of the vehicle if it rode at sideways position `lat`.
    float ClearAhead(Veh a, List<Veh> on, float lat)
    {
        for (int i = a.laneIdx + 1; i < on.Count; i++)
        {
            var o = on[i];
            float gap = o.s - a.s - Half(a, o);
            if (gap >= SeekLook) break;
            if (Mathf.Abs(o.lat - lat) < SideGap(a, o)) return Mathf.Max(0f, gap);
        }
        return SeekLook;
    }

    /// Is someone beside the vehicle in the way of moving sideways to `lat`?
    bool SomeoneBeside(Veh a, List<Veh> on, float lat)
    {
        float lo = Mathf.Min(a.lat, lat), hi = Mathf.Max(a.lat, lat);
        for (int dir = -1; dir <= 1; dir += 2)
            for (int i = a.laneIdx + dir; i >= 0 && i < on.Count; i += dir)
            {
                var o = on[i];
                if (Mathf.Abs(o.s - a.s) >= Half(a, o) + 0.4f) break;
                float gap = SideGap(a, o);
                if (o.lat > lo - gap && o.lat < hi + gap) return true;
            }
        return false;
    }

    void SeekPlace(Veh a)
    {
        var ln = net.lanes[a.lane];
        float max = LatMax(a.lane);
        if (ln.link || max < 0.1f) return;
        var on = byLane[a.lane];
        float here = ClearAhead(a, on, a.lat);
        if (here >= SeekLook) return;
        seekPlaces.Clear();
        seekPlaces.Add(-max);
        seekPlaces.Add(max);
        int looked = 0;
        for (int i = a.laneIdx + 1; i < on.Count && looked < 4; i++)         // the columns beside the nearest ones ahead
        {
            var o = on[i];
            if (o.s - a.s - Half(a, o) >= SeekLook) break;
            float gap = SideGap(a, o) + 0.02f;
            seekPlaces.Add(o.lat - gap);
            seekPlaces.Add(o.lat + gap);
            looked++;
        }
        float best = here + SeekHysteresis, pick = float.NaN;
        foreach (float c in seekPlaces)
        {
            if (c < -max - 0.001f || c > max + 0.001f) continue;
            float value = ClearAhead(a, on, c) - SeekCost * Mathf.Abs(c - a.lat);
            if (value > best && !SomeoneBeside(a, on, c)) { best = value; pick = c; }
        }
        if (!float.IsNaN(pick)) a.latFrac = Mathf.Clamp(pick / max, -1f, 1f);
        if ((float.IsNaN(pick) ? here : best) < LaneChangeNeed) TryChangeLane(a, here);
    }

    // ------------------------------------------------------------------ changing to a parallel lane (Plan GATE S2)
    void BuildAdjacent()
    {
        rejoined.Clear();
        int n = net.lanes.Count;
        adjacent = new Adjacent[n][];
        for (int i = 0; i < n; i++)
        {
            var a = net.lanes[i];
            var list = new List<Adjacent>();
            if (!a.link && !string.IsNullOrEmpty(a.road))
                for (int j = 0; j < n; j++)
                {
                    var b = net.lanes[j];
                    if (j == i || b.link || b.road != a.road || Mathf.Abs(a.Length - b.Length) > 0.2f * a.Length + 2f) continue;
                    var dir = net.Dir(i, a.Length * 0.5f);
                    if (Vector3.Dot(dir, net.Dir(j, b.Length * 0.5f)) < 0.9f) continue;
                    var d = net.Pos(j, b.Length * 0.5f) - net.Pos(i, a.Length * 0.5f);
                    float side = Vector3.Dot(d, TrafficNet.Right(dir)), along = Vector3.Dot(d, dir);
                    if (Mathf.Abs(along) > 3f || Mathf.Abs(side) < 0.5f * a.width || Mathf.Abs(side) > 1.5f * Mathf.Max(a.width, b.width)) continue;
                    list.Add(new Adjacent { lane = j, offset = side });
                }
            adjacent[i] = list.ToArray();
        }
    }

    /// Metres of clear road at (s, lat) of a lane; a negative value = no room to come in there.
    float ClearAt(Veh a, List<Veh> on, float s, float lat, float latFrom)
    {
        float clear = SeekLook, lo = Mathf.Min(lat, latFrom), hi = Mathf.Max(lat, latFrom);
        for (int i = 0; i < on.Count; i++)
        {
            var o = on[i];
            float d = o.s - s, half = Half(a, o), side = SideGap(a, o);
            if (Mathf.Abs(d) < half + 0.4f && o.lat > lo - side && o.lat < hi + side) return -1f;   // beside it, on the way across
            if (Mathf.Abs(o.lat - lat) >= side) continue;
            if (d > 0f) { if (d - half < 2f) return -1f; clear = Mathf.Min(clear, d - half); }
            else if (-d - half < 1.5f + 0.5f * o.v + 1.5f * Mathf.Max(0f, o.v - a.v)) return -1f;   // someone coming up behind
        }
        return clear;
    }

    /// The way from the parallel lane `from` back to the route (or to a lane reaching the same end node), not much longer than
    /// the part of the route it replaces; null = there is none. Kept per route, place and lane: nothing is searched twice.
    LanePath Rejoin(Veh a, int from)
    {
        var key = (a.route, a.pos, from);
        if (rejoined.TryGetValue(key, out var known)) return known;
        var route = a.route;
        int p = a.pos;
        var at = new Dictionary<int, int>();
        for (int q = route.Length - 1; q > p; q--) at[route[q]] = q;
        var back = new Dictionary<int, int> { { from, -1 } };
        var queue = new Queue<int>();
        queue.Enqueue(from);
        LanePath found = null;
        while (queue.Count > 0 && back.Count < 300 && found == null)
        {
            int cur = queue.Dequeue();
            foreach (int n in net.lanes[cur].next)
            {
                if (back.ContainsKey(n)) continue;
                back[n] = cur;
                bool hit = at.TryGetValue(n, out int q);
                bool end = !hit && a.endS < 0f && a.live.endLanes != null && a.live.endLanes.Contains(n);
                if (hit || end)
                {
                    var path = new List<int>();
                    for (int x = end ? n : cur; x >= 0; x = back[x]) path.Add(x);
                    path.Reverse();
                    float newLen = 0f, oldLen = 0f;
                    foreach (int l in path) newLen += net.lanes[l].Length;
                    for (int k = p; k < (end ? route.Length : q); k++) oldLen += net.lanes[route[k]].Length;
                    if (newLen <= 1.3f * oldLen + 20f)
                    {
                        var full = new List<int>(p + path.Count + route.Length);
                        for (int k = 0; k < p; k++) full.Add(route[k]);
                        full.AddRange(path);
                        if (hit) for (int k = q; k < route.Length; k++) full.Add(route[k]);
                        found = new LanePath { route = full.ToArray(), endFree = end };
                        break;
                    }
                }
                queue.Enqueue(n);
            }
        }
        rejoined[key] = found;
        return found;
    }

    void TryChangeLane(Veh a, float here)
    {
        if (a.hold >= 0 || a.hold2 >= 0 || a.v < LaneMinSpeed || a.fromLane >= 0 || time - a.lastLane < LaneCool || a.laneChanges >= LaneMax) return;
        if (a.set != null && a.branchI < a.set.branches[a.routeIdx].Length) return;     // a route split is still ahead: it is on that lane
        var ln = net.lanes[a.lane];
        if (ln.Length - a.s < LaneEndKeep || a.pos + 1 >= a.route.Length) return;
        Adjacent best = null;
        float bestClear = here + LaneGain, bestLat = 0f;
        foreach (var ad in adjacent[a.lane])
        {
            var on = byLane[ad.lane];
            float s = a.s * net.lanes[ad.lane].Length / ln.Length, max = LatMax(ad.lane);
            float start = a.lat - ad.offset;                                            // where the bike is, seen from that lane
            float near = ad.offset > 0f ? -max : max;
            foreach (float c in new[] { near, 0f, -near })
            {
                float clear = ClearAt(a, on, s, c, start) - SeekCost * Mathf.Abs(c - near);
                if (clear > bestClear) { bestClear = clear; best = ad; bestLat = c; }
            }
        }
        if (best == null) return;
        var path = Rejoin(a, best.lane);
        if (path == null) return;
        var from = byLane[a.lane];
        from.RemoveAt(a.laneIdx);
        for (int i = a.laneIdx; i < from.Count; i++) from[i].laneIdx = i;
        float newS = a.s * net.lanes[best.lane].Length / ln.Length;
        a.fromLane = a.lane;
        a.fromOffset = best.offset;
        a.lat -= best.offset;
        a.latFrac = bestLat / Mathf.Max(0.01f, LatMax(best.lane));
        a.lane = best.lane;
        a.s = newS;
        a.prev = -1;
        a.sigSeen = a.sigGo = -1;
        a.route = path.route;
        a.next = a.pos + 1 < path.route.Length ? path.route[a.pos + 1] : -1;
        a.next2 = -1;
        if (path.endFree) a.endS = -1f;
        a.set = null;
        a.lastLane = time;
        a.laneChanges++;
        stats.laneChanges++;
        var to = byLane[best.lane];
        int at = 0;
        while (at < to.Count && to[at].s < a.s) at++;
        to.Insert(at, a);
        for (int i = at; i < to.Count; i++) to[i].laneIdx = i;
    }

    // ------------------------------------------------------------------ change of route (Plan GATE R4)
    bool Rerouting => anyAlternative && rosterOn && roster != null && roster.rerouteOn;

    /// Nobody may enter this lane while it is closed: what is ahead of it queues up (road works, tests).
    public void CloseLane(int lane, bool isClosed) { if (isClosed) closed.Add(lane); else closed.Remove(lane); }

    /// What a bike of average speed does on this lane when the road is empty, m/s.
    public float FreeSpeed(int lane)
    {
        var p = motoProfile;
        return Mathf.Max(JamFloor, Mathf.Min(net.lanes[lane].speed * p.limitFactor, p.MaxSpeed) * 0.5f * (p.factorMin + p.factorMax));
    }

    void SampleLanes()
    {
        float k = 1f - Mathf.Exp(-SampleEvery / SpeedTau);
        for (int i = 0; i < laneV.Length; i++)
        {
            float free = FreeSpeed(i), sample = free;
            var on = byLane[i];
            if (on.Count > 0)
            {
                float sum = 0f;
                for (int j = 0; j < on.Count; j++) sum += on[j].v;
                sample = Mathf.Min(free, sum / on.Count);
            }
            laneV[i] += k * (sample - laneV[i]);
        }
    }

    /// Estimated seconds from the start of lane index `from` of the route to its end (free = on empty roads).
    float TimeLeft(LiveRoute r, int from, bool free = false)
    {
        float t = 0f;
        for (int k = from; k < r.lanes.Length; k++)
        {
            float len = net.lanes[r.lanes[k]].Length;
            if (k == r.lanes.Length - 1 && r.endS >= 0f) len = r.endS;
            if (k == 0) len -= r.startS;
            t += Mathf.Max(0f, len) / (free ? FreeSpeed(r.lanes[k]) : Mathf.Max(laneV[r.lanes[k]], JamFloor));
        }
        return t;
    }

    /// The rule of a change: the route being driven must really be jammed (a main route that is simply longer stays the person's
    /// choice) and the alternative shorter by both thresholds, each person's a bit different (fixed, from their place in the list).
    bool WorthIt(LiveRoute route, int from, float cur, float alt, int person)
    {
        float f = 0.7f + 0.6f * Mathf.Repeat(person * 0.618034f, 1f);
        float gain = cur - alt, sec = roster.rerouteMinSec * f;
        return gain >= sec && gain >= cur * 0.01f * roster.rerouteMinPct * f && cur - TimeLeft(route, from, true) >= sec;
    }

    /// The route of a trip, chosen once when it is due: an alternative that leaves by another lane cannot be reached later.
    int DepartRoute(Planned d)
    {
        if (d.route >= 0) return d.route;
        d.route = 0;
        var routes = people[d.person].legs[d.leg].set.routes;
        if (routes.Length < 2 || !Rerouting) return 0;
        float cur = TimeLeft(routes[0], 0), best = cur;
        for (int j = 1; j < routes.Length; j++)
        {
            if (routes[j].lanes[0] == routes[0].lanes[0]) continue;      // same first lane: decided at the split
            float t = TimeLeft(routes[j], 0);
            if (t < best && WorthIt(routes[0], 0, cur, t, d.person)) { best = t; d.route = j; }
        }
        if (d.route != 0) stats.departChoices++;
        return d.route;
    }

    /// Looks once at the next split of the vehicle's route, when it is close enough and nothing ahead is reserved yet.
    void ConsiderSwitch(Veh a)
    {
        var list = a.set.branches[a.routeIdx];
        while (a.branchI < list.Length && list[a.branchI].pos < a.pos) a.branchI++;
        if (a.branchI >= list.Length) return;
        var b = list[a.branchI];
        if (b.pos > a.pos + 1) return;
        bool ahead = b.pos == a.pos + 1;                                 // the split is on the next lane (a short one)
        float d = net.lanes[a.lane].Length - a.s + (ahead ? net.lanes[a.next].Length : 0f);
        if (d > Mathf.Max(DecideDist, a.v * a.v / (2f * P(a).brake) + DecideMargin)) return;
        a.branchI++;
        bool held = !ahead && (Held(a, a.next) || a.sigGo == a.next) || a.next2 >= 0 && Held(a, a.next2);
        if (held || a.switches >= roster.rerouteMaxPerLeg || time - a.lastSwitch < roster.rerouteCooldown) return;
        var now = a.set.routes[a.routeIdx];
        float cur = TimeLeft(now, b.pos + 1), best = cur;
        int pick = -1;
        for (int k = 0; k < b.alt.Length; k++)
        {
            float t = TimeLeft(a.set.routes[b.alt[k]], b.altPos[k] + 1);
            if (t < best && WorthIt(now, b.pos + 1, cur, t, a.person)) { best = t; pick = k; }
        }
        if (pick >= 0) SwitchRoute(a, b.alt[pick], b.altPos[pick], ahead, cur, best);
    }

    static bool Held(Veh a, int lane) => a.hold == lane || a.hold2 == lane;

    void SwitchRoute(Veh a, int j, int q, bool ahead, float cur, float alt)
    {
        var r = a.set.routes[j];
        if (a.prevRoute == j) stats.switchedBack++;
        a.prevRoute = a.routeIdx;
        a.routeIdx = j;
        a.route = r.lanes;
        a.live = r;
        a.endS = r.endS;
        a.next2 = -1;
        if (ahead) a.pos = q - 1;
        else { a.pos = q; a.next = r.lanes[q + 1]; }
        a.force = false;
        var list = a.set.branches[j];
        a.branchI = 0;
        while (a.branchI < list.Length && list[a.branchI].pos <= q) a.branchI++;     // this split is decided
        a.switches++;
        a.lastSwitch = time;
        people[a.person].switches++;
        stats.switches++;
        stats.savedSum += cur - alt;
        if (stats.switchLog.Count < 40)
            stats.switchLog.Add($"{ClockText} {people[a.person].src.name}: {a.set.routes[a.prevRoute].src.id} -> {r.src.id} tại làn {r.lanes[q]}, còn {cur:F0} s -> {alt:F0} s");
    }

    /// How many times this person changed route since the last Init, -1 if they are not in the running traffic.
    public int SwitchesOf(RosterPerson p)
    {
        var e = people.Find(x => x.src == p);
        return e != null ? e.switches : -1;
    }

    // ------------------------------------------------------------------ pose
    Vector3 Sample(Veh a, float d)
    {
        float lat = a.lat;
        var l = net.lanes[a.lane];
        if (d > l.Length && a.next >= 0) return net.Pos(a.next, d - l.Length, lat);
        if (d < 0f && a.prev >= 0) return net.Pos(a.prev, net.lanes[a.prev].Length + d, lat);
        return net.Pos(a.lane, d, lat);
    }

    public void Pose()
    {
        foreach (var a in vehs)
        {
            if (!a.active) continue;
            float half = (a.car ? a.slot.car.wheelbase : a.slot.moto.wheelbase) * 0.5f;
            Vector3 f = Sample(a, a.s + half), r = Sample(a, a.s - half);
            var fwd = f - r;
            if (fwd.sqrMagnitude < 1e-6f) fwd = net.Dir(a.lane, a.s);
            var tr = a.car ? a.slot.car.transform : a.slot.moto.transform;
            tr.SetPositionAndRotation((f + r) * 0.5f, Quaternion.LookRotation(fwd, Vector3.up));
            if (a.car) a.slot.car.Drive(a.dist, a.steer);
            else a.slot.moto.Drive(a.dist, a.steer, a.lean);
            a.dist = 0f;
        }
        ShowLights();
    }

    // ------------------------------------------------------------------ tools
    /// Position / heading of an active bike (screenshots); onFlyover = only bikes on a flyover lane.
    public bool FindVehicle(bool onFlyover, out Vector3 pos, out Vector3 fwd)
    {
        foreach (var a in vehs)
        {
            if (!a.active || (onFlyover && !net.lanes[a.lane].fly) || a.lane < 0) continue;
            pos = net.Pos(a.lane, a.s, a.lat);
            fwd = net.Dir(a.lane, a.s);
            return true;
        }
        pos = fwd = Vector3.zero;
        return false;
    }

    /// An active car (screenshots), the one nearest to `near`.
    public bool FindCar(Vector3 near, out Vector3 pos, out Vector3 fwd)
    {
        float best = float.MaxValue;
        pos = fwd = Vector3.zero;
        foreach (var a in vehs)
        {
            if (!a.active || !a.car) continue;
            var p = net.Pos(a.lane, a.s, a.lat);
            float d = (p - near).sqrMagnitude;
            if (d >= best) continue;
            best = d; pos = p; fwd = net.Dir(a.lane, a.s);
        }
        return best < float.MaxValue;
    }

    /// The active bike nearest to `near` (screenshots).
    public bool FindVehicleNear(Vector3 near, out Vector3 pos, out Vector3 fwd)
    {
        float best = float.MaxValue;
        pos = fwd = Vector3.zero;
        foreach (var a in vehs)
        {
            if (!a.active) continue;
            var p = net.Pos(a.lane, a.s, a.lat);
            float d = (p - near).sqrMagnitude;
            if (d >= best) continue;
            best = d; pos = p; fwd = net.Dir(a.lane, a.s);
        }
        return best < float.MaxValue;
    }

    /// State of vehicle `i` (index in the pool, stable until the next Init); false if the index is invalid or the vehicle is parked.
    public bool GetInfo(int i, out VehicleInfo info)
    {
        info = default;
        if (i < 0 || i >= vehs.Count || !vehs[i].active) return false;
        var a = vehs[i];
        var ln = net.lanes[a.lane];
        info.active = true;
        info.car = a.car;
        info.isLink = ln.link;
        info.onFly = ln.fly;
        info.blocked = a.blocked;
        info.forced = a.force;
        info.atRed = a.atRed;
        info.lane = a.lane;
        info.speed = a.v;
        info.wanted = a.wanted;
        info.accel = a.acc;
        info.lat = a.lat;
        info.wait = a.wait;
        info.patience = P(a).patience;
        info.pos = net.Pos(a.lane, a.s, a.lat);
        info.fwd = net.Dir(a.lane, a.s);
        info.leadKind = a.leadKind;
        info.leadGap = a.leadGap;
        info.leadSpeed = a.leadV;
        if (a.leadKind == 1 && a.leadVeh != null && a.leadVeh.active) info.leadPos = net.Pos(a.leadVeh.lane, a.leadVeh.s, a.leadVeh.lat);
        else if (a.leadKind != 0) info.leadPos = Sample(a, a.s + a.leadGap + 0.5f * a.len);
        else info.leadPos = info.pos;
        return true;
    }

    /// The active vehicle nearest to the ray (distance from its body, 1 m above the road, under `radius`); -1 if none.
    public int PickVehicle(Ray ray, float radius)
    {
        int best = -1;
        float bestD = radius;
        for (int i = 0; i < vehs.Count; i++)
        {
            var a = vehs[i];
            if (!a.active) continue;
            var c = net.Pos(a.lane, a.s, a.lat) + Vector3.up;
            float t = Mathf.Max(0f, Vector3.Dot(c - ray.origin, ray.direction));
            float d = Vector3.Distance(c, ray.origin + ray.direction * t);
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    // live numbers for the Behaviour window (the Stats averages need `measure`, off in play mode)
    public float CurrentKmh
    {
        get
        {
            float sum = 0f;
            int n = 0;
            foreach (var a in vehs) if (a.active) { sum += a.v; n++; }
            return n > 0 ? sum / n * 3.6f : 0f;
        }
    }

    public int BlockedCount { get { int n = 0; foreach (var a in vehs) if (a.active && a.blocked) n++; return n; } }
    public int AtRedCount { get { int n = 0; foreach (var a in vehs) if (a.active && a.atRed) n++; return n; } }

    public int StuckCount(float seconds)
    {
        int n = 0;
        foreach (var a in vehs) if (a.active && a.wait > seconds) n++;
        return n;
    }

    // ------------------------------------------------------------------ live view (Plan GATE G4)
    void FlowSnapshot()
    {
        var snap = new int[2 * laneEntered.Length];
        laneEntered.CopyTo(snap, 0);
        laneLeft.CopyTo(snap, laneEntered.Length);
        flowHistory.Add(snap);
        flowNext += FlowBin;
    }

    /// Finished 30 s bins since the start.
    public int FlowBins => flowHistory.Count;
    public float ClockStart => clockStart;

    /// Vehicles that had come onto the `entered` lanes or driven off the end of the `left` lanes by the end of bin `bin`
    /// (a bin not finished yet = until now).
    public int FlowTotal(int[] entered, int[] left, int bin)
    {
        if (laneEntered == null || bin < 0) return 0;
        int n = laneEntered.Length, sum = 0;
        if (bin >= flowHistory.Count)
        {
            foreach (int l in entered) sum += laneEntered[l];
            foreach (int l in left) sum += laneLeft[l];
            return sum;
        }
        var snap = flowHistory[bin];
        foreach (int l in entered) sum += snap[l];
        foreach (int l in left) sum += snap[n + l];
        return sum;
    }

    /// The trip of the person on vehicle `i`; false if the vehicle is parked or not part of a roster.
    public struct TripInfo
    {
        public RosterPerson person;
        public string route;
        public int leg, legs, switches, laneChanges;
        public float planned, delay, elapsed;      // planned: seconds after midnight; elapsed: s on the road
    }

    public bool GetTrip(int i, out TripInfo t)
    {
        t = default;
        if (i < 0 || i >= vehs.Count || !vehs[i].active || vehs[i].person < 0) return false;
        var a = vehs[i];
        var pe = people[a.person];
        t.person = pe.src;
        t.route = a.live != null && a.live.src != null ? a.live.src.name : "";
        t.leg = a.leg;
        t.legs = pe.legs.Length;
        t.switches = a.switches;
        t.laneChanges = a.laneChanges;
        t.planned = clockStart + a.tripT0;
        t.delay = a.startDelay;
        t.elapsed = time - a.tripT0 - a.startDelay;
        return true;
    }

    // ------------------------------------------------------------------ timetable: live numbers
    public float ScenarioTime => time;
    public int WaitingToStart => due.Count;
    public int TripsPending => pending.Count;
    public bool ScheduleDone => Scheduled && pending.Count == 0 && due.Count == 0 && ActiveCount == 0;
    public string ClockText { get { int m = Mathf.FloorToInt(clockStart + time); return $"{m / 3600 % 24:00}:{m / 60 % 60:00}:{m % 60:00}"; } }

    public int TripCount { get { int n = 0; foreach (var p in people) n += p.legs.Length; return n; } }

    public string ScheduleSummary()
    {
        return $"clock {ClockText}, people {people.Count}, trips {stats.tripsDone}/{TripCount} done ({stats.tripsStarted} started, {due.Count} waiting to start, {pending.Count} still to come), " +
               $"max on the road {stats.maxActive}, off route {stats.offRoute}, delay avg {(stats.tripsStarted > 0 ? stats.delaySum / stats.tripsStarted : 0f):F1} s max {stats.delayMax:F0} s, " +
               $"max waiting {stats.maxWaiting}, routes connected again {stats.reconnected}, roster errors {stats.rosterErrors.Count}, " + Summary() +
               $", avg trip {(stats.tripsDone > 0 ? stats.tripTimeSum / stats.tripsDone : 0f):F1} s, route changes {stats.switches} (back to a route left before {stats.switchedBack}, chosen at departure {stats.departChoices}), lane changes {stats.laneChanges}";
    }

    public string Summary() =>
        $"active {ActiveCount} ({ActiveCars} cars), spawned {stats.spawned}, left the map {stats.finished}, avg speed {stats.AvgKmh:F1} km/h, " +
        $"min centre distance {stats.minDist:F2} m, frames under 0.8 m {stats.collisionFrames}, forced entries {stats.forced}, " +
        $"max wait {stats.maxWait:F1} s, stuck now {StuckCount(20f)}, flyover entries {stats.flyEnters}, dead ends {stats.deadEnds}, " +
        $"at red now {AtRedCount}, crossed on red {stats.redCrossed}";
}
