using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Plan GATE R2: window "Hanoi/Traffic/Lộ trình người": a 2D map of the open traffic scene on which a route of the roster is
/// drawn point by point. Left click adds a node (junction, end of a road, gate) or a point along a road, dragging moves a
/// point, right click removes it; the route is connected and drawn after every change, a stretch without a road is red
/// with the reason. Changes go straight into the Roster asset, with Undo. The map is drawn offscreen with GL (no clipping
/// trouble in IMGUI, and only when something changed).
/// </summary>
public partial class TrafficPlannerWindow : EditorWindow
{
    const float PanelW = 330f, NodePickPx = 13f, RoadPickPx = 12f, MarkerPickPx = 12f;
    static readonly Color Bg = C(0x1c1d20), RoadCol = C(0x4a4d55), LinkCol = C(0x3a3c43), ArrowCol = C(0x7b7f8a), BlockCol = C(0x5f6a55),
        JunctionCol = C(0xc8ccd4), BorderCol = C(0x2bbd8a), DeadCol = C(0xf0a820), GateCol = C(0xe87ba4), RouteCol = C(0x4a9bf0),
        BrokenCol = C(0xf05a5a), StartCol = C(0x199e70), EndCol = C(0xd95926), MidCol = C(0x3a7bd0), HoverCol = C(0xffe066);

