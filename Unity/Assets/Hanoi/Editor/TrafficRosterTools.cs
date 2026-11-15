using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

/// <summary>
/// Plan GATE R3: what the route editor does to a TrafficRoster besides drawing: the random generator (test load only, like a
/// SUMO flow: its result is ordinary people that can be edited one by one), the comparison of routes and the estimate of how
/// many vehicles are on the road at once.
/// </summary>
public static class TrafficRosterTools
{
    [Serializable]
    public class GenLeg
    {
        public List<string> routes = new List<string>();
        public float dwellMin = 5f, dwellMax = 9f;     // minutes parked at the end of this leg (not used on the last one)
    }

    [Serializable]
    public class GenParams
    {
        public string group = "Test";
        public int count = 100, seed = 1;
        public float fromClock = 41700f, toClock = 43500f;   // seconds after midnight
        public bool peak = true;
        public float peakClock = 42420f, sigmaMin = 5f;
        [Range(0f, 1f)] public float flatShare = 0.15f, carShare = 0.06f;
        public bool addAlternatives;                         // the other routes with the same two ends become alternatives
        public List<GenLeg> legs = new List<GenLeg> { new GenLeg() };
    }

    // ------------------------------------------------------------------ clock text
    public static string Clock(float seconds)
    {
        int s = Mathf.RoundToInt(seconds);
        return $"{s / 3600 % 24:00}:{s / 60 % 60:00}:{s % 60:00}";
    }

    /// Accepts H:MM, HH:MM or HH:MM:SS.
    public static bool TryClock(string text, out float seconds)
    {
        seconds = 0f;
        var p = (text ?? "").Trim().Split(':');
        if (p.Length < 2 || p.Length > 3) return false;
        int[] v = new int[3];
        for (int i = 0; i < p.Length; i++)
            if (!int.TryParse(p[i], NumberStyles.None, CultureInfo.InvariantCulture, out v[i])) return false;
        if (v[0] > 23 || v[1] > 59 || v[2] > 59) return false;
        seconds = v[0] * 3600 + v[1] * 60 + v[2];
        return true;
    }

    // ------------------------------------------------------------------ comparing routes
    public static bool SamePoint(RoutePoint a, RoutePoint b) => RoutePoint.Same(a, b);

    public static bool SameEnds(RosterRoute a, RosterRoute b) => a.SameEnds(b);

    /// The roads a connected route runs on, in order: two routes that only differ by a parallel lane have the same key.
    public static string RoadKey(RosterRoute r, TrafficNet net)
    {
        if (r.lanes == null) return "";
        var parts = new List<string>();
        foreach (int l in r.lanes)
        {
            if (l < 0 || l >= net.lanes.Count || net.lanes[l].link) continue;
            string road = net.lanes[l].road;
            if (parts.Count == 0 || parts[parts.Count - 1] != road) parts.Add(road);
        }
        return string.Join(">", parts);
    }

    public static bool CarFits(RosterRoute r, TrafficNet net)
    {
        if (r.lanes == null) return r.forCars;
        foreach (int l in r.lanes) if (l >= 0 && l < net.lanes.Count && net.lanes[l].width < TrafficRouter.CarMinWidth) return false;
        return true;
    }

