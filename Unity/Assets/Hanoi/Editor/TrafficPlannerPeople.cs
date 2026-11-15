using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Plan GATE R3: the panels "Người" and "Sinh test" of the route editor: the list of people (only the rows on screen are drawn,
/// so thousands stay fast), one person's legs, main route and alternatives, the random test generator and the pool check.
/// </summary>
public partial class TrafficPlannerWindow
{
    static readonly string[] Tabs = { "Tuyến", "Người", "Sinh test" };
    const float RowH = 18f, ListH = 216f;

    [SerializeField] int tab;
    [SerializeField] string groupFilter = "";
    [SerializeField] TrafficRosterTools.GenParams gen = new TrafficRosterTools.GenParams();
    string routeSearch = "", personSearch = "", genMessage = "", duplicateOf = "";
    string[] genFilter = new string[8];
    Vector2 routeListScroll, peopleScroll;
    readonly Vector2[] genScroll = new Vector2[8];
    int selectedPerson = -1;
    bool listDirty = true;

    readonly List<int> filtered = new List<int>();
    readonly Dictionary<string, int> users = new Dictionary<string, int>();
    readonly Dictionary<string, int> routeIndex = new Dictionary<string, int>();
    string[] routeLabels = new string[0];
    string[] groups = new string[0];

    public void SetTab(int t) { tab = t; Repaint(); }

    public void SelectPerson(int i)
    {
        selectedPerson = i;
        var p = Person;
        if (p != null && p.legs.Count > 0 && p.legs[0].routes.Count > 0) SelectRoute(p.legs[0].routes[0]);
        Repaint();
    }

    RosterPerson Person => Roster != null && selectedPerson >= 0 && selectedPerson < Roster.people.Count ? Roster.people[selectedPerson] : null;

    void RefreshLists()
    {
        if (!listDirty || Roster == null) return;
        listDirty = false;
        users.Clear();
        var groupSet = new SortedSet<string>();
        filtered.Clear();
        string needle = personSearch.Trim();
        for (int i = 0; i < Roster.people.Count; i++)
        {
            var p = Roster.people[i];
            if (!string.IsNullOrEmpty(p.group)) groupSet.Add(p.group);
            var seen = new HashSet<string>();
            foreach (var g in p.legs) foreach (var id in g.routes) if (seen.Add(id)) users[id] = users.TryGetValue(id, out int n) ? n + 1 : 1;
            if (groupFilter.Length > 0 && p.group != groupFilter) continue;
            if (needle.Length > 0 && p.name.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) < 0) continue;
            filtered.Add(i);
        }
        filtered.Sort((a, b) => Roster.people[a].depart.CompareTo(Roster.people[b].depart));
        groups = new string[groupSet.Count];
        groupSet.CopyTo(groups);
        routeIndex.Clear();
        routeLabels = new string[Roster.routes.Count];
        for (int i = 0; i < routeLabels.Length; i++)
        {
            routeIndex[Roster.routes[i].id] = i;
            routeLabels[i] = $"{i + 1}. {Roster.routes[i].name}".Replace('/', '∕');     // "/" would make a submenu
        }
        duplicateOf = "";
        var cur = Route;
        if (cur != null && cur.lanes != null)
        {
            string key = TrafficRosterTools.RoadKey(cur, sys.net);
            foreach (var r in Roster.routes)
                if (r != cur && r.lanes != null && TrafficRosterTools.SameEnds(r, cur) && TrafficRosterTools.RoadKey(r, sys.net) == key) { duplicateOf = r.name; break; }
        }
    }

    int UsersOf(string id) => users.TryGetValue(id, out int n) ? n : 0;

    /// A change that does not touch the geometry of a route: no search, and the file is written when the mouse is released.
    void EditRoster(string label, System.Action change)
    {
        if (Roster == null) return;
        Undo.RecordObject(Roster, label);
        change();
        listDirty = true;
        EditorUtility.SetDirty(Roster);
        if (GUIUtility.hotControl == 0 && AssetDatabase.Contains(Roster)) AssetDatabase.SaveAssetIfDirty(Roster);
        Repaint();
    }

    void OnLostFocus() { if (Roster != null && AssetDatabase.Contains(Roster)) AssetDatabase.SaveAssetIfDirty(Roster); }

    void DuplicateRoute()
    {
        var src = Route;
        if (src == null) return;
        Edit("Nhân bản tuyến", () =>
        {
            var copy = JsonUtility.FromJson<RosterRoute>(JsonUtility.ToJson(src));
            copy.id = "R" + System.Guid.NewGuid().ToString("N").Substring(0, 8);
            copy.name = src.name + " (bản sao)";
            Roster.routes.Add(copy);
            routeId = copy.id;
        });
    }

    // ------------------------------------------------------------------ the library
    void RouteListGUI()
    {
        EditorGUI.BeginChangeCheck();
        routeSearch = EditorGUILayout.TextField("Tìm tuyến", routeSearch);
        routeListScroll = EditorGUILayout.BeginScrollView(routeListScroll, GUILayout.Height(170f));
        string needle = routeSearch.Trim();
        var style = new GUIStyle(EditorStyles.miniButton) { alignment = TextAnchor.MiddleLeft };
        foreach (var r in Roster.routes)
        {
            if (needle.Length > 0 && r.name.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) < 0) continue;
            int n = UsersOf(r.id);
            bool on = GUILayout.Toggle(r.id == routeId, new GUIContent($"{r.name}  ({n})", n > 0 ? $"Có {n} người dùng tuyến này" : "Chưa ai dùng"), style);
            if (on && r.id != routeId) { SelectRoute(r.id); listDirty = true; }
        }
        EditorGUILayout.EndScrollView();
        EditorGUI.EndChangeCheck();
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Tuyến mới")) NewRoute();
            using (new EditorGUI.DisabledScope(Route == null))
                if (GUILayout.Button("Nhân bản")) DuplicateRoute();
            int u = Route != null ? UsersOf(routeId) : 0;
            using (new EditorGUI.DisabledScope(Route == null || u > 0))
                if (GUILayout.Button(new GUIContent("Xoá", u > 0 ? $"Có {u} người đang dùng tuyến này" : ""))) DeleteRoute();
        }
    }

    void UsersLine()
    {
        int n = UsersOf(routeId);
        if (n == 0) { EditorGUILayout.LabelField("Chưa ai dùng tuyến này.", EditorStyles.miniLabel); return; }
        var names = new List<string>();
        foreach (var p in Roster.people)
        {
            if (!p.legs.Exists(g => g.routes.Contains(routeId))) continue;
            names.Add(p.name);
            if (names.Count == 5) break;
        }
        EditorGUILayout.LabelField($"{n} người dùng: {string.Join(", ", names)}{(n > names.Count ? ", …" : "")}", EditorStyles.wordWrappedMiniLabel);
    }

    // ------------------------------------------------------------------ people
    bool rerouteFold;

    void RerouteGUI()
    {
        rerouteFold = EditorGUILayout.Foldout(rerouteFold, "Đổi tuyến khi kẹt", true);
        if (!rerouteFold) return;
        EditorGUI.BeginChangeCheck();
        bool on = EditorGUILayout.ToggleLeft("Cho phép đổi sang tuyến thay thế giữa đường", Roster.rerouteOn);
        float sec = EditorGUILayout.FloatField(new GUIContent("Nhanh hơn ít nhất (giây)", "Tính trên thời gian còn lại. Mỗi người lệch tới 30% quanh ngưỡng này để cả đoàn không đổi cùng lúc."), Roster.rerouteMinSec);
        float pct = EditorGUILayout.FloatField(new GUIContent("Và nhanh hơn ít nhất (%)", "Phải đạt cả ngưỡng giây lẫn ngưỡng phần trăm."), Roster.rerouteMinPct);
        float wait = EditorGUILayout.FloatField("Nghỉ giữa hai lần đổi (giây)", Roster.rerouteCooldown);
        int max = EditorGUILayout.IntField("Đổi tối đa mỗi chặng", Roster.rerouteMaxPerLeg);
        if (EditorGUI.EndChangeCheck())
            EditRoster("Sửa quy tắc đổi tuyến", () =>
            {
                Roster.rerouteOn = on;
                Roster.rerouteMinSec = Mathf.Max(0f, sec);
                Roster.rerouteMinPct = Mathf.Clamp(pct, 0f, 100f);
                Roster.rerouteCooldown = Mathf.Max(0f, wait);
                Roster.rerouteMaxPerLeg = Mathf.Max(0, max);
            });
    }

    void PeopleGUI()
    {
        RerouteGUI();
        EditorGUI.BeginChangeCheck();
        personSearch = EditorGUILayout.TextField("Tìm người", personSearch);
        var options = new string[groups.Length + 1];
        options[0] = "Tất cả nhóm";
        groups.CopyTo(options, 1);
        int cur = Mathf.Max(0, System.Array.IndexOf(groups, groupFilter) + 1);
        int pick = EditorGUILayout.Popup("Nhóm", cur, options);
        groupFilter = pick == 0 ? "" : groups[pick - 1];
        if (EditorGUI.EndChangeCheck()) { listDirty = true; RefreshLists(); }

        EditorGUILayout.LabelField($"Đang hiện {filtered.Count} / {Roster.people.Count} người", EditorStyles.miniLabel);
        peopleScroll = EditorGUILayout.BeginScrollView(peopleScroll, GUILayout.Height(ListH));
        int first = Mathf.Max(0, Mathf.FloorToInt(peopleScroll.y / RowH));
        int last = Mathf.Min(filtered.Count, first + Mathf.CeilToInt(ListH / RowH) + 1);
        GUILayout.Space(first * RowH);
        var rowStyle = new GUIStyle(EditorStyles.miniButton) { alignment = TextAnchor.MiddleLeft, fixedHeight = RowH - 1f };
        for (int k = first; k < last; k++)
        {
            int i = filtered[k];
            var p = Roster.people[i];
            bool on = GUILayout.Toggle(i == selectedPerson, $"{TrafficRosterTools.Clock(p.depart)}   {p.name}{(p.car ? "  (ô tô)" : "")}", rowStyle, GUILayout.Height(RowH - 1f));
            if (on && i != selectedPerson) SelectPerson(i);
        }
        GUILayout.Space(Mathf.Max(0, filtered.Count - last) * RowH);
        EditorGUILayout.EndScrollView();

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Thêm người"))
            {
                EditRoster("Thêm người", () =>
                {
                    Roster.people.Add(new RosterPerson { name = $"Người {Roster.people.Count + 1}", depart = Roster.StartClock, paint = 0.5f, shirt = 0.5f, helmet = 0.5f, roll = 0.5f, legs = new List<RosterLeg> { NewLeg() } });
                    selectedPerson = Roster.people.Count - 1;
                });
                GUIUtility.ExitGUI();
            }
            using (new EditorGUI.DisabledScope(Person == null))
            {
                if (GUILayout.Button("Nhân bản"))
                {
                    var src = Person;
                    EditRoster("Nhân bản người", () =>
                    {
                        var copy = JsonUtility.FromJson<RosterPerson>(JsonUtility.ToJson(src));
                        copy.name += " (bản sao)";
                        Roster.people.Add(copy);
                        selectedPerson = Roster.people.Count - 1;
                    });
                    GUIUtility.ExitGUI();
                }
                if (GUILayout.Button("Xoá"))
                {
                    EditRoster("Xoá người", () => { Roster.people.RemoveAt(selectedPerson); selectedPerson = -1; });
                    GUIUtility.ExitGUI();
                }
            }
        }
        EditorGUILayout.Space(6);
        var person = Person;
        if (person == null) EditorGUILayout.HelpBox("Chọn một người trong danh sách, hoặc bấm Thêm người.", MessageType.None);
        else PersonGUI(person);
        EditorGUILayout.Space(6);
        PoolGUI();
    }

    RosterLeg NewLeg()
    {
        var leg = new RosterLeg();
        if (Roster.routes.Count > 0) leg.routes.Add(Route != null ? routeId : Roster.routes[0].id);
        return leg;
    }

    static void Swatches(string label, Color[] colors, float[] weights, float value, System.Action<float> set)
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.Label(label, GUILayout.Width(EditorGUIUtility.labelWidth - 4f));
            int cur = IndexFromU(weights, value);
            for (int i = 0; i < colors.Length; i++)
            {
                var r = GUILayoutUtility.GetRect(20f, 18f, GUILayout.Width(20f));
                if (i == cur) EditorGUI.DrawRect(r, Color.white);
                EditorGUI.DrawRect(new Rect(r.x + 2f, r.y + 2f, r.width - 4f, r.height - 4f), colors[i]);
                if (GUI.Button(r, GUIContent.none, GUIStyle.none)) set(UFromIndex(weights, i));
            }
        }
    }

    static int IndexFromU(float[] w, float u)
    {
        float acc = 0f;
        for (int i = 0; i < w.Length; i++) if (u < (acc += w[i])) return i;
        return w.Length - 1;
    }

    static float UFromIndex(float[] w, int index)
    {
        float acc = 0f;
        for (int i = 0; i < index; i++) acc += w[i];
        return acc + w[index] * 0.5f;
    }

    void PersonGUI(RosterPerson p)
    {
        EditorGUI.BeginChangeCheck();
        string name = EditorGUILayout.DelayedTextField("Tên", p.name);
        string group = EditorGUILayout.DelayedTextField("Nhóm", p.group);
        int kind = EditorGUILayout.Popup("Loại xe", p.car ? 1 : 0, new[] { "Xe máy", "Ô tô" });
        string clock = EditorGUILayout.DelayedTextField("Giờ xuất phát", TrafficRosterTools.Clock(p.depart));
        if (EditorGUI.EndChangeCheck())
            EditRoster("Sửa người", () =>
            {
                p.name = name;
                p.group = group;
                p.car = kind == 1;
                if (TrafficRosterTools.TryClock(clock, out float t)) p.depart = t;
                else ShowNotification(new GUIContent("Giờ phải có dạng HH:MM:SS"));
            });
        if (p.car) Swatches("Màu xe", HanoiCars.Paints, HanoiCars.PaintWeights, p.paint, v => EditRoster("Đổi màu", () => p.paint = v));
        else
        {
            Swatches("Màu xe", HanoiMotos.Paints, HanoiMotos.PaintWeights, p.paint, v => EditRoster("Đổi màu", () => p.paint = v));
            Swatches("Màu áo", HanoiRiders.Shirts, HanoiRiders.ShirtWeights, p.shirt, v => EditRoster("Đổi màu", () => p.shirt = v));
            Swatches("Màu mũ", HanoiRiders.Helmets, HanoiRiders.HelmetWeights, p.helmet, v => EditRoster("Đổi màu", () => p.helmet = v));
        }
        EditorGUI.BeginChangeCheck();
        float roll = EditorGUILayout.Slider(new GUIContent("Độ nhanh riêng", "Trong khoảng chênh lệch của cửa sổ Hành vi giao thông: 0 chậm nhất, 1 nhanh nhất."), p.roll, 0f, 1f);
        float lat = p.car ? 0f : EditorGUILayout.Slider(new GUIContent("Vị trí trong làn", "-1 sát trái, 0 giữa, 1 sát phải."), p.lat, -1f, 1f);
        if (EditorGUI.EndChangeCheck()) EditRoster("Sửa người", () => { p.roll = roll; p.lat = lat; });

        EditorGUILayout.Space(4);
        EditorGUILayout.LabelField("Lịch trình", EditorStyles.boldLabel);
        if (Application.isPlaying && sys.SwitchesOf(p) >= 0) EditorGUILayout.LabelField($"Đã đổi tuyến {sys.SwitchesOf(p)} lần trong lần chạy này", EditorStyles.miniLabel);
        for (int k = 0; k < p.legs.Count; k++) LegGUI(p, k);
        if (GUILayout.Button("+ Thêm chặng"))
        {
            EditRoster("Thêm chặng", () => p.legs.Add(NewLeg()));
            GUIUtility.ExitGUI();
        }
    }

    RosterRoute RouteById(string id) => routeIndex.TryGetValue(id, out int i) && i < Roster.routes.Count ? Roster.routes[i] : null;

    void LegGUI(RosterPerson p, int k)
    {
        var leg = p.legs[k];
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"Chặng {k + 1}", EditorStyles.miniBoldLabel);
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(p.legs.Count < 2))
                    if (GUILayout.Button("×", GUILayout.Width(22f))) { EditRoster("Xoá chặng", () => p.legs.RemoveAt(k)); GUIUtility.ExitGUI(); }
            }
            for (int a = 0; a < leg.routes.Count; a++)
            {
                int slot = a;
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(a == 0 ? "Chính" : $"Thay {a}", GUILayout.Width(44f));
                    int cur = routeIndex.TryGetValue(leg.routes[a], out int ri) ? ri : -1;
                    EditorGUI.BeginChangeCheck();
                    int pick = EditorGUILayout.Popup(cur, routeLabels);
                    if (EditorGUI.EndChangeCheck() && pick >= 0) EditRoster("Đổi tuyến", () => leg.routes[slot] = Roster.routes[pick].id);
                    if (GUILayout.Button(new GUIContent("Xem", "Hiện tuyến này trên bản đồ"), GUILayout.Width(40f))) SelectRoute(leg.routes[a]);
                    using (new EditorGUI.DisabledScope(leg.routes.Count < 2))
                        if (GUILayout.Button("×", GUILayout.Width(22f))) { EditRoster("Bỏ tuyến", () => leg.routes.RemoveAt(slot)); GUIUtility.ExitGUI(); }
                }
                var r = RouteById(leg.routes[a]);
                if (r == null) EditorGUILayout.HelpBox("Tuyến này không còn trong thư viện.", MessageType.Error);
                else
                {
                    EditorGUILayout.LabelField(r.name, EditorStyles.wordWrappedMiniLabel);   // the popup cuts long names, and alternatives differ at the end
                    if (r.lanes == null) EditorGUILayout.HelpBox($"Tuyến \"{r.name}\" chưa nối được.", MessageType.Error);
                    else if (p.car && !TrafficRosterTools.CarFits(r, sys.net)) EditorGUILayout.HelpBox("Tuyến này có làn quá hẹp cho ô tô.", MessageType.Error);
                    var main = RouteById(leg.routes[0]);
                    if (a > 0 && main != null && !TrafficRosterTools.SameEnds(main, r)) EditorGUILayout.HelpBox("Tuyến thay thế phải cùng điểm đầu và điểm cuối với tuyến chính.", MessageType.Error);
                    else if (a > 0 && main != null && main.lanes != null && r.lanes != null && main.lanes.Length > 0 && r.lanes.Length > 0) SplitInfo(main, r);
                }
            }
            if (GUILayout.Button("+ Thêm tuyến thay thế", EditorStyles.miniButton))
            {
                EditRoster("Thêm tuyến thay thế", () => { if (Roster.routes.Count > 0) leg.routes.Add(leg.routes.Count > 0 ? leg.routes[0] : Roster.routes[0].id); });
                GUIUtility.ExitGUI();
            }
            if (k < p.legs.Count - 1)
            {
                EditorGUI.BeginChangeCheck();
                float dwell = EditorGUILayout.FloatField("Dừng cuối chặng (phút)", leg.dwellMin);
                if (EditorGUI.EndChangeCheck()) EditRoster("Sửa thời gian dừng", () => leg.dwellMin = Mathf.Max(0f, dwell));
                var end = leg.routes.Count > 0 ? RouteById(leg.routes[0]) : null;
                var next = p.legs[k + 1].routes.Count > 0 ? RouteById(p.legs[k + 1].routes[0]) : null;
                if (end != null && next != null && end.points.Count > 0 && next.points.Count > 0 && !TrafficRosterTools.SamePoint(end.points[end.points.Count - 1], next.points[0]))
                    EditorGUILayout.HelpBox("Chặng sau không bắt đầu ở nơi chặng này kết thúc: xe sẽ hiện ra ở chỗ khác.", MessageType.Warning);
            }
        }
    }

    static void SplitInfo(RosterRoute main, RosterRoute alt)
    {
        int n = TrafficRouter.Splits(main.lanes, alt.lanes).Count;
        bool atStart = main.lanes[0] != alt.lanes[0];
        if (n > 0) EditorGUILayout.LabelField($"Đổi được ở {n} chỗ giữa đường{(atStart ? ", và lúc xuất phát" : "")}.", EditorStyles.miniLabel);
        else if (atStart) EditorGUILayout.LabelField("Chỉ chọn được lúc xuất phát.", EditorStyles.miniLabel);
        else EditorGUILayout.HelpBox("Xe chưa đổi sang được tuyến này: hai tuyến không dùng chung một làn ngay trước chỗ tách, mà xe chưa biết chuyển làn.", MessageType.Warning);
    }

    // ------------------------------------------------------------------ pool
    void PoolGUI()
    {
        TrafficRosterTools.EstimatePeak(Roster, sys, out int bikes, out int cars);
        int haveB = Mathf.Max(Roster.poolBikes, sys.slots.FindAll(s => s.moto != null).Count), haveC = Mathf.Max(Roster.poolCars, sys.slots.FindAll(s => s.car != null).Count);
        EditorGUILayout.LabelField(new GUIContent("Số xe cùng lúc (ước tính)", "Tính cho lúc đường chưa tắc. Nếu đường tắc, số xe thực tế sẽ cao hơn."), EditorStyles.boldLabel);
        EditorGUILayout.LabelField($"Xe máy: đông nhất {bikes}, có sẵn {haveB}.  Ô tô: đông nhất {cars}, có sẵn {haveC}.", EditorStyles.wordWrappedMiniLabel);
        if (bikes <= haveB && cars <= haveC) return;
        EditorGUILayout.HelpBox("Không đủ xe: những người đến lượt sau sẽ phải chờ có xe trống mới xuất phát. Xe thêm vào được tạo lúc bấm Play, không lưu vào scene.", MessageType.Warning);
        using (new EditorGUI.DisabledScope(Application.isPlaying))
            if (GUILayout.Button($"Tăng lên {Mathf.Max(haveB, Mathf.CeilToInt(bikes * 1.15f) + 4)} xe máy, {Mathf.Max(haveC, Mathf.CeilToInt(cars * 1.15f) + 2)} ô tô"))
            {
                int b = Mathf.Max(haveB, Mathf.CeilToInt(bikes * 1.15f) + 4), c = Mathf.Max(haveC, Mathf.CeilToInt(cars * 1.15f) + 2);
                EditRoster("Tăng pool", () => { Roster.poolBikes = b; Roster.poolCars = c; });
                GUIUtility.ExitGUI();
            }
    }

    // ------------------------------------------------------------------ test generator
    void GenGUI()
    {
        EditorGUILayout.HelpBox("Chỉ để tạo tải khi test. Người được tạo ra là người bình thường, sửa được từng người ở thẻ Người.", MessageType.None);
        gen.group = EditorGUILayout.TextField("Tên nhóm", gen.group);
        gen.count = Mathf.Max(1, EditorGUILayout.IntField("Số người", gen.count));
        gen.seed = EditorGUILayout.IntField("Seed", gen.seed);
        ClockField("Từ giờ", ref gen.fromClock);
        ClockField("Đến giờ", ref gen.toClock);
        gen.peak = GUILayout.Toolbar(gen.peak ? 1 : 0, new[] { "Đều", "Có đỉnh" }) == 1;
        if (gen.peak)
        {
            ClockField("Đỉnh lúc", ref gen.peakClock);
            gen.sigmaMin = Mathf.Max(0.5f, EditorGUILayout.FloatField("Độ rộng đỉnh (phút)", gen.sigmaMin));
            gen.flatShare = EditorGUILayout.Slider("Phần rải đều", gen.flatShare, 0f, 1f);
        }
        gen.carShare = EditorGUILayout.Slider("Tỷ lệ ô tô", gen.carShare, 0f, 1f);
        gen.addAlternatives = EditorGUILayout.ToggleLeft("Thêm các tuyến cùng đầu cuối làm tuyến thay thế", gen.addAlternatives);
        for (int k = 0; k < gen.legs.Count && k < genScroll.Length; k++) GenLegGUI(k);
        using (new EditorGUILayout.HorizontalScope())
        {
            using (new EditorGUI.DisabledScope(gen.legs.Count >= genScroll.Length))
                if (GUILayout.Button("+ Thêm chặng")) gen.legs.Add(new TrafficRosterTools.GenLeg());
            using (new EditorGUI.DisabledScope(gen.legs.Count < 2))
                if (GUILayout.Button("Bớt chặng")) gen.legs.RemoveAt(gen.legs.Count - 1);
        }
        EditorGUILayout.Space(4);
        if (GUILayout.Button($"Tạo {gen.count} người"))
        {
            EditRoster("Sinh người test", () => TrafficRosterTools.Generate(Roster, sys.net, gen, out genMessage));
            GUIUtility.ExitGUI();
        }
        if (genMessage.Length > 0) EditorGUILayout.HelpBox(genMessage, MessageType.Info);
        EditorGUILayout.Space(6);
        using (new EditorGUILayout.HorizontalScope())
        {
            string g = groupFilter.Length > 0 ? groupFilter : gen.group;
            int n = Roster.people.FindAll(p => p.group == g).Count;
            GUILayout.Label($"Nhóm \"{g}\": {n} người", EditorStyles.miniLabel);
            using (new EditorGUI.DisabledScope(n == 0))
                if (GUILayout.Button("Xoá cả nhóm", GUILayout.Width(100f)))
                {
                    EditRoster("Xoá nhóm", () => { TrafficRosterTools.DeleteGroup(Roster, g); selectedPerson = -1; });
                    GUIUtility.ExitGUI();
                }
        }
        EditorGUILayout.Space(6);
        PoolGUI();
    }

    static void ClockField(string label, ref float value)
    {
        string text = EditorGUILayout.DelayedTextField(label, TrafficRosterTools.Clock(value));
        if (TrafficRosterTools.TryClock(text, out float t)) value = t;
    }

    void GenLegGUI(int k)
    {
        var leg = gen.legs[k];
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            EditorGUILayout.LabelField($"Chặng {k + 1}: đã chọn {leg.routes.Count} tuyến", EditorStyles.miniBoldLabel);
            genFilter[k] = EditorGUILayout.TextField("Lọc tên tuyến", genFilter[k] ?? "");
            string needle = genFilter[k].Trim();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Chọn hết tuyến đang lọc", EditorStyles.miniButton))
                    foreach (var r in Roster.routes) if (Match(r, needle) && !leg.routes.Contains(r.id)) leg.routes.Add(r.id);
                if (GUILayout.Button("Bỏ chọn tất cả", EditorStyles.miniButton)) leg.routes.Clear();
            }
            genScroll[k] = EditorGUILayout.BeginScrollView(genScroll[k], GUILayout.Height(120f));
            foreach (var r in Roster.routes)
            {
                if (!Match(r, needle)) continue;
                bool on = leg.routes.Contains(r.id);
                if (EditorGUILayout.ToggleLeft(r.name, on) != on)
                {
                    if (on) leg.routes.Remove(r.id); else leg.routes.Add(r.id);
                }
            }
            EditorGUILayout.EndScrollView();
            if (k < gen.legs.Count - 1)
            {
                leg.dwellMin = Mathf.Max(0f, EditorGUILayout.FloatField("Dừng ít nhất (phút)", leg.dwellMin));
                leg.dwellMax = Mathf.Max(leg.dwellMin, EditorGUILayout.FloatField("Dừng nhiều nhất (phút)", leg.dwellMax));
            }
        }
    }

    static bool Match(RosterRoute r, string needle) => needle.Length == 0 || r.name.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0;
}
