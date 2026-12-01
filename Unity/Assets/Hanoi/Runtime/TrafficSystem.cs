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
///    Hanoi/Traffic/Hành vi xe;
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
///  - spreading out (Plan SPREAD, replaces the stored alternatives of Plan GATE R4): every lane costs seconds from its smoothed
///    mean speed and how many riders are on it or about to come onto it. Near the end of each lane a person compares the rest
///    of their way with the best other turn (a field "seconds to the end of the trip" per destination, Dijkstra backwards,
///    once per sample) and, when it saves enough by the roster's thresholds (bold riders ask less, calm ones more), replaces
///    the rest of the way. A new way counts at once on the lanes it goes to, so the next riders see the detour filling up.
///    Random traffic picks its turns away from crowded lanes;
///  - open road (Plan CHAOS step 3, openRoad): the lane is only the book-keeping of the route (which link the vehicle takes at
///    the junction); a vehicle may ride anywhere across the road of its direction (the lanes beside its own, `adjacent`),
///    narrowing back to its own lane over TaperLen m before the last TaperEnd m. Following, room to move sideways, start /
///    spawn room and the queue past a junction see the vehicles of the lanes beside. A bike riding inside the lane beside
///    takes it over when its route can go on from there (TryAdopt);
///  - gap seeking (Plan CHAOS step 4, weaveAll): every bike, also in random traffic, looks every few steps for the best place
///    across the road: clear road ahead plus how fast the column there moves (ReachAhead), the middles of the gaps between
///    the riders ahead, minus the cost of moving sideways and of a place it would have to leave before the junction. Each
///    rider has a boldness (profile.boldMin..boldMax, rolled per rider): bold ones look more often, mind moving sideways
///    less, pass closer (side gap down to 1 - Squeeze) and paddle sideways into a gap while standing in a queue. On a clear
///    road a rider drifts to their own place (slow ones keep right, fast ones left);
///  - cars among the bikes (2026-11-18): cars pick their place too (SeekPlace, rolling, far from the junction, their whole
///    body inside their lane or a lane beside their route can take over, larger threshold, 2.2 m from another car beside);
///    optional (carCutInRule, off): a bike does not swerve into the column of a rolling car that would then have to brake
///    harder than the rider allows (CutsIn: 1 m/s2 calm .. 2.5 bold; in front of a standing car it may);
///  - sideways motion is bicycle kinematics (Plan CHAOS step 2, SideMotion): a vehicle moves across its lane only by
///    pointing its nose off it, as tight as its steering lock allows at its speed; standing vehicles do not slide;
///  - each bike is placed from its two axle points on the lane (slopes of the flyover), turned by its heading off the
///    lane, leans / steers with the curvature of its real path (lane bend + swerve; MotoRig.LeanFor / SteerFor).
/// Play mode: Start populates (a timetable starts empty), Update steps. Editor tools: Init / Populate / Simulate / Pose.
/// </summary>
public partial class TrafficSystem : MonoBehaviour   // game-theory layer (Plan GAME): TrafficGame.cs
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
        // new ways taken when jammed (Plan SPREAD; switchedBack / departChoices are no longer counted)
        public int switches, switchedBack, departChoices, laneChanges, waysBeside;   // waysBeside: new ways from a lane beside (TryAdopt)
        public float savedSum;                                  // seconds of estimated gain of all the changes
        // sideways motion of the bikes (Plan CHAOS): time, sideways metres, time with the heading off the lane / the
        // handlebar turned more than 10 deg / leaning more than 5 deg, largest angles
        public double bikeTime, sideMetres, yawedTime, steeredTime, leanedTime, outsideTime;   // double: millions of small steps
        public float maxYaw, maxSteer, maxLean;
        public int contactsOutside, contactsLink;   // contact frames with a vehicle outside its own lane / on a junction link
        // cars against bikes (measure on): time on the road / standing / standing blocked at a junction / standing behind a bike,
        // finished trips, s on the road and s they would take on empty roads; cutIns = a bike moving sideways became a rolling
        // car's leader closer than the car wants to follow
        public double carTime, carStand, carBlocked, carBehindBike, bikeAll, bikeStand;
        public int carTrips, bikeTrips, cutIns, carContacts;   // carContacts: contact frames with a car in the pair
        public int carStarted, bikeStarted;
        public int carContactsLink, carContactsOutside, carContactsSwerve;   // of carContacts: on a junction link / car outside its lane / car swerving
        public List<string> carContactLog = new List<string>();
        // cutIns by where the bike was: the car's lane / a lane beside / the next lane or past the junction; hard braking for
        // a new bike leader that did not move sideways / while the car itself moved sideways
        public int cutSame, cutBeside, cutAhead, hardOther, hardCarMoved;
        public int cutWorst;                 // of cutIns: the car had to brake harder than even the boldest rider may make it
        public float carTripTime, carFree, bikeTripTime, bikeFree;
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
    [Tooltip("Plan CHAOS: vehicles ride anywhere across the road of their direction, not only inside their lane.")]
    public bool openRoad = true;
    [Tooltip("Plan CHAOS: every bike looks for gaps (random traffic too); off = only the bikes of a roster, as before.")]
    public bool weaveAll = true;
    /// Bikes filling up to a stop line may also use the near part of the oncoming lane. Off: at high load both ends of a
    /// street filled the other half and met head-on (measured 2026-11-17). Read at Init.
    public bool fillOncoming;
    /// Bikes held up before a junction use the whole road, stand beside riders of other turns at the stop line and enter
    /// the junction from where they stand. Off: with the 1000-vehicle roster 14 % fewer trips and waits of 17 min
    /// (measured 2026-11-17, the ChaosCheck tool of branch traffic-chaos).
    public bool fillQueue;
    /// Bikes do not swerve in front of a rolling car that would then have to brake hard (CutsIn). Off: with the 1000-vehicle
    /// roster it cut the hard cut-ins by about a quarter but cars and bikes got slower (bikes kept off the car's column ride
    /// beside it and block its own moves; measured 2026-11-18, 6 seeds, ChaosCheck.RunCars on branch traffic-chaos).
    public bool carCutInRule;
    [NonSerialized] public int experimentOff;   // tests only: 1 squeeze, 2 paddling, 4 home place, 8 gap middles, 16 bold look rate,
                                                // 32 filling up to the stop line, 64 into the oncoming lane, 128 passing slow cars,
                                                // 256 no dead band sideways, 512 moving beside a neighbour, 1024 paddling while held up,
                                                // 2048 new ways when jammed + crowd-shy random turns (Plan SPREAD),
                                                // 8192 no cut-in rule even with carCutInRule on, 16384 cars do not pick their place (and two
                                                // cars side by side keep only the car side gap, as before)
                                                // (4096 is taken by the ChaosCheck tool of branch traffic-chaos: queue fill on)
    [Tooltip("Count vehicles in contact (statistics only, O(N^2): off in play mode, on in the editor tests).")]
    public bool measure = true;

    const float BikeLen = 1.9f, CarLen = 4.6f;
    const float JunctionZone = 15f;       // m before a lane's end where bikes stop passing each other
    const float ShortLane = 20f;          // m: a lane this short before a junction link is looked through
    const float Margin = 0.55f;           // lane edge kept free by the lateral offsets (half bike width + a little)
    const float SignalLook = 60f;         // m: a stop line further than this is not looked at yet
    const float SignalHardBrake = 6f;     // m/s2: a red is obeyed up to this braking (yellow: 1.5 x the comfortable one)
    const float JunctionOffset = 13f;     // s: the clocks of neighbouring signalled junctions do not switch together

    partial class Veh
    {
        public Slot slot;
        public int index, laneIdx;             // place in the pool, place in the lane's list (sorted by s)
        public int lane = -1, next = -1, next2 = -1, prev = -1, hold = -1, hold2 = -1;   // links held: the one on / next, and a second one ahead
        public float s, v, acc, roll, latT, lat, wait, steer, lean, steerT, leanT, dist;   // latT: wanted sideways place, m
        public float sideHeld;                 // tests: SeekPlace leaves latT alone until this time
        public float boldU;                    // 0..1 rolled per rider: boldness = lerp(profile.boldMin, boldMax, boldU)
        public TrafficProfile own;             // the person's own behaviour (roster), null = the kind's
        public float roomL, roomR;             // m it may still move left / right before someone beside (SideRoom)
        public bool merging;                   // open road: outside its lane near the end, waits for room to get back in
        public bool queue;                     // a bike filling up to the stop line (kept until it leaves the lane)
        public float mergeWait;                // s standing while merging; after the patience it squeezes into the junction
        public float latV, yaw, yawK;          // sideways speed m/s (+ = right), heading off the lane tangent rad (+ = right),
                                               // curvature that heading change adds to the lane's, 1/m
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
        public int laneChanges;                // lanes taken over in this leg (open road)
        public float lastLane;                 // time of the last lane taken over
        public int switches;                   // new ways taken in this leg (Plan SPREAD)
        public int lookLane = -1;              // lane the last look for a new way was made on, and when the next one is due there
        public float lookNext;
        public float lastSwitch, tripT0, startDelay;   // time of the last change, planned start of the trip, s it set off late
        public float tripFree;                 // s the trip takes on empty roads (statistics)
        public Veh lastLead;                   // leader of the last step (statistics: cut-ins)
        public float latPrev;                  // lat before the last Move (statistics: who came into whose column)
    }

    /// Read-only State of one vehicle (Plan TB2), see GetInfo.
    public struct VehicleInfo
    {
        public bool active, car, isLink, onFly, blocked, forced, atRed;
        public int lane, leadKind;                 // leadKind: 0 free road, 1 vehicle, 2 slower lane / curve, 3 junction stop line, 4 red light
        public float speed, wanted, accel, lat, wait, patience, leadGap, leadSpeed;
        public float latSpeed, yaw, steer, lean;   // sideways m/s, heading off the lane / handlebar / lean, deg (+ = right)
        public Vector3 pos, fwd, leadPos;
    }

    /// Changes at every Init: a vehicle index picked earlier is meaningless afterwards.
    public int generation;

    static GameObject Go(Slot sl) => sl.car != null ? sl.car.gameObject : sl.moto.gameObject;
    static float Half(Veh a, Veh o) => 0.5f * (a.len + o.len);
    TrafficProfile P(Veh a) => a.own ?? (a.car ? carProfile : motoProfile);   // own: the person's behaviour from the roster, live
    float SideGap(Veh a, Veh o)
    {
        float g = Mathf.Max(P(a).sideGap, P(o).sideGap) * ((experimentOff & 1) != 0 ? 1f : 1f - Squeeze * Mathf.Max(Bold(a), Bold(o)));
        return a.car && o.car && CarSeekOn ? Mathf.Max(g, CarCarGap) : g;   // the car side gap is meant for a bike beside
    }
    const float CarCarGap = 2.2f;   // m between the centres of two cars side by side (1.8 m wide each + 0.4)
    /// Boldness of a rider, 0..1 (Plan CHAOS step 4).
    float Bold(Veh a) { var p = P(a); return Mathf.Lerp(p.boldMin, p.boldMax, a.boldU); }
    const float Squeeze = 0.2f;   // the boldest rider passes this share closer sideways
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

    class Planned { public int person, leg; public float t; }
    class LiveRoute { public int[] lanes; public float startS, endS; public RosterRoute src; public HashSet<int> endLanes; }   // endLanes: lanes that also reach a node at the end
    class Adjacent { public int lane; public float offset, k; }               // a parallel lane of the same road; offset: m to its centre, + = to the right; k = its length / this one's
    class LanePath { public int[] route; public bool endFree, fresh; }      // fresh: a whole new way to the end of the trip (NewWayFrom)
    class LiveLeg { public LiveRoute route; public float dwell; }
    class LivePerson { public RosterPerson src; public LiveLeg[] legs; public int switches; }
    readonly List<LivePerson> people = new List<LivePerson>();
    bool rosterOn;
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
    const float LaneCool = 8f;          // s between two lanes taken over by a bike
    const int LaneMax = 4;              // lane changes per leg
    const float TaperEnd = 20f, TaperLen = 30f;   // m: the open road narrows to the own lane between TaperEnd + TaperLen and TaperEnd before the end
    const float OutsideLook = 40f;      // m before the narrowing where staying in a lane it cannot take over starts to cost
    const float OutsideCostMax = 15f;   // m of clear road that place costs at the narrowing
    readonly List<bool> takeable = new List<bool>();
    const float CorridorMax = 12f;      // m: lanes of the same road piece further sideways than this are not one road
    float[] corrLo, corrHi;             // per lane: sideways room of the whole road of its direction, m from its centre
    const int SeekEveryCalm = 12, SeekEveryBold = 4;   // steps between two looks for a better place (calm .. bold rider)
    const float HomeShare = 0.5f;       // the own place on a clear road: this share of the lane's half width, right .. left
    const float ReachTime = 2f;         // s: a column ahead moving at v is worth v * this many metres more road
    const float SeekLook = 30f;         // m: road clear this far ahead is as good as open
    const float SeekHysteresis = 1.5f;  // m: a new place must be this much better
    const float SeekCost = 0.5f;        // m of clear road a metre of moving sideways is worth
    readonly List<float> seekPlaces = new List<float>();
    // filling up to the stop line: a bike held up in the last QueueZone m before a junction (queue, red light) uses the
    // whole road of its direction and the near part of the oncoming lane, looks for gaps whatever its boldness, and
    // stands beside riders of other turns at the line; a slow / standing car is passed on its side
    const float QueueZone = 60f;        // m before the end of a lane
    const float QueueSpeed = 3f;        // m/s: slower than this (or behind something this slow) = held up
    const float OncomingKeep = 1f;      // m of the oncoming lane left free at its far side (its riders still pass)
    const float SeekMargin = 0.1f;      // m: a place beside a column is this much further than the side gap
    const float PassCost = 1f;          // m of clear road a detour around a slow car costs
    const float OppLook = 40f;          // m: oncoming riders further than this are not followed
    Adjacent[][] opposite;              // per lane: the oncoming lane of the same road piece (0 or 1)
    float[] oppLo;                      // per lane: the leftmost place a filling bike may take (into the oncoming lane)
    float seekLo, seekHi;               // LatRange of the vehicle SeekPlace is looking for
    bool QueueOn => fillQueue && (experimentOff & 32) == 0;
    bool OncomingOn => fillOncoming && (experimentOff & 64) == 0;
    bool NoDeadBand => (experimentOff & 256) == 0;
    bool BesideOn => (experimentOff & 512) == 0;
    bool HeldPaddleOn => (experimentOff & 1024) == 0;
    bool PassOn => (experimentOff & 128) == 0;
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
        GameInit();
        spawnTimer = 0f;
        time = 0f;
        stepCount = 0;            // the gap-seeking rhythm; left over from an earlier run it acted as a hidden extra seed
        pending.Clear();
        due.Clear();
        closed.Clear();
        CompileRoster();
        BuildAdjacent();
        InitSpread();
        if (rosterOn)
        {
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
        // Plan SPREAD: only the first route of a leg is played; a jammed way is replaced live (ConsiderReroute), the old
        // stored alternatives of the asset are ignored
        foreach (var p in roster.people)
        {
            var legs = new List<LiveLeg>();
            bool ok = p.legs.Count > 0;
            foreach (var g in p.legs)
            {
                LiveRoute lr = null;
                if (g.routes.Count == 0 || !live.TryGetValue(g.routes[0], out lr)) { ok = false; break; }
                if (p.car && !CarFits(lr.lanes)) { Report($"{p.name}: tuyến {g.routes[0]} có làn quá hẹp cho ô tô"); ok = false; break; }
                legs.Add(new LiveLeg { route = lr, dwell = Mathf.Max(0f, g.dwellMin) * 60f });
            }
            if (ok) people.Add(new LivePerson { src = p, legs = legs.ToArray() });
            else Report($"{p.name}: chặng không có tuyến đi được, người này không xuất phát");
        }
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
            int lane = people[due[i].person].legs[due[i].leg].route.lanes[0];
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
        var r = pe.legs[d.leg].route;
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
        if (openRoad)                                   // riders of the lanes beside may be there too
            foreach (var ad in adjacent[lane])
                foreach (var o in byLane[ad.lane])
                {
                    float os = o.s / ad.k;
                    if (os < r.startS + 0.5f * (a.len + o.len) + 2f && os > r.startS - behind - 0.5f * (a.len + o.len) - 2f
                        && Mathf.Abs(o.lat + ad.offset - lat) < SideGap(a, o)) return false;
                }
        Activate(a);
        ResetVeh(a, lane, r.startS);
        there.Add(a);
        laneEntered[lane]++;
        a.person = d.person; a.leg = d.leg; a.route = route; a.pos = 0; a.endS = r.endS;
        a.live = r; a.laneChanges = 0; a.lastLane = float.NegativeInfinity;
        a.switches = 0; a.lookLane = -1;
        a.lastSwitch = float.NegativeInfinity; a.tripT0 = d.t;
        a.next = route.Length > 1 ? route[1] : -1;
        ApplyPerson(a);                                                   // own behaviour, roll, boldness
        a.latT = lat;
        a.lat = a.latPrev = lat;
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
        a.tripFree = FreeTrip(a, r);
        a.lastLead = null;
        if (a.car) stats.carStarted++; else stats.bikeStarted++;
        stats.delaySum += delay;
        stats.delayMax = Mathf.Max(stats.delayMax, delay);
        return true;
    }

    /// Statistics: sideways offset of the lane frame of `o` (a possible leader) in the frame of `a`'s lane; NaN = not known.
    float LatOffset(Veh a, Veh o)
    {
        if (o.lane == a.lane || o.lane == a.next || o.lane == a.next2) return 0f;
        if (Array.IndexOf(net.lanes[a.lane].next, o.lane) >= 0) return 0f;                  // a sibling link
        if (a.next >= 0 && Array.IndexOf(net.lanes[a.next].next, o.lane) >= 0) return 0f;   // past the junction
        foreach (var ad in adjacent[a.lane]) if (ad.lane == o.lane) return ad.offset;
        return float.NaN;
    }

    /// Seconds the way of `r` takes on empty roads for this vehicle (its kind's mean speed under the lane limits).
    float FreeTrip(Veh a, LiveRoute r)
    {
        var p = P(a);
        float mean = 0.5f * (p.factorMin + p.factorMax), t = 0f;
        for (int j = 0; j < r.lanes.Length; j++)
        {
            var l = net.lanes[r.lanes[j]];
            float len = l.Length;
            if (j == 0) len -= r.startS;
            if (j == r.lanes.Length - 1 && r.endS >= 0f) len -= l.Length - r.endS;
            t += Mathf.Max(0f, len) / Mathf.Max(JamFloor, Mathf.Min(l.speed * p.limitFactor, p.MaxSpeed) * mean);
        }
        return t;
    }

    void FinishTrip(Veh a)
    {
        var pe = people[a.person];
        stats.tripsDone++;
        stats.tripTimeSum += time - a.tripT0;
        float onRoad = time - a.tripT0 - a.startDelay;
        if (a.car) { stats.carTrips++; stats.carTripTime += onRoad; stats.carFree += a.tripFree; }
        else { stats.bikeTrips++; stats.bikeTripTime += onRoad; stats.bikeFree += a.tripFree; }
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
        if (!openRoad || adjacent == null || net.lanes[lane].link) return false;
        float half = 0.5f * net.lanes[lane].width + 0.5f;
        foreach (var ad in adjacent[lane])                   // riders of the lanes beside inside this one
            foreach (var a in vehs)
                if (a.active && a.lane == ad.lane && Mathf.Abs(a.s / ad.k - s) < dist && Mathf.Abs(a.lat + ad.offset) < half) return true;
        return false;
    }

    static float Hash01(int x)
    {
        unchecked { uint h = (uint)x * 2654435761u; h ^= h >> 15; h *= 2246822519u; h ^= h >> 13; return (h & 0xFFFFFF) / 16777216f; }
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
        a.boldU = (float)rng.NextDouble();
        if (gameOn) { a.level = RollLevel(); a.gPat = rolledPat; RollNorm(a); a.gLevelSet = true; gameStats.spawnedBy[a.level]++; }   // own generator: the traffic draws stay the same
        a.latT = a.car ? 0f : (float)(rng.NextDouble() * 2 - 1) * LatMax(lane);   // cars keep the lane centre
        a.lat = a.latPrev = a.latT;
        a.v = vFrac *Mathf.Max(2.5f, Wanted(a, net.lanes[lane].speed));
        a.onFly = net.lanes[lane].fly;
        if (a.car) GameSize(a);                            // Plan GAME: big vehicle or car (no-op with the game off)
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
        GameTint(a);                                       // Plan GAME: colour of the level (or back to the materials)
        Go(a.slot).SetActive(true);
        stats.spawned++;
        return true;
    }

    void ResetVeh(Veh a, int lane, float s)
    {
        a.lane = lane; a.s = s; a.prev = -1; a.hold = a.hold2 = -1; a.next2 = -1;
        a.acc = a.wait = a.steer = a.lean = a.steerT = a.leanT = a.dist = 0f;
        a.latV = a.yaw = a.yawK = 0f;
        a.mergeWait = 0f;
        a.merging = a.queue = false;
        a.sideHeld = float.NegativeInfinity;
        a.force = a.blocked = a.atRed = false;
        a.sigSeen = a.sigGo = -1;
        a.endS = -1f;
        a.own = null;
        GameReset(a);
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

    /// Random traffic goes where it likes, but less into a crowded lane (Plan SPREAD): the weight falls with the wait there.
    float Weight(int lane, TrafficProfile p) =>
        (Mathf.Abs(net.lanes[lane].turn) < 35f ? p.straightBias : 1f) / (SpreadOn && crowd != null ? 1f + crowd[lane] / CrowdScale : 1f);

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
        long t = profile ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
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
        stepCount++;
        t = Tick(0, t);
        foreach (var a in vehs) if (a.active) UpdateQueue(a);
        if (Scheduled || weaveAll)
            foreach (var a in vehs)
            {
                if (!a.active) continue;
                if (a.car) { if (CarSeekOn && (stepCount + a.index) % CarSeekEvery == 0) SeekPlace(a); }
                else if ((stepCount + a.index) % ((experimentOff & 16) != 0 ? 8 : a.queue ? SeekEveryBold : Mathf.RoundToInt(Mathf.Lerp(SeekEveryCalm, SeekEveryBold, Bold(a)))) == 0) SeekPlace(a);
            }
        t = Tick(1, t);
        if (laneV != null && (sampleLeft -= dt) <= 0f) { sampleLeft += SampleEvery; SampleLanes(); }
        if (Rerouting) foreach (var a in vehs) if (a.active && a.route != null) ConsiderReroute(a);
        t = Tick(2, t);
        foreach (var a in vehs) if (a.active) { SideRoom(a); a.acc = Accel(a); }
        t = Tick(3, t);
        foreach (var a in vehs) if (a.active) Move(a, dt);
        t = Tick(4, t);
        if (measure) Measure(dt);
        Tick(5, t);
        if (Scheduled) stats.maxActive = Mathf.Max(stats.maxActive, ActiveCount);
    }

    /// Tools (scale bench): time the parts of Step into phaseMs (ms summed since the last reset).
    [NonSerialized] public bool profile;
    public readonly double[] phaseMs = new double[PhaseNames.Length];
    public static readonly string[] PhaseNames = { "lists", "gap seeking", "lane speeds + new ways", "room + following", "moving", "statistics" };

    long Tick(int phase, long t0)
    {
        if (!profile) return 0;
        long t = System.Diagnostics.Stopwatch.GetTimestamp();
        phaseMs[phase] += (t - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        return t;
    }

    /// a.queue: a bike in the last QueueZone m of a lane that is held up (slow itself, or behind something slow that is not
    /// just a curve) fills up to the stop line; it stays so until it leaves the lane, so it never has to merge back.
    void UpdateQueue(Veh a)
    {
        var ln = net.lanes[a.lane];
        if (a.car || ln.link || !openRoad || !QueueOn || ln.Length - a.s > QueueZone) { a.queue = false; return; }
        if (!a.queue && (a.v < QueueSpeed || (a.leadKind != 0 && a.leadKind != 2 && a.leadV < QueueSpeed && a.leadGap < 15f))) a.queue = true;
    }

    void FillLanes()
    {
        foreach (var l in byLane) l.Clear();
        foreach (var a in vehs) if (a.active) byLane[a.lane].Add(a);
    }

    static readonly Comparison<Veh> ByPosition = (x, y) => x.s.CompareTo(y.s);

    void SortLanes()
    {
        if (carsByLane == null || carsByLane.Length != byLane.Length)
        {
            carsByLane = new List<Veh>[byLane.Length];
            for (int i = 0; i < carsByLane.Length; i++) carsByLane[i] = new List<Veh>();
        }
        for (int k = 0; k < byLane.Length; k++)
        {
            var l = byLane[k];
            if (l.Count > 1) l.Sort(ByPosition);
            var c = carsByLane[k];
            c.Clear();
            for (int i = 0; i < l.Count; i++) { l[i].laneIdx = i; if (l[i].car) c.Add(l[i]); }
        }
    }

    List<Veh>[] carsByLane;     // per lane: its cars, sorted by s (with the lane lists, every step)

    /// True when everything from this gap on is too far to be the tightest constraint: the lists are sorted by position, so the
    /// scan stops there. `reach` is the largest desired gap of the vehicle (a standing leader), `gap` the smallest possible gap.
    static bool TooFar(float ratio, float reach, float gap) => ratio > 0f && gap > 0f && reach <= ratio * gap;

    float Accel(Veh a)
    {
        var p = P(a);
        var ln = net.lanes[a.lane];
        float v0 = Mathf.Max(2.5f, Wanted(a, ln.speed));
        if (gameOn && a.gPush) v0 *= PushSpeed;                       // Plan GAME: a committed bully speeds up (signal)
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
        float widest = 0.5f * (a.len + MaxLen);                       // the longest vehicle ahead: smallest gap at a position
        var same = byLane[a.lane];
        for (int i = a.laneIdx + 1; i < same.Count; i++)
        {
            var o = same[i];
            if (TooFar(ratio, reach, o.s - a.s - widest)) break;
            if (o == a || o.s <= a.s) continue;
            // no passing side by side near the end of a lane: the paths of the junction ahead split / merge there
            // (bikes filling up to the stop line stand beside vehicles of other turns: the links sort them out one after another)
            if ((dEnd >= JunctionZone || (Scheduled && o.next == a.next) || a.queue) &&Mathf.Abs(o.lat - a.lat) >= SideGap(a, o)) continue;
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
        if (openRoad && !ln.link)                  // open road: riders of the lanes beside in front of it
            foreach (var ad in adjacent[a.lane])
            {
                var other = byLane[ad.lane];
                for (int i = FirstAfter(other, a.s * ad.k); i < other.Count; i++)
                {
                    var o = other[i];
                    float os = o.s / ad.k;
                    if (TooFar(ratio, reach, os - a.s - widest)) break;
                    if (Mathf.Abs(o.lat + ad.offset - a.lat) >= SideGap(a, o)) continue;
                    Lead(a, ref ratio, os - a.s - Half(a, o), o.v, o, 1);
                }
            }
        if (opposite != null && !ln.link)          // the oncoming lane: head-on, so its riders come closer at -o.v
            foreach (var op in opposite[a.lane])
            {
                var other = byLane[op.lane];
                float lb = net.lanes[op.lane].Length;
                for (int i = other.Count - 1; i >= 0; i--)                // falling s there = rising s here
                {
                    var o = other[i];
                    float os = (lb - o.s) / op.k;
                    if (os <= a.s) continue;
                    if (os - a.s - widest > OppLook) break;
                    if (Mathf.Abs(op.offset - o.lat - a.lat) >= SideGap(a, o)) continue;
                    Lead(a, ref ratio, os - a.s - Half(a, o), -o.v, o, 1);
                }
            }
        a.blocked = false;
        if (a.endS >= 0f && a.pos == a.route.Length - 1) Lead(a, ref ratio, a.endS - a.s + p.minGap, 0f, null, 2);   // parks at the end of the route
        // open road: still outside its own lane where the road narrows back to it -> wait before the junction zone to get in
        a.merging = openRoad && !ln.link && !a.queue && dEnd < TaperEnd + TaperLen && Mathf.Abs(a.lat) > LatMax(a.lane) + 0.15f;
        if (!a.merging) a.mergeWait = 0f;
        else if (a.mergeWait < p.patience) Lead(a, ref ratio, dEnd - JunctionZone - 0.5f * a.len, 0f, null, 3);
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
            if (gameOn && !a.atRed && tgt >= 0 && a.hold != tgt && a.hold2 != tgt && (a.gTgt == tgt || dStop < GameZone(a, p)))
                GameJunction(a, tgt, dStop, p, ref ratio);                // Plan GAME: Level-k / Bayes / commitment
            else if (gameOn && tgt >= 0 && (a.hold == tgt || a.hold2 == tgt))
                GameEmergency(a, tgt, dStop, ref ratio);
            else if (!gameOn && !a.atRed && tgt >= 0 && a.hold != tgt && a.hold2 != tgt && dStop < a.v * a.v / (2f * p.brake) + 3f)
            {
                bool room = ExitHasRoom(a, tgt);
                // a long wait may squeeze past the cross traffic, never into a full exit: standing inside the junction
                // would hold it against everyone and lock it
                if (room && (a.force || CanEnter(tgt))) { Reserve(a, tgt); if (a.force) stats.forced++; }
                else
                {
                    a.blocked = true;
                    a.waitSignalled = net.lanes[tgt].signalled || !room;   // a queue ahead clears by itself: same long patience as under a light
                    Lead(a, ref ratio, dStop - 0.5f * a.len - 0.1f, 0f, null, 3);
                }
            }
        }
        if (gameOn && a.car) GameCutInCheck(a);                      // Plan GAME: cut-ins in front of cars / big vehicles
        if (a.car && measure)
        {
            // a bike leader that makes the rolling car brake harder than CutInBrake: did the bike just come into the car's
            // column (last step), did the car move into the bike's, or is it a leader that was there already
            var nb = a.leadKind == 1 ? a.leadVeh : null;
            float need = nb != null ? p.accel * (ratio * ratio - 1f) : 0f;
            if (nb != null && !nb.car && a.v > 1f && need > CutInBrake)
            {
                float off = LatOffset(a, nb), g = SideGap(a, nb);
                bool known = !float.IsNaN(off);
                if (known && Mathf.Abs(nb.latPrev + off - a.lat) >= g && Mathf.Abs(nb.lat + off - a.lat) < g)
                {
                    stats.cutIns++;
                    if (need > CutInBrake * CutInBold) stats.cutWorst++;
                    if (nb.lane == a.lane) stats.cutSame++;
                    else if (Array.Exists(adjacent[a.lane], x => x.lane == nb.lane)) stats.cutBeside++;
                    else stats.cutAhead++;
                }
                else if (known && Mathf.Abs(nb.lat + off - a.latPrev) >= g && Mathf.Abs(nb.lat + off - a.lat) < g) stats.hardCarMoved++;
                else if (nb != a.lastLead) stats.hardOther++;
            }
            a.lastLead = nb;
        }
        float free = 1f - Mathf.Pow(a.v / v0, 4f);
        float acc = Mathf.Clamp(p.accel * (free - ratio * ratio), -7f, p.accel);
        if (gameOn && a.gHes > 0f && acc > 0f) acc = 0f;               // Plan GAME: hesitating after a Leader/Follower flip
        if (a.big && acc < -BigMaxBrake) acc = -BigMaxBrake;           // Plan GAME: a heavy vehicle cannot stop like a car
        return acc;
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
        if (gameOn && GameRunsRed(a, sl, dist)) { a.sigGo = sl; return false; }   // Plan GAME: violator / following the crowd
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
        return QueueFree(a, byLane[link], float.MaxValue) && (nx.Length == 0 || (ExitFree(a, byLane[nx[0]], a.len + 2f) && BesideFree(a, nx[0], a.len + 2f)));
    }

    const float ExitLook = 1f;   // s: a rider at the start of the exit counts where it will be by then (a crawling queue is full)

    /// Nobody of `lane` (side by side with `a`) is within `within` m of its start, counted where it will be in ExitLook s.
    bool ExitFree(Veh a, List<Veh> lane, float within)
    {
        for (int i = 0; i < lane.Count; i++)
        {
            var o = lane[i];
            if (o.s - 0.5f * o.len >= within) break;   // sorted by position
            if (o != a && o.s - 0.5f * o.len + o.v * ExitLook < within && Mathf.Abs(o.lat - a.lat) < SideGap(a, o)) return false;
        }
        return true;
    }

    /// Open road: nobody of the lanes beside `lane` stands in the way within `within` m of its start.
    bool BesideFree(Veh a, int lane, float within)
    {
        if (!openRoad || adjacent == null) return true;
        foreach (var ad in adjacent[lane])
            foreach (var o in byLane[ad.lane])
            {
                if (o.s / ad.k - 0.5f * o.len >= within) break;
                if (o.s / ad.k - 0.5f * o.len + o.v * ExitLook < within && Mathf.Abs(o.lat + ad.offset - a.lat) < SideGap(a, o)) return false;
            }
        if (opposite != null)                      // riders of the oncoming lane filling up to their stop line at its start
            foreach (var op in opposite[lane])
            {
                var l = byLane[op.lane];
                float lb = net.lanes[op.lane].Length;
                for (int i = l.Count - 1; i >= 0; i--)
                {
                    var o = l[i];
                    if ((lb - o.s) / op.k - 0.5f * o.len >= within) break;
                    if (Mathf.Abs(op.offset - o.lat - a.lat) < SideGap(a, o)) return false;
                }
            }
        return true;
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
        float latBefore = a.lat;
        a.latPrev = a.lat;
        if (gameOn) GameMove(a, dt);
        a.v = Mathf.Max(0f, a.v + a.acc * dt);
        float ds = a.v * dt;
        var cur = net.lanes[a.lane];
        if (gameOn && cur.signal > 0 && a.s < cur.stopS && a.s + ds >= cur.stopS) GameStopLine(a);   // Plan GAME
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
            float limit = P(a).patience * (gameOn ? a.gPat : 1f) + (useSignals && a.waitSignalled ? 2f * (signalGreen + signalYellow + signalAllRed) : 0f);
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
            if (gameOn && ln.link) GameLeftLink(a.lane);                          // Plan GAME: post-encroachment time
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
            if (gameOn && a.gTgt == a.lane) GameEnd(a);                           // Plan GAME: entered without a decision to go
            if (gameOn && ln.link) GameEnteredLink(a, a.lane);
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
        SideMotion(a, dt);
        float k = net.Curvature(a.lane, a.s) + a.yawK;               // the lane's bend + the swerve
        a.steerT = a.car ? Mathf.Clamp(Mathf.Atan(a.slot.car.wheelbase * k) * Mathf.Rad2Deg, -30f, 30f) : a.slot.moto.SteerFor(k);
        a.leanT = a.car ? 0f : MotoRig.LeanFor(a.v, k);
        a.steer = Mathf.MoveTowards(a.steer, a.steerT, 90f * dt);
        a.lean = Mathf.MoveTowards(a.lean, a.leanT, 40f * dt);
        if (!a.car)
        {
            stats.bikeTime += dt;
            stats.sideMetres += Mathf.Abs(a.lat - latBefore);
            if (Mathf.Abs(a.lat) > 0.5f * net.lanes[a.lane].width) stats.outsideTime += dt;
            float yawDeg = Mathf.Abs(a.yaw) * Mathf.Rad2Deg, st = Mathf.Abs(a.steer), le = Mathf.Abs(a.lean);
            if (yawDeg > 3f) stats.yawedTime += dt;
            if (st > 10f) stats.steeredTime += dt;
            if (le > 5f) stats.leanedTime += dt;
            stats.maxYaw = Mathf.Max(stats.maxYaw, yawDeg);
            stats.maxSteer = Mathf.Max(stats.maxSteer, Mathf.Min(st, a.slot.moto.maxSteer));
            stats.maxLean = Mathf.Max(stats.maxLean, le);
        }
    }

    const float CreepSpeed = 0.4f;   // m/s: a bike waiting to merge back into its lane paddles across this fast
    const float YawRateMax = 1.2f;   // rad/s (~70 deg/s): fastest a rider swings the nose of the bike
    const float SwerveTau = 0.35f;   // s: the nose settles on the wanted heading in about this time
    const float LeanRate = 0.7f;     // rad/s (~40 deg/s): fastest a rider changes the lean
    const float SteerRate = 1.5f;    // rad/s (~90 deg/s): fastest a rider turns the handlebar

    /// Bicycle kinematics across the lane (Plan CHAOS step 2). A vehicle moves sideways only by pointing its nose off
    /// the lane: latV = v sin(yaw), yaw' = v * yawK. The swerve curvature yawK (what the handlebar and the lean add to
    /// the lane's bend) is a state that changes no faster than a rider can lean (LeanRate, slow at speed) or turn the
    /// handlebar (SteerRate), and never past the steering lock: a swerve is an S (lean in, run across, lean out), a
    /// standing bike does not slide and keeps its handlebar straight, a slow one turns the handlebar a lot. The wanted
    /// heading gives the wanted sideways speed (profile.lateralSpeed, braked with profile.lateralAccel or what the
    /// speed allows, so it straightens up on its place) and is never more than profile.maxYaw off the lane.
    void SideMotion(Veh a, float dt)
    {
        var p = P(a);
        LatRange(a, out float lo, out float hi);
        float want = Mathf.Clamp(Mathf.Clamp(a.latT, lo, hi), a.lat - a.roomL, a.lat + a.roomR);   // never into someone beside
        float e = want - a.lat;
        // waiting to merge, or a bold rider stuck behind someone with a better place beside: the rider paddles across
        // (a bike filling up to the stop line paddles whatever holds it up: a red light, the junction, a rider ahead)
        bool paddle = a.merging || ((experimentOff & 2) == 0 && !a.car && Mathf.Abs(e) > (NoDeadBand ? 0.02f : 0.05f)
                                    && ((a.leadKind == 1 && a.leadGap < 4f && (Bold(a) > 0.3f || a.queue)) || (HeldPaddleOn && a.queue && a.v < 0.5f)));
        float v = paddle ? Mathf.Max(a.v, CreepSpeed) : a.v;
        if (a.merging && a.v < 0.5f) a.mergeWait += dt;
        float wb = a.car ? a.slot.car.wheelbase : a.slot.moto.wheelbase;
        float kMax = Mathf.Tan((a.car ? 30f : a.slot.moto.maxSteer) * Mathf.Deg2Rad) / wb;
        float side = Mathf.Max(0.05f, Mathf.Min(p.lateralAccel, 0.5f * v * Mathf.Min(v * kMax, YawRateMax)));
        float vWant = Mathf.Abs(e) < 0.02f ? 0f : Mathf.Sign(e) * Mathf.Min(p.lateralSpeed, Mathf.Sqrt(2f * side * Mathf.Abs(e)));
        float yawMax = p.maxYaw * Mathf.Deg2Rad;
        float yawWant = v > 0.05f ? Mathf.Asin(Mathf.Clamp(vWant / v, -Mathf.Sin(yawMax), Mathf.Sin(yawMax))) : a.yaw;
        float kWant = Mathf.Clamp((yawWant - a.yaw) / (Mathf.Max(v, 0.3f) * SwerveTau), -kMax, kMax) * Mathf.Clamp01(v / 0.5f);
        float kRate = Mathf.Min(SteerRate / wb, a.car ? SteerRate / wb : 9.81f * LeanRate / Mathf.Max(v * v, 0.25f));
        a.yawK = Mathf.MoveTowards(a.yawK, kWant, kRate * dt);
        a.yaw = Mathf.Clamp(a.yaw + v * a.yawK * dt, -yawMax, yawMax);
        a.latV = v * Mathf.Sin(a.yaw);
        a.lat += a.latV * dt;
    }

    void Despawn(Veh a)
    {
        if (a.hold >= 0) { holders[a.hold]--; a.hold = -1; }
        if (a.hold2 >= 0) { holders[a.hold2]--; a.hold2 = -1; }
        a.active = false;
        a.own = null;                                  // a parked slot looks like its kind (start-room checks of the next trip)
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
            if (a.car)
            {
                stats.carTime += dt;
                if (a.v < 0.5f)
                {
                    stats.carStand += dt;
                    if (a.blocked) stats.carBlocked += dt;
                    else if (a.leadKind == 1 && a.leadVeh != null && !a.leadVeh.car) stats.carBehindBike += dt;
                }
            }
            else { stats.bikeAll += dt; if (a.v < 0.5f) stats.bikeStand += dt; }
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
                if (d < HalfWidth(a) + HalfWidth(b))                          // body half widths
                {
                    stats.collisionFrames++;
                    if (a.car || b.car)
                    {
                        stats.carContacts++;
                        var c = a.car ? a : b;
                        if (net.lanes[a.lane].link || net.lanes[b.lane].link) stats.carContactsLink++;
                        else if (Outside(c) || c.merging) stats.carContactsOutside++;
                        else if (Mathf.Abs(c.latV) > 0.02f) stats.carContactsSwerve++;
                        if (stats.carContactLog.Count < 6 && (stats.carContactLog.Count == 0 || stats.carContacts % 500 == 0))
                            stats.carContactLog.Add($"t {time:F1}s car lane {c.lane}{(net.lanes[c.lane].link ? " link" : "")} s {c.s:F1}/{net.lanes[c.lane].Length:F1} lat {c.lat:F2} latT {c.latT:F2} latV {c.latV:F2} v {c.v:F1} merging {c.merging} | " +
                                                    $"other {(a.car ? b : a).lane} s {(a.car ? b : a).s:F1} lat {(a.car ? b : a).lat:F2} v {(a.car ? b : a).v:F1} d {d:F2}");
                    }
                    if (Outside(a) || Outside(b)) stats.contactsOutside++;
                    if (net.lanes[a.lane].link || net.lanes[b.lane].link) stats.contactsLink++;
                    if (stats.overlaps.Count < 14)
                        stats.overlaps.Add($"t {time:F1}s d {d:F2}: A lane {a.lane}{(net.lanes[a.lane].link ? " link" : "")} s {a.s:F1}/{net.lanes[a.lane].Length:F1} v {a.v:F1} " +
                                           $"hold {a.hold} blk {a.blocked} frc {a.force} next {a.next} lat {a.lat:F1} | B lane {b.lane}{(net.lanes[b.lane].link ? " link" : "")} " +
                                           $"s {b.s:F1}/{net.lanes[b.lane].Length:F1} v {b.v:F1} hold {b.hold} blk {b.blocked} frc {b.force} next {b.next} lat {b.lat:F1}");
                }
            }
        }
    }

    // ------------------------------------------------------------------ open road (Plan CHAOS step 3) + weaving (Plan GATE S2)
    struct Seen { public Veh o; public float s, lat, v; }   // another vehicle, seen in the frame of a vehicle's lane (v along it)
    readonly List<Seen> seen = new List<Seen>();
    static readonly Comparison<Seen> SeenByPosition = (x, y) => x.s.CompareTo(y.s);

    /// First index of a lane list (sorted by s) with s > `s`.
    static int FirstAfter(List<Veh> l, float s)
    {
        int lo = 0, hi = l.Count;
        while (lo < hi) { int m = (lo + hi) >> 1; if (l[m].s <= s) lo = m + 1; else hi = m; }
        return lo;
    }

    /// a.roomL / a.roomR: how far the vehicle may move sideways before it would touch someone riding beside it (own lane and
    /// lanes beside, lists sorted by s). Run every step before Accel: the sideways motion never pushes into another vehicle.
    void SideRoom(Veh a)
    {
        a.roomL = a.roomR = float.MaxValue;
        if (a.car && Mathf.Abs(a.latT - a.lat) < 0.02f && Mathf.Abs(a.latV) < 0.01f) return;     // a car in its lane centre
        float win = 0.5f * (a.len + MaxLen) + 0.3f;
        RoomIn(a, byLane[a.lane], 1f, 0f, win);
        if (!a.car && NoCutIn && (Mathf.Abs(a.latT - a.lat) > 0.02f || Mathf.Abs(a.latV) > 0.01f)) CarRoom(a);
        if (openRoad && !net.lanes[a.lane].link)
            foreach (var ad in adjacent[a.lane]) RoomIn(a, byLane[ad.lane], ad.k, ad.offset, win);
        if (opposite != null && !net.lanes[a.lane].link)
            foreach (var op in opposite[a.lane])
            {
                float lb = net.lanes[op.lane].Length;
                foreach (var o in byLane[op.lane])
                {
                    if (Mathf.Abs((lb - o.s) / op.k - a.s) >= Half(a, o) + 0.3f) continue;
                    float d = op.offset - o.lat - a.lat, gap = SideGap(a, o);
                    if (d >= 0f) a.roomR = Mathf.Min(a.roomR, Mathf.Max(0f, d - gap));
                    else a.roomL = Mathf.Min(a.roomL, Mathf.Max(0f, -d - gap));
                }
            }
    }

    void RoomIn(Veh a, List<Veh> l, float k, float offset, float win)
    {
        for (int i = FirstAfter(l, (a.s - win) * k); i < l.Count; i++)
        {
            var o = l[i];
            float ds = o.s / k - a.s;
            if (ds > win) break;
            if (o == a || Mathf.Abs(ds) >= Half(a, o) + 0.3f) continue;
            float d = o.lat + offset - a.lat, gap = SideGap(a, o) + CarSwerveGap(a);
            if (d >= 0f) a.roomR = Mathf.Min(a.roomR, Mathf.Max(0f, d - gap));
            else a.roomL = Mathf.Min(a.roomL, Mathf.Max(0f, -d - gap));
        }
    }

    // ------------------------------------------------------------------ no cutting in front of a rolling car (carCutInRule, off)
    // A bike moving sideways into the column of a car that rolls up behind it would make the car brake hard; the car then
    // keeps the larger gap it wants, the next bike fills that one too and the car never gets anywhere. A bike only moves in
    // front of a car when the car would not have to brake harder than CutInBrake (bold riders accept up to CutInBold x more);
    // in front of a standing car it may (bikes fill every gap at a red light).
    bool NoCutIn => (carCutInRule || (gameOn && gapRuleOn)) && (experimentOff & 8192) == 0;   // Plan GAME: gap acceptance
    const float CutInBrake = 1f;      // m/s2 the car may have to brake for a calm rider
    const float CutInBold = 2.5f;     // the boldest rider accepts this times more
    const float CutInLook = 40f;      // m behind the bike: a car further back has time for anything
    const float CutInRolling = 0.5f;  // m/s: a car slower than this is standing
    const float CutInAhead = 1f;      // s: about how long a bike takes to get across into a column

    /// Would the car `c`, `gap` m behind the bike `b` in the same column, have to brake harder than the bike allows?
    bool CutsIn(Veh b, Veh c, float gap)
    {
        if (c.v < CutInRolling) return false;
        if (gameOn && gapRuleOn) return GameCutVeto(b, c, gap);     // Plan GAME: TTC as the rider perceives it (tau + illusion)
        var p = P(c);
        float star = p.minGap + Mathf.Max(0f, c.v * p.headway + c.v * (c.v - b.v) / (2f * Mathf.Sqrt(p.accel * p.brake)));
        float r = star / Mathf.Max(gap, 0.1f);
        return p.accel * (r * r - 1f) > CutInBrake * Mathf.Lerp(1f, CutInBold, Bold(b));
    }

    /// SideRoom: the cars rolling up behind the bike limit its room sideways to the edge of their columns.
    void CarRoom(Veh a) => CarsBehind(a, a.lat, true);

    /// Would the bike, moving sideways to `lat` (m from its lane centre), get into or across the column of a rolling car
    /// behind it that must then brake harder than the bike allows?
    bool CutInAt(Veh a, float lat) => NoCutIn && !a.car && carsByLane != null && CarsBehind(a, lat, false);

    /// The cars behind bike `a`: on its lane, on the lanes beside (open road) and, near the start of its lane, on the lanes
    /// (and a junction link + the lane before it) coming into it. room = limit a.roomL / roomR; otherwise true as soon as
    /// one is in the way of moving to `lat`.
    bool CarsBehind(Veh a, float lat, bool room)
    {
        bool hit = CarScan(a, lat, room, carsByLane[a.lane], 1f, 0f, 0f, -1);
        if (hit && !room) return true;
        if (openRoad && !net.lanes[a.lane].link)
            foreach (var ad in adjacent[a.lane])
            {
                hit |= CarScan(a, lat, room, carsByLane[ad.lane], ad.k, ad.offset, 0f, -1);
                if (hit && !room) return true;
            }
        if (prevLanes == null || a.s >= CutInLook + CarLen) return hit;
        foreach (int pl in prevLanes[a.lane])
        {
            float len = net.lanes[pl].Length;
            hit |= CarScan(a, lat, room, carsByLane[pl], 1f, 0f, -len, a.lane);
            if (hit && !room) return true;
            if (!net.lanes[pl].link || a.s + len >= CutInLook + CarLen) continue;
            foreach (int pp in prevLanes[pl])
            {
                hit |= CarScan(a, lat, room, carsByLane[pp], 1f, 0f, -len - net.lanes[pp].Length, pl);
                if (hit && !room) return true;
            }
        }
        return hit;
    }

    /// One lane list of cars, seen in the bike's frame (s / k + shift, lat + offset); via >= 0: only cars going onto that lane.
    bool CarScan(Veh a, float lat, bool room, List<Veh> cars, float k, float offset, float shift, int via)
    {
        bool hit = false;
        float lo = Mathf.Min(a.lat, lat), hi = Mathf.Max(a.lat, lat);
        for (int i = cars.Count - 1; i >= 0; i--)
        {
            var o = cars[i];
            float ds = a.s - (o.s / k + shift), half = Half(a, o);   // > 0: the car is behind
            if (ds < half + 0.3f) continue;                          // beside or ahead: RoomIn
            if (ds - half > CutInLook) break;
            if (via >= 0 && o.next != via) continue;
            float c = o.lat + offset, gap = SideGap(a, o), d = c - a.lat;
            if (Mathf.Abs(d) < gap) continue;                        // already in front of it: following is the car's business
            if (!room && (c + gap <= lo || c - gap >= hi)) continue;  // not in the way to `lat`
            // judged where the car will be once the bike is across (it closes in meanwhile)
            if (!CutsIn(a, o, ds - half - Mathf.Max(0f, o.v - a.v) * CutInAhead)) continue;
            if (!room) return true;
            // a bike already swerving towards the column needs room to straighten up: stop that much earlier
            float stop = a.latV * d > 0f ? a.latV * a.latV / (2f * Mathf.Max(0.1f, P(a).lateralAccel)) + Mathf.Abs(a.latV) * SwerveTau : 0f;
            if (d >= 0f) a.roomR = Mathf.Min(a.roomR, Mathf.Max(0f, d - gap - stop));
            else a.roomL = Mathf.Min(a.roomL, Mathf.Max(0f, -d - gap - stop));
            hit = true;
        }
        return hit;
    }

    /// Can a vehicle with a route take over the lane `lane` beside its own (its route goes on from there)?
    bool CanTake(Veh a, int lane)
    {
        if (a.car && net.lanes[lane].width < TrafficRouter.CarMinWidth) return false;
        if (a.route == null) return true;
        if (a.pos + 1 >= a.route.Length) return false;
        return RejoinFits(a, lane) != null || NewWayFrom(a, lane, false) != null;
    }

    /// Rejoin, for a car only along lanes wide enough for it.
    LanePath RejoinFits(Veh a, int from)
    {
        var p = Rejoin(a, from);
        return p != null && a.car && !CarFits(p.route) ? null : p;
    }

    /// Open road: what a sideways place `c` (m from the lane centre) costs, in m of clear road, for a vehicle that would have
    /// to leave it again before the junction (inside a lane beside that its route cannot take over): nothing far from the
    /// end, OutsideCost where the road narrows. Lanes beside are checked once per look (takeable).
    float OutsideCost(Veh a, float c)
    {
        var ln = net.lanes[a.lane];
        if (!openRoad || ln.link || a.queue || Mathf.Abs(c) <= 0.5f * ln.width) return 0f;   // filling: goes on from where it is
        float near = Mathf.Clamp01(1f - (ln.Length - a.s - TaperEnd - TaperLen) / OutsideLook);
        if (near <= 0f) return 0f;
        var adj = adjacent[a.lane];
        for (int j = 0; j < adj.Length; j++)
            if (Mathf.Abs(c - adj[j].offset) <= 0.5f * net.lanes[adj[j].lane].width + 0.05f)
                return takeable[j] ? 0f : OutsideCostMax * near;
        return OutsideCostMax * near;
    }

    bool Outside(Veh a) => !net.lanes[a.lane].link && Mathf.Abs(a.lat) > 0.5f * net.lanes[a.lane].width;
    public int MergeWaiting { get { int n = 0; foreach (var a in vehs) if (a.active && a.merging && a.v < 0.5f) n++; return n; } }

    /// Sideways room of a vehicle where it is now, m from its lane centre: the whole road of its direction, narrowing to its
    /// own lane from TaperEnd + TaperLen to TaperEnd m before the end (it reaches the junction in the lane of its turn).
    void LatRange(Veh a, out float lo, out float hi)
    {
        LatRangeBike(a, out lo, out hi);
        if (!a.car || !CarSeekOn) return;
        // a car keeps its whole body on the road: CarMargin from the edges instead of the bike's Margin (a lane too narrow
        // for that = its centre)
        float extra = CarMargin - Margin;
        lo += extra; hi -= extra;
        if (lo > hi) lo = hi = Mathf.Clamp(0f, hi, lo);
    }

    void LatRangeBike(Veh a, out float lo, out float hi)
    {
        float own = LatMax(a.lane);
        lo = -own; hi = own;
        var ln = net.lanes[a.lane];
        if (!openRoad || ln.link || corrLo == null) return;
        if (a.queue)                               // filling up to the stop line: no narrowing, the near part of the oncoming lane
        {
            lo = Mathf.Min(corrLo[a.lane], OncomingOn && opposite[a.lane].Length > 0 ? oppLo[a.lane] : corrLo[a.lane]);
            hi = corrHi[a.lane];
            return;
        }
        float f =Mathf.Clamp01((ln.Length - a.s - TaperEnd) / TaperLen);
        lo = Mathf.Lerp(-own, corrLo[a.lane], f);
        hi = Mathf.Lerp(own, corrHi[a.lane], f);
    }

    // ------------------------------------------------------------------ cars pick their place too
    // Without it a car only ever followed the column straight ahead of it while every bike around looked for gaps: behind a
    // slow bike at the lane edge it crawled although the rest of the road was clear. A car looks about once a second while it
    // rolls, far from the junction, uses the same reckoning as a bike (clear road ahead, cost of moving sideways) with a larger
    // threshold, never moves when someone is beside it, keeps its body CarMargin m inside the road and returns to its lane
    // centre on a clear road; a place in the lane beside is taken over (TryAdopt) only when its route can go on from there.
    bool CarSeekOn => (experimentOff & 16384) == 0;

    /// A place a car may aim for (after SeekPlace filled `takeable`): its whole body inside its own lane, or inside a lane
    /// beside that its route can go on from (it takes that lane over on the way). Never astride two lanes.
    bool CarPlaceOk(Veh a, float c)
    {
        if (Mathf.Abs(c) <= Mathf.Max(0f, 0.5f * net.lanes[a.lane].width - CarMargin) + 0.01f) return true;
        var adj = adjacent[a.lane];
        for (int j = 0; j < adj.Length && j < takeable.Count; j++)
            if (takeable[j] && Mathf.Abs(c - adj[j].offset) <= Mathf.Max(0f, 0.5f * net.lanes[adj[j].lane].width - CarMargin) + 0.01f) return true;
        return false;
    }
    const int CarSeekEvery = 20;        // steps between two looks of a car
    const float CarMargin = 1.0f;       // m: half a car's width + a little, kept from the edge of the road
    const float CarHysteresis = 3f;     // the bike's thresholds x this: a car does not weave
    /// Extra side gap of a car moving sideways: its long body turned off the lane sweeps its corners out (8 deg x 2.3 m
    /// = 0.3 m) and it settles slower than a bike.
    float CarSwerveGap(Veh a) => a.car && CarSeekOn ? 0.35f : 0f;

    /// `seen` = the vehicles of the own lane and of the lanes beside it between a.s + from and a.s + to (in this lane's
    /// frame), sorted by position.
    void Gather(Veh a, float from, float to)
    {
        seen.Clear();
        var own = byLane[a.lane];
        for (int i = FirstAfter(own, a.s + from); i < own.Count && own[i].s <= a.s + to; i++)
            if (own[i] != a) seen.Add(new Seen { o = own[i], s = own[i].s, lat = own[i].lat, v = own[i].v });
        if (openRoad && !net.lanes[a.lane].link)
            foreach (var ad in adjacent[a.lane])
            {
                var l = byLane[ad.lane];
                for (int i = FirstAfter(l, (a.s + from) * ad.k); i < l.Count && l[i].s <= (a.s + to) * ad.k; i++)
                    seen.Add(new Seen { o = l[i], s = l[i].s / ad.k, lat = l[i].lat + ad.offset, v = l[i].v });
            }
        if (opposite != null && !net.lanes[a.lane].link)
            foreach (var op in opposite[a.lane])
            {
                float lb = net.lanes[op.lane].Length;
                foreach (var o in byLane[op.lane])
                {
                    float os = (lb - o.s) / op.k;
                    if (os >= a.s + from && os <= a.s + to) seen.Add(new Seen { o = o, s = os, lat = op.offset - o.lat, v = -o.v });
                }
            }
        if (seen.Count > 1) seen.Sort(SeenByPosition);
    }

    /// Metres of road the vehicle could cover soon at sideways position `lat` (after Gather): the clear road up to the first
    /// rider there, plus how far that one moves away in ReachTime s; SeekLook = open.
    float ReachAhead(Veh a, float lat) => ReachAhead(a, lat, out _);

    /// Same; a bike counts the road past a slow / standing car in that column when it can ride by the car on one side:
    /// `via` = that side (NaN = straight there), the detour costs PassCost.
    float ReachAhead(Veh a, float lat, out float via)
    {
        via = float.NaN;
        float detour = 0f;
        foreach (var x in seen)
        {
            if (x.s <= a.s) continue;
            float gap = x.s - a.s - Half(a, x.o);
            if (gap >= SeekLook) break;
            if (Mathf.Abs(x.lat - lat) >= SideGap(a, x.o)) continue;
            if (float.IsNaN(via) && PassOn && !a.car && x.o.car && x.o.v < QueueSpeed)
            {
                via = PassBy(a, x);
                if (!float.IsNaN(via)) { detour = PassCost; continue; }
            }
            return Mathf.Min(SeekLook, Mathf.Max(0f, Mathf.Max(0f, gap) + x.v * ReachTime)) - detour;
        }
        return SeekLook - detour;
    }

    /// A sideways place beside the car `c` (after Gather, inside seekLo..seekHi) where the bike can ride up past its front:
    /// nobody in that column from the bike to a bike length past the car, nobody in the way of getting there. NaN = none.
    float PassBy(Veh a, Seen c)
    {
        float best = float.NaN;
        for (int side = -1; side <= 1; side += 2)
        {
            float p = c.lat + side * (SideGap(a, c.o) + (NoDeadBand ? SeekMargin : 0.02f));
            if (p < seekLo - 0.001f || p > seekHi + 0.001f) continue;
            if (!float.IsNaN(best) && Mathf.Abs(p - a.lat) >= Mathf.Abs(best - a.lat)) continue;
            float end = c.s + 0.5f * c.o.len + a.len;
            bool clear = true;
            foreach (var y in seen)
            {
                if (y.o == c.o || y.s + Half(a, y.o) <= a.s) continue;
                if (y.s - Half(a, y.o) >= end) break;
                if (Mathf.Abs(y.lat - p) < SideGap(a, y.o)) { clear = false; break; }
            }
            if (clear && !SomeoneBeside(a, p)) best = p;
        }
        return best;
    }

    /// Is someone beside the vehicle in the way of moving sideways to `lat`? (after Gather)
    bool SomeoneBeside(Veh a, float lat)
    {
        float lo = Mathf.Min(a.lat, lat), hi = Mathf.Max(a.lat, lat);
        foreach (var x in seen)
        {
            if (Mathf.Abs(x.s - a.s) >= Half(a, x.o) + 0.4f) continue;
            float gap = SideGap(a, x.o) + CarSwerveGap(a);
            if (x.lat > lo - gap && x.lat < hi + gap) return true;
        }
        return false;
    }

    readonly List<float> aheadLats = new List<float>();

    /// Can the vehicle not even start towards `lat`? Someone right beside it on that side (the sideways motion stops at
    /// whoever is beside, SideRoom, so a place further over is fine: it gets there as the neighbours move on).
    bool NoWay(Veh a, float lat) => BesideOn ? (lat > a.lat ? a.roomR : a.roomL) < 0.1f && Mathf.Abs(lat - a.lat) > 0.02f : SomeoneBeside(a, lat);

    void SeekPlace(Veh a)
    {
        if (time < a.sideHeld || net.lanes[a.lane].link) return;
        var ln = net.lanes[a.lane];
        if (a.car) { if (a.v < 0.5f || ln.Length - a.s < TaperEnd + TaperLen + 10f) return; }   // a car steers early, while it rolls
        else if (a.v < 0.3f && Bold(a) < 0.3f && !Outside(a) && !a.queue) return;   // a calm rider standing in a queue just waits
        LatRange(a, out float lo, out float hi);                           // (but everyone fills up to the stop line)
        if (hi - lo < 0.2f) return;
        seekLo = lo; seekHi = hi;
        Gather(a, -(MaxLen + 0.5f), SeekLook + MaxLen);
        takeable.Clear();
        if (openRoad && !net.lanes[a.lane].link)
            foreach (var ad in adjacent[a.lane]) takeable.Add(CanTake(a, ad.lane));
        float bold = Bold(a), own = LatMax(a.lane);
        float cost = SeekCost * (1.5f - bold), hysteresis = SeekHysteresis * (1.5f - bold);
        if (a.car) { cost *= CarHysteresis; hysteresis *= CarHysteresis; }
        float here = ReachAhead(a, a.lat, out float hereVia), hereCost = OutsideCost(a, a.lat);
        if (here >= SeekLook && hereCost <= 0f)
        {
            if ((experimentOff & 4) != 0) { TryAdopt(a); return; }
            // open road ahead, rolling, far from the junction: drift to the own place in the lane (slow riders keep right,
            // fast ones left; a car its lane centre); near the junction the place is kept (drifting there crosses the paths of the others)
            float home = a.car ? 0f : Mathf.Lerp(own, -own, a.roll) * HomeShare;
            if (a.v > 3f && ln.Length - a.s > TaperEnd + TaperLen && Mathf.Abs(a.latT - home) > 0.3f && ReachAhead(a, home) >= SeekLook && !SomeoneBeside(a, home) && !CutInAt(a, home)) a.latT = home;
        }
        else
        {
            seekPlaces.Clear();
            seekPlaces.Add(lo);
            seekPlaces.Add(hi);
            if (a.car)
            {
                seekPlaces.Add(0f);                                          // its lane centre and the centres beside
                foreach (var ad in adjacent[a.lane]) seekPlaces.Add(ad.offset);
            }
            else seekPlaces.Add(Mathf.Clamp(a.lat, -own, own));              // straight back into the own lane
            aheadLats.Clear();
            foreach (var x in seen)                                          // the columns beside the nearest ones ahead
            {
                if (x.s <= a.s) continue;
                if (x.s - a.s - Half(a, x.o) >= SeekLook || aheadLats.Count >= 8) break;
                float gap = SideGap(a, x.o) + (NoDeadBand ? SeekMargin : 0.02f);   // clear of the column, not on its edge
                seekPlaces.Add(x.lat - gap);
                seekPlaces.Add(x.lat + gap);
                if (PassOn && x.o.car && x.o.v < QueueSpeed) seekPlaces.Add(x.lat);   // the room in front of a slow car
                aheadLats.Add(x.lat);
            }
            aheadLats.Sort();                                                // the middles of the gaps between them
            if ((experimentOff & 8) == 0) for (int i = 1; i < aheadLats.Count; i++) seekPlaces.Add(0.5f * (aheadLats[i - 1] + aheadLats[i]));
            // a place behind a slow car is reached by riding past it on one side first (via), then cutting in
            float best = here - hereCost + hysteresis, pick = float.NaN, pickVia = float.NaN;
            foreach (float c in seekPlaces)
            {
                if (c < lo - 0.001f || c > hi + 0.001f) continue;
                if (a.car && !CarPlaceOk(a, c)) continue;
                float reach = ReachAhead(a, c, out float via);
                float move = float.IsNaN(via) ? Mathf.Abs(c - a.lat) : Mathf.Abs(via - a.lat) + Mathf.Abs(c - via);
                float value = reach - cost * move - OutsideCost(a, c);
                float to = float.IsNaN(via) ? c : via;
                if (value > best && !(a.car ? SomeoneBeside(a, to) : NoWay(a, to)) && !CutInAt(a, to)) { best = value; pick = c; pickVia = via; }
            }
            if (!float.IsNaN(pick)) a.latT = float.IsNaN(pickVia) ? pick : pickVia;
            else if (!float.IsNaN(hereVia) && !CutInAt(a, hereVia)) a.latT = hereVia;   // its own column goes on past a slow car
        }
        TryAdopt(a);
    }

    // ------------------------------------------------------------------ the lanes beside (Plan GATE S2, CHAOS step 3)
    /// For every lane the parallel lanes of the same road piece and direction, and the sideways room of that whole road.
    void BuildAdjacent()
    {
        rejoined.Clear();
        int n = net.lanes.Count;
        adjacent = new Adjacent[n][];
        opposite = new Adjacent[n][];
        corrLo = new float[n];
        corrHi = new float[n];
        oppLo = new float[n];
        var oppWidth = new float[n];
        var nearestOpp = new Adjacent[n];
        for (int i = 0; i < n; i++)
        {
            var a = net.lanes[i];
            float own = LatMax(i);
            corrLo[i] = -own;
            corrHi[i] = own;
            var list = new List<Adjacent>();
            Adjacent opp = null;
            if (!a.link && !string.IsNullOrEmpty(a.road))
                for (int j = 0; j < n; j++)
                {
                    var b = net.lanes[j];
                    if (j == i || b.link || b.road != a.road || Mathf.Abs(a.Length - b.Length) > 0.2f * a.Length + 2f) continue;
                    var dir = net.Dir(i, a.Length * 0.5f);
                    float dot = Vector3.Dot(dir, net.Dir(j, b.Length * 0.5f));
                    if (dot > -0.9f && dot < 0.9f) continue;
                    var d = net.Pos(j, b.Length * 0.5f) - net.Pos(i, a.Length * 0.5f);
                    float side = Vector3.Dot(d, TrafficNet.Right(dir)), along = Vector3.Dot(d, dir);
                    if (Mathf.Abs(along) > 3f || Mathf.Abs(side) < 0.5f * a.width || Mathf.Abs(side) > CorridorMax) continue;
                    if (dot < 0f)
                    {
                        // the nearest oncoming lane on the left (traffic keeps right)
                        if (side < 0f && (opp == null || side > opp.offset)) { opp = new Adjacent { lane = j, offset = side, k = b.Length / Mathf.Max(a.Length, 0.01f) }; oppWidth[i] = b.width; }
                        continue;
                    }
                    list.Add(new Adjacent { lane = j, offset = side, k = b.Length / Mathf.Max(a.Length, 0.01f) });
                    corrLo[i] = Mathf.Min(corrLo[i], side - 0.5f * b.width + Margin);
                    corrHi[i] = Mathf.Max(corrHi[i], side + 0.5f * b.width - Margin);
                }
            adjacent[i] = list.ToArray();
            nearestOpp[i] = opp;
            // a filling bike may go into the oncoming lane up to OncomingKeep m before its far side
            oppLo[i] = opp != null ? Mathf.Min(corrLo[i], opp.offset - 0.5f * oppWidth[i] + Margin + OncomingKeep) : corrLo[i];
        }
        // both ways: whoever may come into a lane from the other direction is seen by its riders (the offset is the same
        // number in both frames: both the way across and the right-hand side turn round)
        var opps = new List<Adjacent>[n];
        for (int i = 0; i < n; i++) opps[i] = new List<Adjacent>();
        for (int i = 0; i < n; i++)
        {
            var o = nearestOpp[i];
            if (o == null) continue;
            if (!opps[i].Exists(x => x.lane == o.lane)) opps[i].Add(o);
            if (!opps[o.lane].Exists(x => x.lane == i)) opps[o.lane].Add(new Adjacent { lane = i, offset = o.offset, k = 1f / Mathf.Max(o.k, 0.01f) });
        }
        for (int i = 0; i < n; i++) opposite[i] = OncomingOn ? opps[i].ToArray() : new Adjacent[0];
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

    /// Open road: a bike riding inside the lane beside its own (nearer that lane's centre) takes it over when its route can go
    /// on from there (Rejoin: back to the route or to the same end, not much longer; not while a route split is still
    /// ahead); without a route (random traffic) it picks its next turn from the new lane. Otherwise the taper brings it back
    /// before the junction. Same place on the road, only the book-keeping changes.
    void TryAdopt(Veh a)
    {
        if (!openRoad || a.hold >= 0 || a.hold2 >= 0) return;
        var ln = net.lanes[a.lane];
        if (ln.link || ln.Length - a.s < TaperEnd) return;
        Adjacent take = null;
        foreach (var ad in adjacent[a.lane])
            if (Mathf.Abs(a.lat - ad.offset) < Mathf.Min(0.5f * net.lanes[ad.lane].width, Mathf.Abs(a.lat))) { take = ad; break; }
        if (take == null) return;
        if (a.car && net.lanes[take.lane].width < TrafficRouter.CarMinWidth) return;
        bool outside = Outside(a);                       // it has to get somewhere anyway: no cool-down, no limit
        if (!outside && (time - a.lastLane < LaneCool || (a.route != null && a.laneChanges >= LaneMax))) return;
        LanePath path = null;
        if (a.route != null)
        {
            if (!CanTake(a, take.lane)) return;
            path = RejoinFits(a, take.lane) ?? NewWayFrom(a, take.lane, true);
        }
        var from = byLane[a.lane];
        from.RemoveAt(a.laneIdx);
        for (int i = a.laneIdx; i < from.Count; i++) from[i].laneIdx = i;
        a.s *= take.k;
        a.lat -= take.offset;
        a.latT -= take.offset;
        a.latPrev -= take.offset;
        a.lane = take.lane;
        a.prev = -1;
        a.sigSeen = a.sigGo = -1;
        a.next2 = -1;
        if (path != null)
        {
            a.route = path.route;
            a.next = a.pos + 1 < path.route.Length ? path.route[a.pos + 1] : -1;
            if (path.endFree) a.endS = -1f;
            else if (path.fresh) a.endS = a.live.endS;
            a.lookLane = -1;
        }
        else a.next = Choose(a.lane, P(a));
        a.lastLane = time;
        a.laneChanges++;
        stats.laneChanges++;
        var to = byLane[a.lane];
        int at = FirstAfter(to, a.s);
        to.Insert(at, a);
        for (int i = at; i < to.Count; i++) to[i].laneIdx = i;
    }

    // ------------------------------------------------------------------ spreading out (Plan SPREAD)
    // Every lane costs seconds: how fast it moves now and how many riders are on it or about to come onto it. Per end of a
    // trip a field "seconds to the end" (Dijkstra backwards over the lanes, kept for one sample). Near the end of each lane a
    // person compares the rest of their way with the best other turn; when it saves enough (a bold rider asks less, a stubborn
    // one more) the rest of the way is replaced by the best one. A new way counts at once on the lanes it goes to, so the
    // next riders see the detour filling up and the whole column does not turn together.
    bool SpreadOn => (experimentOff & 2048) == 0;
    bool Rerouting => SpreadOn && rosterOn && roster != null && roster.rerouteOn;

    const float TurnCost = 3f, TurnCostDeg = 35f;   // s per turn sharper than this (as TrafficRouter)
    const float RowHeadway = 1f;        // s: a row of riders across a lane goes past a point in about this time
    const float RowWidth = 1f;          // m of lane width per rider of a row
    const float CrowdScale = 10f;       // s of waiting that halve the weight of a turn for random traffic
    const float LookAgain = 4f;         // s between two looks while still before the junction (standing in a queue)
    const float AdoptSlack = 1.3f, AdoptSlackSec = 15f;   // a lane beside may lead a way this much slower than staying
    const float BoldAsk = 0.6f, StubbornAsk = 1.8f;      // thresholds x this for the boldest / the calmest rider
    float[] laneCost;                   // s to drive the whole lane now (turn included)
    float[] crowd;                      // s of waiting from the riders on the lane and about to come onto it
    float[] coming, claimed;            // riders whose next lanes these are (at the sample) / new ways taken since
    int[][] prevLanes;
    int sampleId;
    class Field { public float[] g; public int[] succ; public int stamp = -1; }   // g: s from the start of a lane to the end of the trip
    readonly Dictionary<long, Field> fields = new Dictionary<long, Field>();
    readonly List<KeyValuePair<float, int>> heap = new List<KeyValuePair<float, int>>();
    static readonly LanePath CanGo = new LanePath();

    void InitSpread()
    {
        int n = net.lanes.Count;
        laneV = new float[n];
        laneCost = new float[n];
        crowd = new float[n];
        coming = new float[n];
        claimed = new float[n];
        var pl = new List<int>[n];
        for (int i = 0; i < n; i++) pl[i] = new List<int>();
        for (int i = 0; i < n; i++) foreach (int nx in net.lanes[i].next) pl[nx].Add(i);
        prevLanes = new int[n][];
        for (int i = 0; i < n; i++)
        {
            prevLanes[i] = pl[i].ToArray();
            laneV[i] = FreeSpeed(i);
            laneCost[i] = FreeCost(i);
        }
        fields.Clear();
        sampleId = 0;
        sampleLeft = SampleEvery;
    }

    /// Nobody may enter this lane while it is closed: what is ahead of it queues up (road works, tests).
    public void CloseLane(int lane, bool isClosed) { if (isClosed) closed.Add(lane); else closed.Remove(lane); }

    /// What a bike of average speed does on this lane when the road is empty, m/s.
    public float FreeSpeed(int lane)
    {
        var p = motoProfile;
        return Mathf.Max(JamFloor, Mathf.Min(net.lanes[lane].speed * p.limitFactor, p.MaxSpeed) * 0.5f * (p.factorMin + p.factorMax));
    }

    float TurnPen(int lane) => net.lanes[lane].link && Mathf.Abs(net.lanes[lane].turn) > TurnCostDeg ? TurnCost : 0f;
    float FreeCost(int lane) => net.lanes[lane].Length / FreeSpeed(lane) + TurnPen(lane);
    float Rows(int lane) => Mathf.Max(1f, net.lanes[lane].width / RowWidth);
    float Extra(int lane) => lane >= 0 ? claimed[lane] * RowHeadway / Rows(lane) : 0f;

    /// Every SampleEvery s: smoothed lane speeds, who is about to come where, the cost of every lane. Fields go stale.
    void SampleLanes()
    {
        float k = 1f - Mathf.Exp(-SampleEvery / SpeedTau);
        int n = laneV.Length;
        for (int i = 0; i < n; i++)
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
        Array.Clear(coming, 0, n);
        Array.Clear(claimed, 0, n);
        foreach (var a in vehs)
        {
            if (!a.active) continue;
            if (a.route == null) { if (a.next >= 0) coming[a.next] += 1f; continue; }
            if (a.pos + 1 < a.route.Length) coming[a.route[a.pos + 1]] += 1f;
            if (a.pos + 2 < a.route.Length) coming[a.route[a.pos + 2]] += 0.5f;
        }
        for (int i = 0; i < n; i++)
        {
            var l = net.lanes[i];
            crowd[i] = (byLane[i].Count + coming[i]) * RowHeadway / Rows(i);
            laneCost[i] = Mathf.Max(l.Length / Mathf.Max(laneV[i], JamFloor), l.Length / FreeSpeed(i) + crowd[i]) + TurnPen(i);
        }
        sampleId++;
    }

    /// Seconds from the start of lane index `from` of the vehicle's way to its end, now (free = on empty roads).
    float RestCost(Veh a, int from, bool free = false)
    {
        float t = 0f;
        var r = a.route;
        for (int j = from; j < r.Length; j++)
        {
            float c = free ? FreeCost(r[j]) : laneCost[r[j]];
            if (j == r.Length - 1 && a.endS >= 0f) c *= Mathf.Clamp01(a.endS / Mathf.Max(net.lanes[r[j]].Length, 0.01f));
            t += c;
        }
        return t;
    }

    /// The field of the end of the vehicle's trip, computed again once per sample when someone needs it.
    Field FieldFor(Veh a)
    {
        var d = a.live;
        int last = d.lanes[d.lanes.Length - 1];
        bool toNode = d.endS < 0f && d.endLanes != null;
        long key = ((long)last << 2) | (a.car ? 1L : 0L) | (toNode ? 2L : 0L);
        int n = net.lanes.Count;
        if (!fields.TryGetValue(key, out var f)) fields[key] = f = new Field { g = new float[n], succ = new int[n] };
        if (f.stamp == sampleId) return f;
        f.stamp = sampleId;
        for (int i = 0; i < n; i++) { f.g[i] = float.PositiveInfinity; f.succ[i] = -1; }
        heap.Clear();
        float lastCost = laneCost[last] * (d.endS >= 0f ? Mathf.Clamp01(d.endS / Mathf.Max(net.lanes[last].Length, 0.01f)) : 1f);
        f.g[last] = lastCost;
        Push(lastCost, last);
        if (toNode)
            foreach (int e in d.endLanes)
                if (e != last && (!a.car || net.lanes[e].width >= TrafficRouter.CarMinWidth) && laneCost[e] < f.g[e])
                {
                    f.g[e] = laneCost[e];
                    Push(laneCost[e], e);
                }
        while (heap.Count > 0)
        {
            var top = Pop();
            int l = top.Value;
            if (top.Key > f.g[l]) continue;
            foreach (int p in prevLanes[l])
            {
                if (a.car && net.lanes[p].width < TrafficRouter.CarMinWidth) continue;
                if (closed.Count > 0 && closed.Contains(p)) continue;
                float nd = top.Key + laneCost[p];
                if (nd < f.g[p]) { f.g[p] = nd; f.succ[p] = l; Push(nd, p); }
            }
        }
        return f;
    }

    void Push(float d, int v)
    {
        heap.Add(new KeyValuePair<float, int>(d, v));
        for (int i = heap.Count - 1; i > 0;)
        {
            int up = (i - 1) / 2;
            if (heap[up].Key <= heap[i].Key) break;
            (heap[up], heap[i]) = (heap[i], heap[up]);
            i = up;
        }
    }

    KeyValuePair<float, int> Pop()
    {
        var top = heap[0];
        int last = heap.Count - 1;
        heap[0] = heap[last];
        heap.RemoveAt(last);
        for (int i = 0; ;)
        {
            int a = 2 * i + 1, b = a + 1, m = i;
            if (a < last && heap[a].Key < heap[m].Key) m = a;
            if (b < last && heap[b].Key < heap[m].Key) m = b;
            if (m == i) break;
            (heap[m], heap[i]) = (heap[i], heap[m]);
            i = m;
        }
        return top;
    }

    /// The way of the field from lane `from` to the end, after the first `keep` lanes of the vehicle's way.
    int[] Splice(Veh a, int keep, Field f, int from)
    {
        var list = new List<int>(keep + 16);
        for (int k = 0; k < keep; k++) list.Add(a.route[k]);
        for (int x = from, guard = 0; x >= 0 && guard < net.lanes.Count; x = f.succ[x], guard++) list.Add(x);
        return list.ToArray();
    }

    /// The rule of a change: the way being driven must really be jammed and the new one shorter by both thresholds of the
    /// roster; a bold rider asks less, a calm one more, and every person a bit differently (fixed, from their place in the list).
    bool WorthIt(Veh a, float cur, float alt, float free)
    {
        float f = (0.7f + 0.6f * Mathf.Repeat(a.person * 0.618034f, 1f)) * Mathf.Lerp(StubbornAsk, BoldAsk, Bold(a));
        float gain = cur - alt, sec = roster.rerouteMinSec * f;
        return gain >= sec && gain >= cur * 0.01f * roster.rerouteMinPct * f && cur - free >= sec;
    }

    /// Near the end of a lane (looked at again every LookAgain s while still before the junction): another turn whose way to
    /// the end of the trip is clearly faster replaces the rest of the way.
    void ConsiderReroute(Veh a)
    {
        var ln = net.lanes[a.lane];
        if (ln.link || a.live == null || a.pos + 1 >= a.route.Length || ln.next.Length < 2) return;
        if (ln.Length - a.s > Mathf.Max(DecideDist, a.v * a.v / (2f * P(a).brake) + DecideMargin)) return;
        if (a.lookLane == a.lane && time < a.lookNext) return;
        a.lookLane = a.lane;
        a.lookNext = time + LookAgain;
        if (a.hold >= 0 || a.hold2 >= 0 || a.sigGo >= 0) return;          // already going through the junction
        if (people[a.person].src.noReroute) return;
        if (a.switches >= roster.rerouteMaxPerLeg || time - a.lastSwitch < roster.rerouteCooldown) return;
        var f = FieldFor(a);
        float cur = RestCost(a, a.pos + 1), best = cur;
        int pick = -1;
        foreach (int nx in ln.next)
        {
            if (nx == a.next || float.IsInfinity(f.g[nx])) continue;
            if (closed.Count > 0 && closed.Contains(nx)) continue;
            float alt = f.g[nx] + Extra(nx) + Extra(f.succ[nx]);
            if (alt < best) { best = alt; pick = nx; }
        }
        if (pick < 0 || !WorthIt(a, cur, best, RestCost(a, a.pos + 1, true))) return;
        var old = a.route;
        if (a.pos + 1 < old.Length) claimed[old[a.pos + 1]] -= 1f;
        if (a.pos + 2 < old.Length) claimed[old[a.pos + 2]] -= 0.5f;
        a.route = Splice(a, a.pos + 1, f, pick);
        claimed[pick] += 1f;
        if (f.succ[pick] >= 0) claimed[f.succ[pick]] += 0.5f;
        int end = a.route[a.route.Length - 1];
        a.endS = end == a.live.lanes[a.live.lanes.Length - 1] ? a.live.endS : -1f;
        a.next = pick;
        a.next2 = -1;
        a.force = false;
        a.switches++;
        a.lastSwitch = time;
        people[a.person].switches++;
        stats.switches++;
        stats.savedSum += cur - best;
        if (stats.switchLog.Count < 40)
            stats.switchLog.Add($"{ClockText} {people[a.person].src.name}: lane {a.lane} -> {pick} instead of {old[a.pos + 1]}, {cur:F0} s -> {best:F0} s");
    }

    /// Open road: the way to the end of the trip from the lane beside `from`, when its route cannot be rejoined from there;
    /// null if it is much slower than staying (or rerouting is off). build = false only answers whether there is one.
    LanePath NewWayFrom(Veh a, int from, bool build)
    {
        if (!Rerouting || a.live == null || a.route == null || a.person < 0 || people[a.person].src.noReroute) return null;
        var f = FieldFor(a);
        if (float.IsInfinity(f.g[from]) || f.g[from] > RestCost(a, a.pos) * AdoptSlack + AdoptSlackSec) return null;
        if (!build) return CanGo;
        var route = Splice(a, a.pos, f, from);
        int end = route[route.Length - 1];
        bool toLast = end == a.live.lanes[a.live.lanes.Length - 1];
        stats.waysBeside++;
        return new LanePath { route = route, endFree = !toLast || a.live.endS < 0f, fresh = true };
    }

    // ------------------------------------------------------------------ own behaviour of a person (Scene-view card)
    /// Reads the person's own behaviour, speed draw and boldness onto their vehicle (at the start of a trip and after an edit).
    void ApplyPerson(Veh a)
    {
        var src = people[a.person].src;
        a.own = roster.ProfileOf(src);
        a.roll = src.roll;
        a.boldU = src.boldSet ? src.bold : Hash01(a.person * 7919 + seed * 31);   // the same person is always as bold
        if (gameOn)                                                               // ... and always of the same level
        {
            a.level = LevelFromU(Hash01(a.person * 104729 + seed * 17));
            a.gPat = 1f + patienceSpread * (Hash01(a.person * 7477 + seed * 5) * 2f - 1f);
            RollNorm(a, Hash01(a.person * 5381 + seed * 3), Hash01(a.person * 3571 + seed * 11));
            a.gLevelSet = true;
        }
        if (a.car && a.big) GameSize(a);                                          // a roster car is never big
        GameTint(a);
    }

    /// Editor card: the person on vehicle i was edited -> takes effect now. False if the vehicle carries nobody of the roster.
    public bool RefreshPerson(int i)
    {
        if (i < 0 || i >= vehs.Count || !vehs[i].active || vehs[i].person < 0) return false;
        ApplyPerson(vehs[i]);
        return true;
    }

    /// Boldness 0..1 of the rider of vehicle i as the traffic uses it now (drawn or set), -1 if inactive.
    public float BoldnessOf(int i) => i >= 0 && i < vehs.Count && vehs[i].active ? vehs[i].boldU : -1f;

    /// The behaviour a new own profile of a person starts from.
    public TrafficProfile KindProfile(bool car) => car ? carProfile : motoProfile;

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
            if (a.yaw != 0f) fwd = Quaternion.AngleAxis(a.yaw * Mathf.Rad2Deg, Vector3.up) * fwd;   // swerving: nose off the lane
            var tr = a.car ? a.slot.car.transform : a.slot.moto.transform;
            tr.SetPositionAndRotation((f + r) * 0.5f, Quaternion.LookRotation(fwd, Vector3.up));
            if (a.car) a.slot.car.Drive(a.dist, a.steer);
            else a.slot.moto.Drive(a.dist, a.steer, a.lean, a.v);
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
        info.latSpeed = a.latV;
        info.yaw = a.yaw * Mathf.Rad2Deg;
        info.steer = a.steer;
        info.lean = a.lean;
        info.wait = a.wait;
        info.patience = P(a).patience;
        info.pos = net.Pos(a.lane, a.s, a.lat);
        info.fwd = Quaternion.AngleAxis(a.yaw * Mathf.Rad2Deg, Vector3.up) * net.Dir(a.lane, a.s);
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

    /// Tests (Plan CHAOS): send active bike i to sideways place `latFrac` (-1 left edge .. 1 right edge of the room it has now,
    /// the whole road with openRoad);
    /// false if it is not an active bike on a lane (not a junction link) with at least `ahead` m to go on it.
    public bool ForceSide(int i, float latFrac, float ahead = 0f)
    {
        if (i < 0 || i >= vehs.Count) return false;
        var a = vehs[i];
        if (!a.active || a.car || net.lanes[a.lane].link || net.lanes[a.lane].Length - a.s < ahead) return false;
        LatRange(a, out float lo, out float hi);
        latFrac = Mathf.Clamp(latFrac, -1f, 1f);
        a.latT = latFrac >= 0f ? latFrac * hi : -latFrac * lo;
        a.sideHeld = time + 3f;
        return true;
    }

    public int VehicleCount => vehs.Count;

    /// Tools: how much of the lane length (not links) has lanes beside it of the same road and direction (open road).
    public string RoadInfo()
    {
        if (adjacent == null) return "not initialised";
        float all = 0f, wide = 0f;
        int lanes = 0, withSide = 0;
        for (int i = 0; i < net.lanes.Count; i++)
        {
            if (net.lanes[i].link) continue;
            lanes++;
            all += net.lanes[i].Length;
            if (adjacent[i].Length > 0) { withSide++; wide += net.lanes[i].Length; }
        }
        return $"{withSide}/{lanes} lanes have lanes beside them ({wide / Mathf.Max(all, 1f) * 100f:F0} % of the lane length)";
    }

    /// Tools: the pool grown as at Play for a roster bigger than the scene's pool (copies, never saved).
    public void GrowPoolForTools() => GrowPoolForPlay();

    /// Tools (scale bench): at least this many bikes and cars in the pool (copies of the first of each kind, never saved);
    /// returns how many were added.
    public int GrowPool(int bikes, int cars) => GrowKind(false, bikes) + GrowKind(true, cars);

    /// Sideways motion of the bikes since Init (Plan CHAOS).
    /// Criterion "free road but nobody moves", now: standing bikes (< 0.5 m/s) on lanes that have a column within their
    /// sideways range with at least 2.5 m more road (moving there / someone right beside / not moving), bikes inside the
    /// oncoming lane, and why the vehicles blocked at a junction wait.
    public string IdleSummary()
    {
        int standing = 0, better = 0, going = 0, beside = 0, idle = 0, oncoming = 0, blk = 0, linkFull = 0, exitFull = 0, cross = 0;
        foreach (var a in vehs)
        {
            if (!a.active) continue;
            var ln = net.lanes[a.lane];
            if (a.blocked)
            {
                blk++;
                int tgt = a.next >= 0 && net.lanes[a.next].link ? a.next : a.next2;
                if (tgt >= 0)
                {
                    if (!QueueFree(a, byLane[tgt], float.MaxValue)) linkFull++;
                    else if (!ExitHasRoom(a, tgt)) exitFull++;
                    else if (!CanEnter(tgt)) cross++;
                }
            }
            if (a.car || ln.link) continue;
            if (corrLo != null && a.lat < corrLo[a.lane] - 0.3f) oncoming++;
            if (a.v >= 0.5f) continue;
            standing++;
            LatRange(a, out float lo, out float hi);
            if (hi - lo < 0.2f) continue;
            seekLo = lo; seekHi = hi;
            Gather(a, -(MaxLen + 0.5f), SeekLook + MaxLen);
            float here = ReachAhead(a, a.lat), best = here, at = a.lat;
            for (float c = lo; c <= hi + 0.001f; c += 0.2f) { float r = ReachAhead(a, c); if (r > best) { best = r; at = c; } }
            if (best - here < 2.5f) continue;
            better++;
            if (Mathf.Abs(a.latT - a.lat) > 0.15f) going++;
            else if (SomeoneBeside(a, at)) beside++;
            else idle++;
        }
        return $"standing bikes {standing}, with a better column {better} (moving there {going}, someone beside {beside}, not moving {idle}), " +
               $"inside the oncoming lane {oncoming}, blocked at a junction {blk} (link full {linkFull}, exit full {exitFull}, cross traffic {cross})";
    }

    /// Cars against bikes since Init (measure on): trip time against empty roads, share of the time standing and why, cut-ins.
    public string KindSummary()
    {
        double ct = Math.Max(stats.carTime, 1e-3), bt = Math.Max(stats.bikeAll, 1e-3);
        float cx = stats.carFree > 0f ? stats.carTripTime / stats.carFree : 0f, bx = stats.bikeFree > 0f ? stats.bikeTripTime / stats.bikeFree : 0f;
        return $"cars: trips {stats.carTrips}/{stats.carStarted} started, {ct / Math.Max(1, stats.carTrips):F0} car-s on the road per finished trip, " +
               $"avg {(stats.carTrips > 0 ? stats.carTripTime / stats.carTrips : 0f):F0} s on the road = x{cx:F2} of empty roads, " +
               $"standing {stats.carStand / ct * 100:F0} % of the time (blocked at a junction {stats.carBlocked / ct * 100:F0} %, behind a bike {stats.carBehindBike / ct * 100:F0} %), " +
               $"hard cut-ins by bikes {stats.cutIns} ({stats.cutIns / (ct / 60):F2} per car-minute; beyond what the boldest may {stats.cutWorst}; own lane {stats.cutSame} / lane beside {stats.cutBeside} / ahead {stats.cutAhead}), " +
               $"hard brakes for a bike that did not swerve {stats.hardOther}, while the car swerved {stats.hardCarMoved}, contact frames with a car {stats.carContacts} (on a link {stats.carContactsLink}, car outside its lane {stats.carContactsOutside}, car swerving {stats.carContactsSwerve}) | bikes: trips {stats.bikeTrips}/{stats.bikeStarted} started, {bt / Math.Max(1, stats.bikeTrips):F0} bike-s per finished trip, avg {(stats.bikeTrips > 0 ? stats.bikeTripTime / stats.bikeTrips : 0f):F0} s = x{bx:F2}, " +
               $"standing {stats.bikeStand / bt * 100:F0} %";
    }

    /// The cars on the road now: standing ones and what holds them (junction: link full / exit full / cross traffic / red light,
    /// a bike or a car ahead).
    public string CarNow()
    {
        int n = 0, standing = 0, linkFull = 0, exitFull = 0, cross = 0, red = 0, bike = 0, car = 0, other = 0, longWait = 0;
        foreach (var a in vehs)
        {
            if (!a.active || !a.car) continue;
            n++;
            if (a.v >= 0.5f) continue;
            standing++;
            if (a.wait > 60f) longWait++;
            if (a.atRed) { red++; continue; }
            if (a.blocked)
            {
                int tgt = a.next >= 0 && net.lanes[a.next].link ? a.next : a.next2;
                if (tgt >= 0 && !QueueFree(a, byLane[tgt], float.MaxValue)) linkFull++;
                else if (tgt >= 0 && !ExitHasRoom(a, tgt)) exitFull++;
                else cross++;
                continue;
            }
            if (a.leadKind == 1 && a.leadVeh != null) { if (a.leadVeh.car) car++; else bike++; }
            else other++;
        }
        return $"cars {n}, standing {standing} (waiting > 60 s at a junction {longWait}): red {red}, junction link full {linkFull} / exit full {exitFull} / cross {cross}, " +
               $"behind a bike {bike}, behind a car {car}, other {other}";
    }

    public string LateralSummary()
    {
        double T = Math.Max(stats.bikeTime, 1e-3);
        return $"bike time {T:F0} s, sideways {stats.sideMetres:F0} m ({stats.sideMetres / T * 60f:F1} m per bike-minute), " +
               $"heading off the lane > 3 deg {stats.yawedTime / T * 100f:F1} % of the time (max {stats.maxYaw:F0} deg), " +
               $"handlebar > 10 deg {stats.steeredTime / T * 100f:F1} % (max {stats.maxSteer:F0}), lean > 5 deg {stats.leanedTime / T * 100f:F1} % (max {stats.maxLean:F0}), " +
               $"outside the own lane {stats.outsideTime / T * 100f:F1} %, lanes taken over {stats.laneChanges} (open road {(openRoad ? "on" : "off")}), " +
               $"contact frames with someone outside the own lane {stats.contactsOutside}, inside a junction {stats.contactsLink}, waiting to merge now {MergeWaiting}";
    }

    /// Position / heading of every active vehicle (cars too unless bikesOnly), for tools and shots.
    public List<(Vector3 pos, Vector3 fwd)> ActivePositions(bool bikesOnly)
    {
        var list = new List<(Vector3, Vector3)>();
        foreach (var a in vehs)
            if (a.active && !(bikesOnly && a.car)) list.Add((net.Pos(a.lane, a.s, a.lat), net.Dir(a.lane, a.s)));
        return list;
    }

    public int TripCount { get { int n = 0; foreach (var p in people) n += p.legs.Length; return n; } }

    public string ScheduleSummary()
    {
        return $"clock {ClockText}, people {people.Count}, trips {stats.tripsDone}/{TripCount} done ({stats.tripsStarted} started, {due.Count} waiting to start, {pending.Count} still to come), " +
               $"max on the road {stats.maxActive}, off route {stats.offRoute}, delay avg {(stats.tripsStarted > 0 ? stats.delaySum / stats.tripsStarted : 0f):F1} s max {stats.delayMax:F0} s, " +
               $"max waiting {stats.maxWaiting}, routes connected again {stats.reconnected}, roster errors {stats.rosterErrors.Count}, " + Summary() +
               $", avg trip {(stats.tripsDone > 0 ? stats.tripTimeSum / stats.tripsDone : 0f):F1} s, new ways taken {stats.switches} (est. {stats.savedSum:F0} s saved) + {stats.waysBeside} from a lane beside, lane changes {stats.laneChanges}";
    }

    /// Plan SPREAD: how evenly the vehicles are spread over the roads now. Density = vehicles per m2 of a road lane (not junction
    /// links) that has someone on it; cv = std / mean of it (0 = all the same); dense = lanes above DenseLimit; queue = standing
    /// riders (< 1 m/s, less than 6 m apart) from the end of a lane back.
    public string DensitySummary()
    {
        const float DenseLimit = 0.25f;
        int used = 0, dense = 0, longQueues = 0, inDense = 0, onRoads = 0;
        double sum = 0, sum2 = 0;
        float maxQueue = 0f;
        int maxQueueLane = -1;
        for (int i = 0; i < net.lanes.Count; i++)
        {
            var l = net.lanes[i];
            var on = byLane[i];
            if (l.link || on.Count == 0) continue;
            used++;
            onRoads += on.Count;
            float d = on.Count / Mathf.Max(1f, l.Length * l.width);
            sum += d; sum2 += d * d;
            if (d > DenseLimit) { dense++; inDense += on.Count; }
            float tail = l.Length;
            for (int k = on.Count - 1; k >= 0; k--)
            {
                if (on[k].v >= 1f || tail - on[k].s > 6f + on[k].len) break;
                tail = on[k].s;
            }
            float q = l.Length - tail;
            if (q > 50f) longQueues++;
            if (q > maxQueue) { maxQueue = q; maxQueueLane = i; }
        }
        double mean = used > 0 ? sum / used : 0, sd = used > 0 ? Math.Sqrt(Math.Max(0, sum2 / used - mean * mean)) : 0;
        string where = maxQueueLane >= 0 ? $" (lane {maxQueueLane} {net.lanes[maxQueueLane].roadName})" : "";
        return $"road lanes used {used}, density mean {mean:F3}/m2 cv {(mean > 0 ? sd / mean : 0):F2}, dense lanes {dense} holding {inDense}/{onRoads} vehicles, " +
               $"queues > 50 m {longQueues}, longest queue {maxQueue:F0} m{where}, new ways taken {stats.switches} + {stats.waysBeside} from a lane beside";
    }

    public string Summary() =>
        $"active {ActiveCount} ({ActiveCars} cars), spawned {stats.spawned}, left the map {stats.finished}, avg speed {stats.AvgKmh:F1} km/h, " +
        $"min centre distance {stats.minDist:F2} m, frames under 0.8 m {stats.collisionFrames}, forced entries {stats.forced}, " +
        $"max wait {stats.maxWait:F1} s, stuck now {StuckCount(20f)}, flyover entries {stats.flyEnters}, dead ends {stats.deadEnds}, " +
        $"at red now {AtRedCount}, crossed on red {stats.redCrossed}";
}
