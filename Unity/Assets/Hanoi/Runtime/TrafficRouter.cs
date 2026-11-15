using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Connects the points of a route into lanes (Plan GATE R1). Only a helper for whoever edits routes and for a map that was
/// rebuilt: the result is stored in the route, nothing is searched while the traffic runs. Dijkstra on (lane, how many of
/// the inner points were passed), cost = travel time at the lane's speed + a penalty per turn. A node is passed by a
/// junction link of that node, a point along a road by its lane.
/// </summary>
public class TrafficRouteResult
{
    public bool ok;
    public int[] lanes;
    public float startS, endS = -1f;
    public float length, seconds;      // free-flow estimate
    public string error = "";
    public int failedFrom = -1;        // index of the point the broken stretch starts at, -1 = not about one stretch
}

public class TrafficRouter
{
    const float TurnPenalty = 3f, TurnDeg = 35f;
    public const float CarMinWidth = 3f;
    const float SnapDist = 25f;        // m: a point along a road further than this from its lanes is lost (the map changed)

    readonly TrafficNet net;
    readonly Dictionary<string, TrafficNode> nodes = new Dictionary<string, TrafficNode>();
    readonly Dictionary<string, List<int>> roadLanes = new Dictionary<string, List<int>>();
    readonly float[] cost;

    class Stop { public TrafficNode node; public int lane = -1; public float s; public HashSet<int> arrive; }

    public TrafficRouter(TrafficNet net)
    {
        this.net = net;
        foreach (var n in net.nodes) nodes[n.id] = n;
        cost = new float[net.lanes.Count];
        for (int i = 0; i < cost.Length; i++)
        {
            var l = net.lanes[i];
            cost[i] = l.Length / Mathf.Max(l.speed, 0.5f) + (l.link && Mathf.Abs(l.turn) > TurnDeg ? TurnPenalty : 0f);
            if (l.link || string.IsNullOrEmpty(l.road)) continue;
            if (!roadLanes.TryGetValue(l.road, out var list)) roadLanes[l.road] = list = new List<int>();
            list.Add(i);
        }
    }

    public TrafficNode FindNode(string id) => nodes.TryGetValue(id, out var n) ? n : null;

    /// Where a vehicle on route `from` can move over to route `to`: both use the lane and leave it by different lanes
    /// (x = index in `from`, y = index in `to`). Vehicles do not change lane, so a route on a parallel lane is out of reach.
    /// A lane a route uses twice is skipped: which of the two visits is meant cannot be told.
    public static List<Vector2Int> Splits(int[] from, int[] to)
    {
        var res = new List<Vector2Int>();
        if (from == null || to == null) return res;
        var at = new Dictionary<int, int>();
        for (int i = 0; i < to.Length; i++) at[to[i]] = at.ContainsKey(to[i]) ? -1 : i;
        var uses = new Dictionary<int, int>();
        foreach (int l in from) { uses.TryGetValue(l, out int n); uses[l] = n + 1; }
        for (int p = 0; p + 1 < from.Length; p++)
        {
            if (uses[from[p]] > 1 || !at.TryGetValue(from[p], out int q) || q < 0 || q + 1 >= to.Length) continue;
            if (from[p + 1] != to[q + 1]) res.Add(new Vector2Int(p, q));
        }
        return res;
    }

    Stop Resolve(RoutePoint p, bool car, out string error)
    {
        error = "";
        if (p.IsNode)
        {
            if (!nodes.TryGetValue(p.node, out var n)) { error = $"nút {p.node} không còn trên bản đồ"; return null; }
            return new Stop { node = n, arrive = new HashSet<int>(n.inLanes) };
        }
        if (!roadLanes.TryGetValue(p.road, out var list)) { error = $"đường {p.road} không có làn xe"; return null; }
        var at = new Vector2(p.x, p.y);
        var dir = new Vector2(p.hx, p.hy);
        int bestLane = -1;
        float bestS = 0f, bestD = SnapDist;
        foreach (int i in list)
        {
            var l = net.lanes[i];
            if (car && l.width < CarMinWidth) continue;
            for (int k = 0; k + 1 < l.pts.Length; k++)
            {
                Vector2 a = new Vector2(l.pts[k].x, l.pts[k].z), b = new Vector2(l.pts[k + 1].x, l.pts[k + 1].z), ab = b - a;
                float len2 = ab.sqrMagnitude;
                if (len2 < 1e-6f || Vector2.Dot(ab, dir) < 0f) continue;   // the other carriageway
                float t = Mathf.Clamp01(Vector2.Dot(at - a, ab) / len2);
                float d = Vector2.Distance(at, a + ab * t);
                if (d >= bestD) continue;
                bestD = d; bestLane = i; bestS = Mathf.Lerp(l.s[k], l.s[k + 1], t);
            }
        }
        if (bestLane < 0) { error = $"không tìm thấy làn đúng chiều trên đường {p.road} gần điểm này"; return null; }
        return new Stop { lane = bestLane, s = bestS };
    }

