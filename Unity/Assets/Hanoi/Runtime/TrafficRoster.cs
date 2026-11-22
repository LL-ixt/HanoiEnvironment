using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Who drives where and when (Plan GATE R1): a library of shared routes and a list of people, one asset per area
/// (Assets/.../Roster.asset). Edited by people, kept when the map is rebuilt. TrafficSystem plays it; an area without a
/// roster keeps random traffic. A route stores the points that were picked (OSM ids + map coordinates, stable when the
/// pipeline runs again) and the lanes they were connected into, so nothing is searched while the traffic runs.
/// </summary>
[Serializable]
public class RoutePoint
{
    public string node = "";       // id of a node of TrafficNet, or empty for a point along a road:
    public string road = "";       // OSM way id
    public float x, y;             // map coordinates of the point (x = Unity x, y = Unity z)
    public float hx, hy;           // direction of travel at the point: which side of a two-way road
    public bool IsNode => !string.IsNullOrEmpty(node);

    public static bool Same(RoutePoint a, RoutePoint b)
    {
        if (a.IsNode || b.IsNode) return a.IsNode && b.IsNode && a.node == b.node;
        return a.road == b.road && Vector2.Distance(new Vector2(a.x, a.y), new Vector2(b.x, b.y)) < 5f;
    }

    public static RoutePoint Node(string id) => new RoutePoint { node = id };
    public static RoutePoint OnRoad(string road, float x, float y, float hx, float hy) =>
        new RoutePoint { road = road, x = x, y = y, hx = hx, hy = hy };
}

[Serializable]
public class RosterRoute
{
    public string id, name;
    public bool forCars;           // connected only over lanes a car fits on
    public List<RoutePoint> points = new List<RoutePoint>();
    public int[] lanes;            // connected lanes (TrafficRouter); valid while netCode == TrafficNet.Signature()
    public float startS, endS = -1f;   // m on the first / last lane; endS < 0 = to the end of the last lane
    public int netCode;

    public bool SameEnds(RosterRoute o) =>
        points.Count >= 2 && o.points.Count >= 2 && RoutePoint.Same(points[0], o.points[0]) && RoutePoint.Same(points[points.Count - 1], o.points[o.points.Count - 1]);
}

[Serializable]
public class RosterLeg
{
    public List<string> routes = new List<string>();   // route ids: only the first one is driven (Plan SPREAD); old alternatives are ignored
    public float dwellMin;                             // minutes parked at the end of this leg before the next one
}

[Serializable]
public class RosterPerson
{
    public string name = "", group = "";               // group: free text, only used to filter
    public bool car;
    [Range(0f, 1f)] public float paint, shirt, helmet, roll;   // draws of the look / the speed factor
    [Range(-1f, 1f)] public float lat;                 // where in the lane this person rides
    public float depart;                               // seconds after midnight
    public List<RosterLeg> legs = new List<RosterLeg>();
    // own behaviour (edited on the Scene-view card of a running vehicle); 0 / false = like everyone of the kind
    public int profile;                                // TrafficRoster.profiles index + 1, 0 = the kind's profile
    public bool boldSet;                               // false = boldness drawn from the place in the list
    [Range(0f, 1f)] public float bold;
    public bool noReroute;                             // never leaves the route for a detour
}

public class TrafficRoster : ScriptableObject
{
    [Tooltip("Clock at the start of the scenario, seconds after midnight; < 0 = the earliest departure.")]
    public float clockStart = -1f;
    public int poolBikes, poolCars;
    [Tooltip("Plan SPREAD: near each junction a person may drop the rest of their route for a faster way to the same end when the road ahead is jammed. Only the first route of a leg is used.")]
    public bool rerouteOn = true;
    [Tooltip("A new way is taken only if it saves at least this many seconds of the time still to go (bold riders ask less, calm ones up to 3x more)...")]
    public float rerouteMinSec = 20f;
    [Tooltip("...and at least this percentage of it.")]
    public float rerouteMinPct = 15f;
    [Tooltip("Seconds that must pass after a change of route before the next one.")]
    public float rerouteCooldown = 30f;
    [Tooltip("Changes of route allowed per leg.")]
    public int rerouteMaxPerLeg = 2;
    public List<RosterRoute> routes = new List<RosterRoute>();
    public List<RosterPerson> people = new List<RosterPerson>();
    [Tooltip("Own behaviours of single people (RosterPerson.profile = index + 1); edited on the Scene-view card while the traffic plays.")]
    public List<TrafficProfile> profiles = new List<TrafficProfile>();

    /// The own behaviour of a person, null = the one of their kind.
    public TrafficProfile ProfileOf(RosterPerson p) => p.profile > 0 && p.profile <= profiles.Count ? profiles[p.profile - 1] : null;

    public float StartClock
    {
        get
        {
            if (clockStart >= 0f) return clockStart;
            float t = float.MaxValue;
            foreach (var p in people) t = Mathf.Min(t, p.depart);
            return t == float.MaxValue ? 0f : t;
        }
    }
}