    static Color C(int rgb) => new Color((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f);

    TrafficSystem sys;
    TrafficRouter router;
    TrafficNet routerNet;
    readonly Dictionary<string, string> roadNames = new Dictionary<string, string>();
    [SerializeField] string routeId = "";
    [SerializeField] Vector2 center;
    [SerializeField] float scale = -1f;     // points per metre
    Vector2 panelScroll;
    int selectedPoint = -1;

    RenderTexture rt;
    bool mapDirty = true;
    static Material mat;

    struct Hit { public int kind; public TrafficNode node; public int lane; public Vector2 world, dir; }   // kind: 0 nothing, 1 node, 2 road
    Hit hover;
    int dragMarker = -1;
    bool dragMoved, panning;
    Hit dragHit;
    Vector2 dragPos;

    class DrawnPath { public List<Vector2> pts = new List<Vector2>(); public bool broken; }
    readonly List<DrawnPath> paths = new List<DrawnPath>();
    TrafficRouteResult result;

    TrafficRoster Roster => sys != null ? sys.roster : null;
    RosterRoute Route => Roster != null ? Roster.routes.Find(r => r.id == routeId) : null;

    [MenuItem("Hanoi/Traffic/Lộ trình người", priority = 21)]
    public static TrafficPlannerWindow Open()
    {
        var w = GetWindow<TrafficPlannerWindow>("Lộ trình người");
        w.minSize = new Vector2(760f, 480f);
        return w;
    }

    void OnEnable()
    {
        wantsMouseMove = true;
        Undo.undoRedoPerformed += OnUndo;
    }

    void OnDisable()
    {
        Undo.undoRedoPerformed -= OnUndo;
        if (rt != null) { rt.Release(); DestroyImmediate(rt); rt = null; }
    }

    void OnUndo()
    {
        if (Route == null && Roster != null) routeId = Roster.routes.Count > 0 ? Roster.routes[0].id : "";
        selectedPoint = -1;
        Commit();
    }

    bool FindSystem()
    {
        if (sys == null) { sys = FindAnyObjectByType<TrafficSystem>(); router = null; }
        if (sys == null) return false;
        if (router == null || routerNet != sys.net)
        {
            routerNet = sys.net;
            router = new TrafficRouter(sys.net);
            roadNames.Clear();
            foreach (var l in sys.net.lanes)
                if (!string.IsNullOrEmpty(l.road) && !roadNames.ContainsKey(l.road)) roadNames[l.road] = string.IsNullOrEmpty(l.roadName) ? "(đường không tên)" : l.roadName;
            if (scale <= 0f) Fit();
            Solve();
        }
        return true;
    }

    // ------------------------------------------------------------------ route: connect, store
    public void SelectRoute(string id)
    {
        routeId = id;
        selectedPoint = -1;
        if (FindSystem()) Solve();
        listDirty = true;
        mapDirty = true;
        Repaint();
    }

    List<Vector2> LanePath(int[] lanes, float startS, float endS)
    {
        var path = new List<Vector2>();
        for (int i = 0; i < lanes.Length; i++)
        {
            var l = sys.net.lanes[lanes[i]];
            float a = i == 0 ? startS : 0f, b = i == lanes.Length - 1 && endS >= 0f ? endS : l.Length;
            var p0 = sys.net.Pos(lanes[i], a);
            path.Add(new Vector2(p0.x, p0.z));
            for (int k = 0; k < l.pts.Length; k++)
                if (l.s[k] > a && l.s[k] < b) path.Add(new Vector2(l.pts[k].x, l.pts[k].z));
            var p1 = sys.net.Pos(lanes[i], b);
            path.Add(new Vector2(p1.x, p1.z));
        }
        return path;
    }

    /// The route as it is now: what to draw and what to say about it. Changes nothing in the roster.
    void Solve()
    {
        paths.Clear();
        result = null;
        var r = Route;
        if (r == null || r.points.Count < 2 || router == null) return;
        result = router.Connect(r.points, r.forCars);
        if (result.ok)
        {
            paths.Add(new DrawnPath { pts = LanePath(result.lanes, result.startS, result.endS) });
            return;
        }
        for (int i = 0; i + 1 < r.points.Count; i++)
        {
            var part = router.Connect(new[] { r.points[i], r.points[i + 1] }, r.forCars);
            if (part.ok) paths.Add(new DrawnPath { pts = LanePath(part.lanes, part.startS, part.endS) });
            else
            {
                var d = new DrawnPath { broken = true };
                d.pts.Add(PointPos(r.points[i]));
                d.pts.Add(PointPos(r.points[i + 1]));
                paths.Add(d);
            }
        }
    }

    /// After every change: connect again, store the lanes in the route and write the asset.
    void Commit()
    {
        if (!FindSystem() || Roster == null) return;
        Solve();
        var r = Route;
        if (r != null)
        {
            bool ok = result != null && result.ok;
            r.lanes = ok ? result.lanes : null;
            r.startS = ok ? result.startS : 0f;
            r.endS = ok ? result.endS : -1f;
            r.netCode = ok ? sys.net.Signature() : 0;
        }
        EditorUtility.SetDirty(Roster);
        if (AssetDatabase.Contains(Roster)) AssetDatabase.SaveAssetIfDirty(Roster);
        listDirty = true;
        mapDirty = true;
        Repaint();
    }

    void Edit(string label, System.Action change)
    {
        if (Roster == null) return;
        Undo.RecordObject(Roster, label);
        change();
        Commit();
    }

    RosterRoute EnsureRoute()
    {
        var r = Route;
        if (r != null) return r;
        r = new RosterRoute { id = "R" + System.Guid.NewGuid().ToString("N").Substring(0, 8), name = $"Tuyến {Roster.routes.Count + 1}" };
        Roster.routes.Add(r);
        routeId = r.id;
        return r;
    }

    static RoutePoint PointOf(Hit h) => h.kind == 1 ? RoutePoint.Node(h.node.id) : RoutePoint.OnRoad(RoadOf(h), h.world.x, h.world.y, h.dir.x, h.dir.y);
    static string hitRoad;
    static string RoadOf(Hit h) => hitRoad;

    void AddPoint(Hit h)
    {
        hitRoad = h.kind == 2 ? sys.net.lanes[h.lane].road : "";
        Edit("Thêm điểm", () => { var r = EnsureRoute(); r.points.Add(PointOf(h)); selectedPoint = r.points.Count - 1; });
    }

    void MovePoint(int i, Hit h)
    {
        hitRoad = h.kind == 2 ? sys.net.lanes[h.lane].road : "";
        Edit("Di chuyển điểm", () => Route.points[i] = PointOf(h));
    }

    void RemovePoint(int i) => Edit("Xoá điểm", () => { Route.points.RemoveAt(i); selectedPoint = -1; });

    void Swap(int i, int j) => Edit("Đổi thứ tự điểm", () =>
    {
        var p = Route.points;
        (p[i], p[j]) = (p[j], p[i]);
        selectedPoint = j;
    });

    void NewRoute()
    {
        Edit("Tuyến mới", () =>
        {
            routeId = "";
            EnsureRoute();
            selectedPoint = -1;
        });
    }

    void DeleteRoute() => Edit("Xoá tuyến", () =>
    {
        Roster.routes.RemoveAll(r => r.id == routeId);
        routeId = Roster.routes.Count > 0 ? Roster.routes[0].id : "";
        selectedPoint = -1;
    });

    // ------------------------------------------------------------------ view
    Vector2 MapSize => new Vector2(Mathf.Max(position.width - PanelW, 10f), Mathf.Max(position.height, 10f));
    Vector2 S(Vector2 w) { var m = MapSize; return new Vector2((w.x - center.x) * scale + m.x / 2f, m.y / 2f - (w.y - center.y) * scale); }
    Vector2 W(Vector2 s) { var m = MapSize; return new Vector2((s.x - m.x / 2f) / scale + center.x, (m.y / 2f - s.y) / scale + center.y); }

    public void Fit()
    {
        if (sys == null || sys.net.lanes.Count == 0) return;
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        foreach (var l in sys.net.lanes)
            foreach (var p in l.pts) { x0 = Mathf.Min(x0, p.x); y0 = Mathf.Min(y0, p.z); x1 = Mathf.Max(x1, p.x); y1 = Mathf.Max(y1, p.z); }
        center = new Vector2((x0 + x1) / 2f, (y0 + y1) / 2f);
        var m = MapSize;
        scale = Mathf.Min(m.x / Mathf.Max(x1 - x0, 1f), m.y / Mathf.Max(y1 - y0, 1f)) * 0.94f;
        mapDirty = true;
        Repaint();
    }

    Vector2 PointPos(RoutePoint p)
    {
        if (p.IsNode)
        {
            var n = router != null ? router.FindNode(p.node) : null;
            return n != null ? new Vector2(n.pos.x, n.pos.z) : Vector2.zero;
        }
        return new Vector2(p.x, p.y);
    }

    // ------------------------------------------------------------------ picking
    int PickMarker(Vector2 mouse)
    {
        var r = Route;
        if (r == null) return -1;
        int best = -1;
        float bestD = MarkerPickPx;
        for (int i = r.points.Count - 1; i >= 0; i--)
        {
            float d = Vector2.Distance(S(PointPos(r.points[i])), mouse);
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    Hit Pick(Vector2 mouse)
    {
        var h = new Hit();
        float best = NodePickPx;
        foreach (var n in sys.net.nodes)
        {
            if (n.kind == "join") continue;        // two pieces of the same road: a point along the road says the same
            float d = Vector2.Distance(S(new Vector2(n.pos.x, n.pos.z)), mouse);
            if (d < best) { best = d; h.kind = 1; h.node = n; }
        }
        if (h.kind == 1) return h;
        best = RoadPickPx;
        bool cars = Route != null && Route.forCars;
        var net = sys.net;
        for (int i = 0; i < net.lanes.Count; i++)
        {
            var l = net.lanes[i];
            if (l.link || string.IsNullOrEmpty(l.road) || (cars && l.width < TrafficRouter.CarMinWidth)) continue;
            for (int k = 0; k + 1 < l.pts.Length; k++)
            {
                Vector2 a = S(new Vector2(l.pts[k].x, l.pts[k].z)), b = S(new Vector2(l.pts[k + 1].x, l.pts[k + 1].z)), ab = b - a;
                float len2 = ab.sqrMagnitude;
                if (len2 < 1e-4f) continue;
                float t = Mathf.Clamp01(Vector2.Dot(mouse - a, ab) / len2);
                float d = Vector2.Distance(mouse, a + ab * t);
                if (d >= best) continue;
                best = d;
                h.kind = 2;
                h.node = null;
                h.lane = i;
                var pa = new Vector2(l.pts[k].x, l.pts[k].z);
                var pb = new Vector2(l.pts[k + 1].x, l.pts[k + 1].z);
                h.world = Vector2.Lerp(pa, pb, t);
                h.dir = (pb - pa).normalized;
            }
        }
        return h;
    }

    static string KindName(TrafficNode n) =>
        n.portal ? "Cổng" : n.kind == "junction" ? "Ngã tư" : n.kind == "border" ? "Đầu đường" : n.kind == "dead" ? "Ngõ cụt" : "Nút";

    string Describe(RoutePoint p)
    {
        if (p.IsNode)
        {
            var n = router.FindNode(p.node);
            return n == null ? $"Nút đã mất ({p.node})" : $"{KindName(n)}: {NodeName(n)}";
        }
        return "Trên đường: " + (roadNames.TryGetValue(p.road, out var name) ? name : p.road);
    }

    static string NodeName(TrafficNode n) => string.IsNullOrEmpty(n.name) ? "(không tên)" : n.name;

    // ------------------------------------------------------------------ drawing (offscreen)
    static void EnsureMat()
    {
        if (mat != null) return;
        mat = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave };
        mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
        mat.SetInt("_ZWrite", 0);
    }

    static void Tri(Vector2 a, Vector2 b, Vector2 c)
    {
        GL.Vertex3(a.x, a.y, 0f); GL.Vertex3(b.x, b.y, 0f); GL.Vertex3(c.x, c.y, 0f);
    }

    static void Seg(Vector2 a, Vector2 b, float width, Color col)
    {
        var d = b - a;
        if (d.sqrMagnitude < 1e-6f) return;
        var n = new Vector2(-d.y, d.x).normalized * (width * 0.5f);
        GL.Color(col.linear);      // the target is a linear texture: without this the colours come out too light
        Tri(a - n, a + n, b + n);
        Tri(a - n, b + n, b - n);
    }

    static void Dot(Vector2 c, float r, Color col)
    {
        GL.Color(col.linear);
        const int N = 20;
        for (int i = 0; i < N; i++)
        {
            float a0 = i * Mathf.PI * 2f / N, a1 = (i + 1) * Mathf.PI * 2f / N;
            Tri(c, c + new Vector2(Mathf.Cos(a0), Mathf.Sin(a0)) * r, c + new Vector2(Mathf.Cos(a1), Mathf.Sin(a1)) * r);
        }
    }

    static void Ring(Vector2 c, float r, float width, Color col)
    {
        const int N = 24;
        for (int i = 0; i < N; i++)
        {
            float a0 = i * Mathf.PI * 2f / N, a1 = (i + 1) * Mathf.PI * 2f / N;
            Seg(c + new Vector2(Mathf.Cos(a0), Mathf.Sin(a0)) * r, c + new Vector2(Mathf.Cos(a1), Mathf.Sin(a1)) * r, width, col);
        }
    }

    static void Chevron(Vector2 at, Vector2 dir, float size, float width, Color col)
    {
        var n = new Vector2(-dir.y, dir.x);
        var tip = at + dir * size * 0.6f;
        Seg(at - dir * size * 0.6f + n * size, tip, width, col);
        Seg(at - dir * size * 0.6f - n * size, tip, width, col);
    }

    void Polyline(List<Vector2> pts, float width, Color col, Color arrow, float arrowGap)
    {
        float next = arrowGap * 0.5f, run = 0f;
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            Vector2 a = S(pts[i]), b = S(pts[i + 1]);
            Seg(a, b, width, col);
            if (arrowGap <= 0f) continue;
            float len = Vector2.Distance(a, b);
            if (len < 1e-3f) continue;
            var d = (b - a) / len;
            while (run + len >= next)
            {
                Chevron(a + d * (next - run), d, width * 0.9f, Mathf.Max(1f, width * 0.35f), arrow);
                next += arrowGap;
            }
            run += len;
        }
    }

    /// Draws the map into `target`, which covers MapSize points.
    public void RenderMap(RenderTexture target)
    {
        EnsureMat();
        var prev = RenderTexture.active;
        RenderTexture.active = target;
        var m = MapSize;
        GL.PushMatrix();
        GL.LoadPixelMatrix(0f, m.x, m.y, 0f);
        GL.Clear(true, true, Bg.linear);
        mat.SetPass(0);
        GL.Begin(GL.TRIANGLES);
        var net = sys.net;
        foreach (var b in net.blocks)
            for (int i = 0; i < b.ring.Length; i++)
                Seg(S(b.ring[i]), S(b.ring[(i + 1) % b.ring.Length]), 1f, BlockCol);
        // lanes under links; arrows once a lane is wide enough to show them
        bool arrows = scale > 1.2f;
        for (int pass = 0; pass < 2; pass++)
            foreach (var l in net.lanes)
            {
                if (l.link != (pass == 0)) continue;
                var w = l.link ? 1f : Mathf.Max(1.5f, l.width * scale * 0.82f);
                var p = new List<Vector2>(l.pts.Length);
                foreach (var q in l.pts) p.Add(new Vector2(q.x, q.z));
                Polyline(p, w, l.link ? LinkCol : RoadCol, ArrowCol, arrows && !l.link ? 46f : 0f);
            }
        foreach (var n in net.nodes)
        {
            if (n.kind == "join") continue;
            var c = S(new Vector2(n.pos.x, n.pos.z));
            if (n.portal) { Dot(c, 6.5f, GateCol); continue; }
            Dot(c, n.kind == "junction" ? 3f : 4f, n.kind == "junction" ? JunctionCol : n.kind == "dead" ? DeadCol : BorderCol);
        }
        foreach (var d in paths)
        {
            if (d.broken) Polyline(d.pts, 3f, BrokenCol, BrokenCol, 0f);
            else Polyline(d.pts, 4f, RouteCol, Color.white, 34f);
        }
        if (hover.kind == 1) Ring(S(new Vector2(hover.node.pos.x, hover.node.pos.z)), 9f, 2f, HoverCol);
        else if (hover.kind == 2) { Ring(S(hover.world), 6f, 2f, HoverCol); Chevron(S(hover.world), new Vector2(hover.dir.x, -hover.dir.y), 5f, 2f, HoverCol); }
        var r = Route;
        if (r != null)
            for (int i = 0; i < r.points.Count; i++)
            {
                var c = S(PointPos(r.points[i]));
                if (i == dragMarker && dragMoved) c = dragHit.kind == 1 ? S(new Vector2(dragHit.node.pos.x, dragHit.node.pos.z)) : dragHit.kind == 2 ? S(dragHit.world) : dragPos;
                Dot(c, 10f, Color.black);
                Dot(c, 9f, i == 0 ? StartCol : i == r.points.Count - 1 ? EndCol : MidCol);
                if (i == selectedPoint) Ring(c, 12f, 2f, Color.white);
            }
        GL.End();
        GL.PopMatrix();
        RenderTexture.active = prev;
    }

    void EnsureTarget()
    {
        var m = MapSize;
        float k = EditorGUIUtility.pixelsPerPoint;
        int w = Mathf.Max(8, Mathf.RoundToInt(m.x * k)), h = Mathf.Max(8, Mathf.RoundToInt(m.y * k));
        if (rt != null && rt.width == w && rt.height == h) return;
        if (rt != null) { rt.Release(); DestroyImmediate(rt); }
        rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { antiAliasing = 4, hideFlags = HideFlags.HideAndDontSave };
        mapDirty = true;
    }

    // ------------------------------------------------------------------ input on the map
    void MapEvents(Event e, Rect map)
    {
        int id = GUIUtility.GetControlID(FocusType.Keyboard, map);
        var mouse = e.mousePosition - map.position;
        switch (e.GetTypeForControl(id))
        {
            case EventType.ScrollWheel:
                if (!map.Contains(e.mousePosition)) break;
                var before = W(mouse);
                scale = Mathf.Clamp(scale * Mathf.Pow(1.12f, -e.delta.y / 3f), 0.2f, 30f);
                center += before - W(mouse);
                mapDirty = true;
                e.Use();
                Repaint();
                break;
            case EventType.MouseDown:
                if (!map.Contains(e.mousePosition)) break;
                GUIUtility.keyboardControl = id;
                if (e.button == 2 || (e.button == 0 && e.alt))
                {
                    panning = true;
                    GUIUtility.hotControl = id;
                    e.Use();
                    break;
                }
                if (tab != 0) { e.Use(); break; }      // the map only shows the route in the other panels
                int marker = PickMarker(mouse);
                if (e.button == 1)
                {
                    if (marker >= 0) RemovePoint(marker);
                    e.Use();
                    break;
                }
                if (e.button != 0) break;
                if (marker >= 0)
                {
                    selectedPoint = marker;
                    dragMarker = marker;
                    dragMoved = false;
                    GUIUtility.hotControl = id;
                    mapDirty = true;
                    Repaint();
                }
                else
                {
                    var h = Pick(mouse);
                    if (h.kind != 0) AddPoint(h);
                }
                e.Use();
                break;
            case EventType.MouseDrag:
                if (GUIUtility.hotControl != id) break;
                if (panning) center += new Vector2(-e.delta.x, e.delta.y) / scale;
                else if (dragMarker >= 0)
                {
                    dragMoved = true;
                    dragPos = mouse;
                    dragHit = Pick(mouse);
                }
                mapDirty = true;
                e.Use();
                Repaint();
                break;
            case EventType.MouseUp:
                if (GUIUtility.hotControl != id) break;
                GUIUtility.hotControl = 0;
                if (dragMarker >= 0 && dragMoved && dragHit.kind != 0) { int i = dragMarker; dragMarker = -1; MovePoint(i, dragHit); }
                dragMarker = -1;
                panning = false;
                mapDirty = true;
                e.Use();
                Repaint();
                break;
            case EventType.MouseMove:
                var was = hover;
                hover = map.Contains(e.mousePosition) && PickMarker(mouse) < 0 ? Pick(mouse) : default;
                if (was.kind != hover.kind || was.node != hover.node || was.world != hover.world) { mapDirty = true; Repaint(); }
                break;
            case EventType.KeyDown:
                if (e.keyCode == KeyCode.F && !EditorGUIUtility.editingTextField) { Fit(); e.Use(); }
                break;
        }
    }

    // ------------------------------------------------------------------ GUI
    void OnGUI()
    {
        if (!Ready()) return;
        var e = Event.current;
        var map = new Rect(PanelW, 0f, MapSize.x, MapSize.y);
        GUILayout.BeginArea(new Rect(0f, 0f, PanelW, position.height));
        tab = GUILayout.Toolbar(tab, Tabs);
        RefreshLists();
        panelScroll = EditorGUILayout.BeginScrollView(panelScroll);
        if (tab == 0) PanelGUI();
        else if (tab == 1) PeopleGUI();
        else GenGUI();
        EditorGUILayout.EndScrollView();
        GUILayout.EndArea();
        MapEvents(e, map);
        if (e.type == EventType.Repaint)
        {
            EnsureTarget();
            if (mapDirty) { RenderMap(rt); mapDirty = false; }
            GUI.DrawTexture(map, rt, ScaleMode.StretchToFill, false);
        }
        Overlay(map);
    }

    bool Ready()
    {
        if (!FindSystem())
        {
            EditorGUILayout.HelpBox("Chưa mở scene traffic của khu nào. Mở bản đồ mẫu, hoặc mở / tạo khu trong cửa sổ Tạo môi trường từ OSM.", MessageType.Info);
            using (new EditorGUI.DisabledScope(Application.isPlaying))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Mở bản đồ mẫu")) { TrafficBuilder.OpenSample(); GUIUtility.ExitGUI(); }
                if (GUILayout.Button("Tạo môi trường từ OSM…")) { CityGenerator.Open(); GUIUtility.ExitGUI(); }
            }
            return false;
        }
        if (sys.net.nodes.Count == 0)
        {
            EditorGUILayout.HelpBox("Scene traffic này dựng từ dữ liệu cũ, chưa có danh sách nút. Hãy chạy lại pipeline của khu này rồi dựng lại scene traffic.", MessageType.Warning);
            return false;
        }
        if (Roster == null)
        {
            EditorGUILayout.HelpBox("Khu này chưa có danh sách người (Roster).", MessageType.Info);
            using (new EditorGUI.DisabledScope(Application.isPlaying))
                if (GUILayout.Button("Tạo danh sách người cho khu này")) CreateRoster();
            return false;
        }
        return true;
    }