    bool Hits(Stop st, int lane) => st.node != null ? net.lanes[lane].link && net.lanes[lane].node == st.node.id : lane == st.lane;

    // ------------------------------------------------------------------ search
    readonly List<KeyValuePair<float, int>> heap = new List<KeyValuePair<float, int>>();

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

    /// Lanes from `from` to `to` passing `inner` in order, or null.
    int[] Solve(Stop from, List<Stop> inner, Stop to, bool car)
    {
        int m = inner.Count, n = net.lanes.Count, layers = m + 1;
        var dist = new float[n * layers];
        var back = new int[n * layers];
        for (int i = 0; i < dist.Length; i++) { dist[i] = float.MaxValue; back[i] = -1; }
        heap.Clear();
        void Start(int lane, float s)
        {
            if (car && net.lanes[lane].width < CarMinWidth) return;
            int k = m > 0 && inner[0].node == null && inner[0].lane == lane && inner[0].s >= s ? 1 : 0;
            int v = lane * layers + k;
            if (cost[lane] < dist[v]) { dist[v] = cost[lane]; Push(cost[lane], v); }
        }
        float s0 = from.node != null ? 0f : from.s;
        if (from.node != null) foreach (int l in from.node.outLanes) Start(l, 0f);
        else Start(from.lane, from.s);
        while (heap.Count > 0)
        {
            var top = Pop();
            int v = top.Value, lane = v / layers, k = v % layers;
            if (top.Key > dist[v]) continue;
            bool atEnd = to.node != null ? to.arrive.Contains(lane)
                : lane == to.lane && (back[v] >= 0 || lane != from.lane || to.s > s0);
            if (k == m && atEnd)
            {
                var path = new List<int>();
                for (int x = v; x >= 0; x = back[x]) path.Add(x / layers);
                path.Reverse();
                return path.ToArray();
            }
            foreach (int nx in net.lanes[lane].next)
            {
                if (car && net.lanes[nx].width < CarMinWidth) continue;
                int nk = k < m && Hits(inner[k], nx) ? k + 1 : k;
                int w = nx * layers + nk;
                float d = top.Key + cost[nx];
                if (d < dist[w]) { dist[w] = d; back[w] = v; Push(d, w); }
            }
        }
        return null;
    }

    public TrafficRouteResult Connect(IList<RoutePoint> points, bool car)
    {
        var r = new TrafficRouteResult();
        if (points == null || points.Count < 2) { r.error = "cần ít nhất 2 điểm"; return r; }
        var stops = new List<Stop>();
        for (int i = 0; i < points.Count; i++)
        {
            var st = Resolve(points[i], car, out string err);
            if (st == null) { r.error = $"điểm {i + 1}: {err}"; r.failedFrom = i; return r; }
            stops.Add(st);
        }
        if (stops[0].node != null && stops[0].node.outLanes.Length == 0) { r.error = "điểm 1: không có làn đi ra khỏi nút này"; r.failedFrom = 0; return r; }
        var last = stops[stops.Count - 1];
        if (last.node != null && last.node.inLanes.Length == 0) { r.error = $"điểm {stops.Count}: không có làn đi vào nút này"; r.failedFrom = stops.Count - 1; return r; }
        var inner = stops.GetRange(1, stops.Count - 2);
        for (int i = 0; i < inner.Count; i++)
            if (inner[i].node != null && inner[i].node.kind != "junction" && inner[i].node.kind != "join")
            {
                r.error = $"điểm {i + 2}: xe không đi xuyên qua được đầu đường, hãy kết thúc tuyến ở đây";
                r.failedFrom = i + 1;
                return r;
            }
        var lanes = Solve(stops[0], inner, last, car);
        if (lanes == null)
        {
            var none = new List<Stop>();
            for (int i = 0; i + 1 < stops.Count; i++)
                if (Solve(stops[i], none, stops[i + 1], car) == null)
                {
                    r.error = $"đoạn {i + 1} → {i + 2}: không có đường đi" + (car ? " cho ô tô" : "") + " (đường một chiều hoặc không nối tới)";
                    r.failedFrom = i;
                    return r;
                }
            r.error = "từng đoạn đều đi được nhưng không nối liền nhau theo thứ tự này (xe không quay đầu tại ngã tư)";
            return r;
        }
        r.ok = true;
        r.lanes = lanes;
        r.startS = stops[0].node != null ? 0f : stops[0].s;
        r.endS = last.node != null ? -1f : last.s;
        foreach (int l in lanes) { r.length += net.lanes[l].Length; r.seconds += cost[l]; }
        r.length -= r.startS;
        if (r.endS >= 0f) r.length -= net.lanes[lanes[lanes.Length - 1]].Length - r.endS;
        return r;
    }
}
