using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Plan GATE G4: what a roster is doing while it plays, drawn in the Scene view (the Game camera of an area does not move):
/// the clock with the speed-up, the flow through a node the user picks (vehicles per minute, 30 s bins) and the card of the
/// person riding the vehicle that was clicked (timetable, delay, changes of route and lane). Only in play mode.
/// "Chỉnh hành vi" opens a second card: the person's own behaviour (speed draw, boldness, detours, and an own TrafficProfile
/// stored in the roster: RosterPerson.profile -> TrafficRoster.profiles), live on the running vehicle and kept for next time
/// (the roster asset is saved when play mode ends or with the button).
/// </summary>
[InitializeOnLoad]
public static class TrafficLiveHud
{
    const float W = 318f, ChartH = 84f;
    const int Bars = 30;                           // 15 minutes of 30 s bins
    static readonly Color Panel = new Color(0.11f, 0.12f, 0.14f, 0.93f), Ink = new Color(0.90f, 0.91f, 0.93f), Muted = new Color(0.62f, 0.65f, 0.70f);
    static readonly Color Grid = new Color(1f, 1f, 1f, 0.12f), Bar = new Color(0.36f, 0.62f, 0.98f), BarHot = new Color(0.62f, 0.79f, 1f);

    static TrafficSystem sys;
    static double nextFind, nextRepaint;
    static TrafficNode node;
    static int[] nodeEntered = new int[0], nodeLeft = new int[0];
    static int veh = -1, vehGen = -1;
    static bool pickNode, follow, editOpen, rosterEdited;
    static Rect panelRect, editRect;
    const float EW = 330f, RowH = 22f;
    static GUIStyle big, text, muted, bold;

    static TrafficLiveHud()
    {
        SceneView.duringSceneGui += OnScene;
        EditorApplication.update += Tick;
        EditorApplication.playModeStateChanged += st =>
        {
            if (st != PlayModeStateChange.ExitingPlayMode || !rosterEdited) return;
            rosterEdited = false;
            if (sys != null && sys.roster != null) AssetDatabase.SaveAssetIfDirty(sys.roster);   // the edits are kept for next time
        };
    }

    static bool Live => Application.isPlaying && sys != null && sys.roster != null && sys.TripCount > 0;

    static void Tick()
    {
        if (!Application.isPlaying) { sys = null; return; }
        double now = EditorApplication.timeSinceStartup;
        if (sys == null && now > nextFind) { nextFind = now + 1.0; sys = Object.FindFirstObjectByType<TrafficSystem>(); }
        if (!Live) return;
        if (follow && sys.GetInfo(Vehicle, out var info) && SceneView.lastActiveSceneView != null) SceneView.lastActiveSceneView.pivot = info.pos;
        if (now > nextRepaint) { nextRepaint = now + 0.2; SceneView.RepaintAll(); }
    }

    static int Vehicle => sys != null && vehGen == sys.generation ? veh : -1;

    public static void SelectVehicle(int i) { veh = i; vehGen = sys != null ? sys.generation : -1; }

    public static bool SelectNode(string id)
    {
        if (sys == null) sys = Object.FindFirstObjectByType<TrafficSystem>();
        var n = sys != null ? sys.net.nodes.Find(x => x.id == id) : null;
        if (n == null) return false;
        node = n;
        var entered = new List<int>();
        if (n.kind == "junction" || n.kind == "join")
        {
            for (int i = 0; i < sys.net.lanes.Count; i++) if (sys.net.lanes[i].link && sys.net.lanes[i].node == n.id) entered.Add(i);
            nodeLeft = new int[0];
        }
        else
        {
            entered.AddRange(n.outLanes);          // set off here
            nodeLeft = n.inLanes;                  // arrived here
        }
        nodeEntered = entered.ToArray();
        return true;
    }

    static string NodeName(TrafficNode n) => string.IsNullOrEmpty(n.name) ? $"nút {n.id}" : n.name;