    void CreateRoster()
    {
        string path = Path.GetDirectoryName(sys.gameObject.scene.path).Replace('\\', '/') + "/Roster.asset";
        var r = AssetDatabase.LoadAssetAtPath<TrafficRoster>(path);
        if (r == null)
        {
            r = CreateInstance<TrafficRoster>();
            AssetDatabase.CreateAsset(r, path);
            AssetDatabase.SaveAssets();
        }
        Undo.RecordObject(sys, "Gắn danh sách người");
        sys.roster = r;
        EditorUtility.SetDirty(sys);
        EditorSceneManager.MarkSceneDirty(sys.gameObject.scene);
        Repaint();
    }

    void Overlay(Rect map)
    {
        if (Event.current.type != EventType.Repaint) return;
        var r = Route;
        if (r != null)
        {
            var num = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
            for (int i = 0; i < r.points.Count; i++)
            {
                var c = S(PointPos(r.points[i])) + map.position;
                if (map.Contains(c)) GUI.Label(new Rect(c.x - 12f, c.y - 10f, 24f, 20f), (i + 1).ToString(), num);
            }
        }
        if (hover.kind != 0 && map.Contains(Event.current.mousePosition))
        {
            string text = hover.kind == 1
                ? $"{KindName(hover.node)}: {NodeName(hover.node)}"
                : (roadNames.TryGetValue(sys.net.lanes[hover.lane].road, out var n) ? n : "") + $"  (làn rộng {sys.net.lanes[hover.lane].width:F1} m)";
            var style = EditorStyles.helpBox;
            var size = style.CalcSize(new GUIContent(text));
            var at = Event.current.mousePosition + new Vector2(14f, 14f);
            at.x = Mathf.Min(at.x, map.xMax - size.x - 6f);
            at.y = Mathf.Min(at.y, map.yMax - size.y - 6f);
            GUI.Label(new Rect(at, size), text, style);
        }
    }