    // ------------------------------------------------------------------ generator
    static float Departure(System.Random rng, GenParams g)
    {
        float span = Mathf.Max(1f, g.toClock - g.fromClock);
        if (!g.peak || rng.NextDouble() < g.flatShare) return g.fromClock + (float)rng.NextDouble() * span;
        for (int tries = 0; tries < 200; tries++)
        {
            double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
            float t = g.peakClock + (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2)) * g.sigmaMin * 60f;
            if (t >= g.fromClock && t < g.toClock) return t;
        }
        return g.fromClock + (float)rng.NextDouble() * span;
    }

    static RosterRoute PickFrom(System.Random rng, List<RosterRoute> list) => list[rng.Next(list.Count)];

    /// Appends the generated people to the roster; returns how many were made (fewer than asked = no route fits, see message).
    public static int Generate(TrafficRoster roster, TrafficNet net, GenParams g, out string message)
    {
        var rng = new System.Random(g.seed);
        var byId = new Dictionary<string, RosterRoute>();
        foreach (var r in roster.routes) byId[r.id] = r;
        var sets = new List<List<RosterRoute>>();
        foreach (var leg in g.legs)
        {
            var set = new List<RosterRoute>();
            foreach (var id in leg.routes) if (byId.TryGetValue(id, out var r) && r.lanes != null) set.Add(r);
            if (set.Count == 0) { message = $"Chặng {sets.Count + 1} chưa chọn tuyến nào đã nối được."; return 0; }
            sets.Add(set);
        }
        int existing = 0;
        foreach (var p in roster.people) if (p.group == g.group) existing++;
        int made = 0, failed = 0;
        for (int i = 0; i < g.count; i++)
        {
            float depart = Departure(rng, g);
            bool car = rng.NextDouble() < g.carShare;
            List<RosterLeg> legs = null;
            for (int attempt = 0; attempt < 40 && legs == null; attempt++)
            {
                legs = BuildLegs(rng, net, g, sets, roster, car);
                if (legs == null && attempt == 20) car = false;     // no route for a car through all the legs: this person takes a bike
            }
            if (legs == null) { failed++; continue; }
            made++;
            roster.people.Add(new RosterPerson
            {
                name = $"{g.group} {existing + made}", group = g.group, car = car, depart = Mathf.Round(depart),
                paint = (float)rng.NextDouble(), shirt = (float)rng.NextDouble(), helmet = (float)rng.NextDouble(), roll = (float)rng.NextDouble(),
                lat = car ? 0f : (float)(rng.NextDouble() * 2.0 - 1.0), legs = legs,
            });
        }
        message = failed == 0 ? $"Đã tạo {made} người trong nhóm \"{g.group}\"."
            : $"Đã tạo {made} người, {failed} người không có tuyến nối tiếp được giữa các chặng (điểm cuối chặng trước phải trùng điểm đầu chặng sau).";
        return made;
    }

    static List<RosterLeg> BuildLegs(System.Random rng, TrafficNet net, GenParams g, List<List<RosterRoute>> sets, TrafficRoster roster, bool car)
    {
        var legs = new List<RosterLeg>();
        RosterRoute first = null, prev = null;
        for (int k = 0; k < sets.Count; k++)
        {
            var options = sets[k].FindAll(r => (!car || CarFits(r, net)) && (prev == null || SamePoint(prev.points[prev.points.Count - 1], r.points[0])));
            if (options.Count == 0) return null;
            if (k > 0 && k == sets.Count - 1)                  // come back to where the day started, when a route does
            {
                var back = options.FindAll(r => SamePoint(r.points[r.points.Count - 1], first.points[0]));
                if (back.Count > 0) options = back;
            }
            var pick = PickFrom(rng, options);
            var leg = new RosterLeg();
            leg.routes.Add(pick.id);
            if (g.addAlternatives)
                foreach (var r in roster.routes)
                    if (r != pick && r.lanes != null && SameEnds(r, pick) && (!car || CarFits(r, net))) leg.routes.Add(r.id);
            if (k < sets.Count - 1) leg.dwellMin = Mathf.Round(Mathf.Lerp(g.legs[k].dwellMin, g.legs[k].dwellMax, (float)rng.NextDouble()) * 10f) / 10f;
            legs.Add(leg);
            first = first ?? pick;
            prev = pick;
        }
        return legs;
    }

    public static int DeleteGroup(TrafficRoster roster, string group) => roster.people.RemoveAll(p => p.group == group);

    // ------------------------------------------------------------------ how many at once
    /// Peak of the vehicles on the road, by kind, from the empty-road times of the stored routes + what lights and other traffic
    /// add (measured: trips take 1.33 x the empty-road time at 400 people). It does not foresee a road network that jams.
    public static void EstimatePeak(TrafficRoster roster, TrafficSystem sys, out int bikes, out int cars)
    {
        const float TrafficMargin = 1.4f, UnknownRoute = 120f;
        var net = sys.net;
        var seconds = new Dictionary<string, float>();
        foreach (var r in roster.routes)
        {
            float s = UnknownRoute;
            if (r.lanes != null)
            {
                s = 0f;
                foreach (int l in r.lanes) if (l >= 0 && l < net.lanes.Count) s += net.lanes[l].Length / sys.FreeSpeed(l);
            }
            seconds[r.id] = s * TrafficMargin;
        }
        var ev = new List<KeyValuePair<float, int>>();     // time, +1 / -1 bike, +2 / -2 car
        foreach (var p in roster.people)
        {
            float t = p.depart;
            int d = p.car ? 2 : 1;
            foreach (var leg in p.legs)
            {
                float dur = leg.routes.Count > 0 && seconds.TryGetValue(leg.routes[0], out var s) ? s : UnknownRoute;
                ev.Add(new KeyValuePair<float, int>(t, d));
                ev.Add(new KeyValuePair<float, int>(t + dur, -d));
                t += dur + leg.dwellMin * 60f;
            }
        }
        ev.Sort((a, b) => a.Key.CompareTo(b.Key));
        int nb = 0, nc = 0;
        bikes = cars = 0;
        foreach (var e in ev)
        {
            if (e.Value == 1) nb++; else if (e.Value == -1) nb--; else if (e.Value == 2) nc++; else nc--;
            bikes = Mathf.Max(bikes, nb);
            cars = Mathf.Max(cars, nc);
        }
    }
}