    static void Styles()
    {
        if (big != null) return;
        text = new GUIStyle(EditorStyles.label) { fontSize = 12, wordWrap = true, richText = false };
        text.normal.textColor = text.hover.textColor = Ink;
        muted = new GUIStyle(text) { fontSize = 11 };
        muted.normal.textColor = muted.hover.textColor = Muted;
        bold = new GUIStyle(text) { fontStyle = FontStyle.Bold };
        big = new GUIStyle(bold) { fontSize = 22, wordWrap = false };
    }

    static void OnScene(SceneView sv)
    {
        if (!Live) return;
        Styles();
        var e = Event.current;
        if (pickNode && e.type == EventType.Layout) HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
        if (pickNode && e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape) { pickNode = false; e.Use(); }

        // marks in the world
        if (pickNode)
        {
            Handles.color = new Color(1f, 1f, 1f, 0.75f);
            foreach (var n in sys.net.nodes) if (n.kind != "join") Handles.DrawSolidDisc(n.pos + Vector3.up * 0.3f, Vector3.up, 1.3f);
        }
        if (node != null)
        {
            Handles.color = Bar;
            Handles.DrawWireDisc(node.pos + Vector3.up * 0.3f, Vector3.up, 7f, 3f);
            Handles.Label(node.pos + Vector3.up * 3f, NodeName(node), bold);
        }
        if (sys.GetInfo(Vehicle, out var info))
        {
            Handles.color = Color.white;
            Handles.DrawWireDisc(info.pos + Vector3.up * 0.2f, Vector3.up, 1.6f, 3f);
        }

        Handles.BeginGUI();
        Panel_(e);
        editRect = Rect.zero;
        if (editOpen && sys.GetTrip(Vehicle, out var trip)) EditPanel(e, sv, trip.person);
        Handles.EndGUI();

        if (e.type != EventType.MouseDown || e.button != 0 || e.alt || panelRect.Contains(e.mousePosition) || editRect.Contains(e.mousePosition)) return;
        if (pickNode)
        {
            TrafficNode best = null;
            float bestD = 40f;                       // pixels
            foreach (var n in sys.net.nodes)
            {
                if (n.kind == "join") continue;
                float d = Vector2.Distance(HandleUtility.WorldToGUIPoint(n.pos), e.mousePosition);
                if (d < bestD) { bestD = d; best = n; }
            }
            if (best != null) { SelectNode(best.id); pickNode = false; }
            e.Use();
        }
        else
        {
            int i = sys.PickVehicle(HandleUtility.GUIPointToWorldRay(e.mousePosition), 2.5f);
            if (i >= 0) { SelectVehicle(i); e.Use(); }
        }
    }