    void PanelGUI()
    {
        EditorGUILayout.LabelField($"Thư viện tuyến ({Roster.routes.Count})", EditorStyles.boldLabel);
        if (Route == null && Roster.routes.Count > 0) SelectRoute(Roster.routes[0].id);
        RouteListGUI();
        var route = Route;
        if (route == null)
        {
            EditorGUILayout.HelpBox("Bấm vào bản đồ để bắt đầu một tuyến mới.", MessageType.None);
            Legend();
            return;
        }
        EditorGUI.BeginChangeCheck();
        string newName = EditorGUILayout.TextField("Tên tuyến", route.name);
        if (EditorGUI.EndChangeCheck()) Edit("Đổi tên tuyến", () => route.name = newName);
        EditorGUI.BeginChangeCheck();
        bool cars = EditorGUILayout.ToggleLeft("Cho ô tô (chỉ đi làn rộng từ 3 m)", route.forCars);
        if (EditorGUI.EndChangeCheck()) Edit("Đổi loại tuyến", () => route.forCars = cars);
        UsersLine();
        if (duplicateOf.Length > 0) EditorGUILayout.HelpBox($"Tuyến này đi đúng các con đường như tuyến \"{duplicateOf}\".", MessageType.Warning);

        EditorGUILayout.Space(6);
        EditorGUILayout.LabelField($"Các điểm ({route.points.Count})", EditorStyles.boldLabel);
        for (int i = 0; i < route.points.Count; i++)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"{i + 1}.", GUILayout.Width(22f));
                if (GUILayout.Button(new GUIContent(Describe(route.points[i]), Describe(route.points[i])), i == selectedPoint ? EditorStyles.toolbarButton : EditorStyles.label, GUILayout.MaxWidth(PanelW - 118f)))
                {
                    selectedPoint = i;
                    mapDirty = true;
                }
                using (new EditorGUI.DisabledScope(i == 0))
                    if (GUILayout.Button("↑", GUILayout.Width(22f))) { Swap(i, i - 1); GUIUtility.ExitGUI(); }
                using (new EditorGUI.DisabledScope(i == route.points.Count - 1))
                    if (GUILayout.Button("↓", GUILayout.Width(22f))) { Swap(i, i + 1); GUIUtility.ExitGUI(); }
                if (GUILayout.Button("×", GUILayout.Width(22f))) { RemovePoint(i); GUIUtility.ExitGUI(); }
            }
        }
        EditorGUILayout.Space(6);
        if (route.points.Count < 2) EditorGUILayout.HelpBox("Tuyến cần ít nhất 2 điểm. Bấm vào bản đồ để thêm.", MessageType.None);
        else if (result != null && result.ok)
            EditorGUILayout.HelpBox($"Dài {result.length:F0} m, khoảng {result.seconds:F0} giây khi đường trống, qua {result.lanes.Length} đoạn làn.", MessageType.Info);
        else if (result != null) EditorGUILayout.HelpBox("Không nối được: " + result.error, MessageType.Error);
        if (Application.isPlaying) EditorGUILayout.HelpBox("Đang Play: tuyến đã sửa có hiệu lực sau khi khởi động lại traffic.", MessageType.Warning);
        Legend();
    }

    static void Chip(Color c, string text)
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            var r = GUILayoutUtility.GetRect(12f, 12f, GUILayout.Width(12f));
            EditorGUI.DrawRect(new Rect(r.x, r.y + 2f, 10f, 10f), c);
            GUILayout.Label(text, EditorStyles.miniLabel);
        }
    }

    static void Legend()
    {
        EditorGUILayout.Space(8);
        EditorGUILayout.LabelField("Cách dùng", EditorStyles.boldLabel);
        EditorGUILayout.LabelField("Bấm trái: thêm điểm (gần nút thì chọn nút, gần đường thì chọn điểm trên làn đó). Kéo điểm để di chuyển, bấm phải để xoá. Lăn chuột: zoom. Kéo chuột giữa hoặc Alt + kéo: di chuyển bản đồ. F: xem toàn map. Ctrl+Z: hoàn tác.", EditorStyles.wordWrappedMiniLabel);
        EditorGUILayout.Space(4);
        Chip(JunctionCol, "Ngã tư");
        Chip(BorderCol, "Đầu đường (mép bản đồ)");
        Chip(DeadCol, "Ngõ cụt");
        Chip(GateCol, "Cổng");
        Chip(RouteCol, "Tuyến đang sửa (mũi tên là chiều đi)");
        Chip(BrokenCol, "Đoạn không có đường");
    }
}