    static void Panel_(Event e)
    {
        bool hasTrip = sys.GetTrip(Vehicle, out var trip);
        float h = 104f + (node != null ? ChartH + 78f : 46f) + (hasTrip ? 136f : 30f) + (pickNode ? 20f : 0f);
        panelRect = new Rect(10f, 10f, W, h);
        EditorGUI.DrawRect(panelRect, Panel);
        GUILayout.BeginArea(new Rect(panelRect.x + 10f, panelRect.y + 8f, W - 20f, h - 16f));

        // ---- clock
        using (new GUILayout.HorizontalScope())
        {
            GUILayout.Label(sys.ClockText, big, GUILayout.Height(30f));
            GUILayout.FlexibleSpace();
            using (new GUILayout.VerticalScope())
            {
                GUILayout.Space(6f);
                int[] speeds = { 1, 2, 4, 8 };
                int cur = System.Array.IndexOf(speeds, sys.speedUp);
                int pick = GUILayout.Toolbar(cur, new[] { "x1", "x2", "x4", "x8" }, GUILayout.Width(150f));
                if (pick != cur && pick >= 0) sys.speedUp = speeds[pick];
            }
        }
        GUILayout.Label($"Đang chạy {sys.ActiveCount} xe · chờ xuất phát {sys.WaitingToStart} · xong {sys.stats.tripsDone}/{sys.TripCount} lượt", text);
        GUILayout.Label($"Tốc độ trung bình {sys.CurrentKmh:F1} km/h · đổi tuyến {sys.stats.switches} · chuyển làn {sys.stats.laneChanges}", muted);
        Rule();

        // ---- flow through a node
        using (new GUILayout.HorizontalScope())
        {
            GUILayout.Label(node != null ? $"Lưu lượng qua {NodeName(node)}" : "Lưu lượng qua một nút", bold);
            GUILayout.FlexibleSpace();
            bool on = GUILayout.Toggle(pickNode, "Chọn nút", "Button", GUILayout.Width(74f));
            if (on != pickNode) pickNode = on;
        }
        if (pickNode) GUILayout.Label("Bấm vào một chấm trắng trong Scene (Esc để huỷ).", muted);
        if (node != null) Chart(e);
        else if (!pickNode) GUILayout.Label("Chưa chọn nút nào.", muted);
        Rule();

        // ---- the person on the picked vehicle
        if (!hasTrip) GUILayout.Label("Bấm vào một xe trong Scene để xem người lái.", muted);
        else
        {
            var p = trip.person;
            GUILayout.Label(p.name, bold);
            GUILayout.Label($"{(p.car ? "Ô tô" : "Xe máy")}{(string.IsNullOrEmpty(p.group) ? "" : " · nhóm " + p.group)} · chặng {trip.leg + 1}/{trip.legs}", muted);
            GUILayout.Label("Tuyến: " + trip.route, text);
            GUILayout.Label($"Giờ đi theo lịch {TrafficRosterTools.Clock(trip.planned)} · xuất phát trễ {trip.delay:F0} giây", text);
            sys.GetInfo(Vehicle, out var info);
            string state = info.atRed ? "chờ đèn đỏ" : info.blocked ? "chờ vào ngã tư" : info.leadKind == 1 ? "theo xe trước" : "đường thoáng";
            GUILayout.Label($"Đã đi {trip.elapsed:F0} giây · {info.speed * 3.6f:F0} km/h · {state}", text);
            GUILayout.Label($"Đổi tuyến {trip.switches} lần · chuyển làn {trip.laneChanges} lần", text);
            using (new GUILayout.HorizontalScope())
            {
                follow = GUILayout.Toggle(follow, "Camera bám theo", "Button", GUILayout.Width(120f));
                editOpen = GUILayout.Toggle(editOpen, "Chỉnh hành vi", "Button", GUILayout.Width(96f));
                if (GUILayout.Button("Bỏ chọn", GUILayout.Width(62f))) { veh = -1; follow = false; }
            }
        }
        GUILayout.EndArea();
        if (e.type == EventType.MouseDown && panelRect.Contains(e.mousePosition)) e.Use();     // a click on the panel never reaches the scene
    }

    static void Rule()
    {
        GUILayout.Space(5f);
        EditorGUI.DrawRect(GUILayoutUtility.GetRect(1f, 1f, GUILayout.ExpandWidth(true)), Grid);
        GUILayout.Space(5f);
    }

    /// Vehicles per minute through the node, one bar per 30 s, the last 15 minutes; the bar under the mouse is read out.
    static void Chart(Event e)
    {
        int done = sys.FlowBins;                                    // finished bins; the running one is not drawn (it is still filling)
        int first = Mathf.Max(0, done - Bars);
        var perMin = new float[Bars];
        float max = 0f;
        for (int b = first; b < done; b++)
        {
            int count = sys.FlowTotal(nodeEntered, nodeLeft, b) - (b > 0 ? sys.FlowTotal(nodeEntered, nodeLeft, b - 1) : 0);
            perMin[b - first] = count * 60f / TrafficSystem.FlowBin;
            max = Mathf.Max(max, perMin[b - first]);
        }
        float top = Mathf.Max(4f, Mathf.Ceil(max / 4f) * 4f);       // a round top of the scale
        GUILayout.Label($"xe/phút, mỗi cột 30 giây · thang tới {top:F0}", muted);
        var r = GUILayoutUtility.GetRect(W - 20f, ChartH);
        EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), Grid);
        EditorGUI.DrawRect(new Rect(r.x, r.y + r.height * 0.5f, r.width, 1f), Grid);
        EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), new Color(1f, 1f, 1f, 0.3f));
        float step = r.width / Bars;
        int hot = -1;
        for (int k = 0; k < done - first; k++)
        {
            var slot = new Rect(r.x + k * step, r.y, step, r.height);
            bool over = slot.Contains(e.mousePosition);
            if (over) hot = k;
            float bh = Mathf.Round((r.height - 1f) * perMin[k] / top);
            if (bh > 0f) EditorGUI.DrawRect(new Rect(slot.x + 1f, r.yMax - 1f - bh, step - 2f, bh), over ? BarHot : Bar);
        }
        float t0 = sys.ClockStart + first * TrafficSystem.FlowBin;
        string total = $"Tổng đã qua: {sys.FlowTotal(nodeEntered, nodeLeft, int.MaxValue)} xe";
        if (hot >= 0)
            GUILayout.Label($"{TrafficRosterTools.Clock(t0 + hot * TrafficSystem.FlowBin)}–{TrafficRosterTools.Clock(t0 + (hot + 1) * TrafficSystem.FlowBin)}: {perMin[hot]:F0} xe/phút", text);
        else if (done == 0) GUILayout.Label("Chưa đủ 30 giây đầu tiên. " + total, muted);
        else GUILayout.Label($"Từ {TrafficRosterTools.Clock(t0)} đến {TrafficRosterTools.Clock(sys.ClockStart + done * TrafficSystem.FlowBin)}. {total}", muted);
    }

    // ------------------------------------------------------------------ own behaviour of the person (second card)
    static void EditPanel(Event e, SceneView sv, RosterPerson p)
    {
        var roster = sys.roster;
        var own = roster.ProfileOf(p);
        float h = 64f + RowH * 4f + (own != null ? RowH * 10f + 34f : 22f) + 30f;
        editRect = new Rect(Mathf.Max(W + 20f, sv.position.width - EW - 10f), 10f, EW, h);
        EditorGUI.DrawRect(editRect, Panel);
        GUILayout.BeginArea(new Rect(editRect.x + 10f, editRect.y + 8f, EW - 20f, h - 16f));
        GUILayout.Label("Hành vi riêng · " + p.name, bold);
        GUILayout.Label("Áp dụng ngay cho xe đang chạy và lưu vào lộ trình (lần sau người này vẫn vậy).", muted);

        float roll = p.roll;
        if (Slider("Độ nhanh riêng", ref roll, 0f, 1f, "F2")) Edit(p, "Sửa độ nhanh", () => p.roll = roll);
        using (new GUILayout.HorizontalScope(GUILayout.Height(RowH)))
        {
            bool set = GUILayout.Toggle(p.boldSet, p.boldSet ? "Độ liều (đặt tay)" : "Độ liều (tự nhiên)", GUILayout.Width(150f));
            if (set != p.boldSet) { float now = Mathf.Max(0f, sys.BoldnessOf(Vehicle)); Edit(p, "Sửa độ liều", () => { p.boldSet = set; p.bold = now; }); }
            using (new EditorGUI.DisabledScope(!p.boldSet))
            {
                float b = p.boldSet ? p.bold : Mathf.Max(0f, sys.BoldnessOf(Vehicle));
                float nb = SliderOnly(b, 0f, 1f);
                GUILayout.Label(nb.ToString("F2"), muted, GUILayout.Width(36f));
                if (p.boldSet && !Mathf.Approximately(nb, b)) Edit(p, "Sửa độ liều", () => p.bold = nb);
            }
        }
        bool detour = GUILayout.Toggle(!p.noReroute, "Tìm đường vòng khi tắc", GUILayout.Height(RowH));
        if (detour == p.noReroute) Edit(p, "Đường vòng", () => p.noReroute = !detour);
        bool useOwn = GUILayout.Toggle(own != null, $"Thông số lái riêng (khác những {(p.car ? "ô tô" : "xe máy")} khác)", GUILayout.Height(RowH));
        if (useOwn != (own != null)) Edit(p, "Thông số lái riêng", () => SetOwn(roster, p, useOwn));
        own = roster.ProfileOf(p);
        if (own != null)
        {
            var c = own.Clone();
            bool ch = false;
            ch |= Slider("Tốc độ tối đa (km/h)", ref c.maxKmh, 10f, 80f, "F0");
            ch |= Slider("Vượt tốc độ đường (x)", ref c.limitFactor, 0.6f, 1.6f, "F2");
            ch |= Slider("Tăng tốc (m/s²)", ref c.accel, 0.4f, 4f, "F1");
            ch |= Slider("Phanh êm (m/s²)", ref c.brake, 1f, 6f, "F1");
            ch |= Slider("Bám đuôi (giây)", ref c.headway, 0.2f, 2.5f, "F1");
            ch |= Slider("Hở khi dừng (m)", ref c.minGap, 0.1f, 3f, "F1");
            ch |= Slider("Hở hai bên (m)", ref c.sideGap, 0.5f, 2.5f, "F1");
            ch |= Slider("Kiên nhẫn ngã tư (giây)", ref c.patience, 1f, 30f, "F0");
            ch |= Slider("Lạng ngang (m/s)", ref c.lateralSpeed, 0.2f, 2.5f, "F1");
            ch |= Slider("Góc lạng tối đa (°)", ref c.maxYaw, 0f, 35f, "F0");
            if (ch) Edit(p, "Sửa thông số lái", () => Copy(c, own));
            if (GUILayout.Button("Về mặc định của loại xe")) Edit(p, "Về mặc định", () => Copy(sys.KindProfile(p.car), own));
        }
        using (new GUILayout.HorizontalScope())
        {
            GUILayout.Label(rosterEdited ? "Có thay đổi, tự lưu khi dừng Play." : "Đã lưu.", muted);
            using (new EditorGUI.DisabledScope(!rosterEdited))
                if (GUILayout.Button("Lưu ngay", GUILayout.Width(80f))) { AssetDatabase.SaveAssetIfDirty(roster); rosterEdited = false; }
        }
        GUILayout.EndArea();
        if (e.type == EventType.MouseDown && editRect.Contains(e.mousePosition)) e.Use();
    }

    static bool Slider(string label, ref float v, float min, float max, string fmt)
    {
        float nv;
        using (new GUILayout.HorizontalScope(GUILayout.Height(RowH)))
        {
            GUILayout.Label(label, text, GUILayout.Width(150f));
            nv = SliderOnly(v, min, max);
            GUILayout.Label(nv.ToString(fmt), muted, GUILayout.Width(36f));
        }
        if (Mathf.Approximately(nv, v)) return false;
        v = nv;
        return true;
    }

    static float SliderOnly(float v, float min, float max)
    {
        using (new GUILayout.VerticalScope(GUILayout.Width(110f)))
        {
            GUILayout.Space(5f);
            return GUILayout.HorizontalSlider(v, min, max, GUILayout.Width(110f));
        }
    }

    /// Every edit: undoable, marks the roster for saving and goes onto the running vehicle at once.
    static void Edit(RosterPerson p, string what, System.Action change)
    {
        Undo.RecordObject(sys.roster, what);
        change();
        EditorUtility.SetDirty(sys.roster);
        rosterEdited = true;
        sys.RefreshPerson(Vehicle);
    }

    /// On: a copy of the kind's current behaviour becomes the person's own. Off: back to the kind's; the profile is dropped
    /// when nobody else uses it (the indices of the people after it move down).
    static void SetOwn(TrafficRoster roster, RosterPerson p, bool on)
    {
        if (on)
        {
            roster.profiles.Add(sys.KindProfile(p.car).Clone());
            p.profile = roster.profiles.Count;
            return;
        }
        int idx = p.profile;
        p.profile = 0;
        if (idx <= 0 || idx > roster.profiles.Count || roster.people.Exists(x => x.profile == idx)) return;
        roster.profiles.RemoveAt(idx - 1);
        foreach (var x in roster.people) if (x.profile > idx) x.profile--;
    }

    static void Copy(TrafficProfile from, TrafficProfile to) => JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(from), to);
}
