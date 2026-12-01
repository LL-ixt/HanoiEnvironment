using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Plan GAME step 3: window Hanoi/Traffic/Hành vi trò chơi for the game-theory layer (Runtime/TrafficGame.cs) of the open
/// traffic scene: every parameter (live in play mode), the level mix, a two-vehicle demo, live counters per level, CSV export
/// of every junction approach. While it is open and the game runs, the Scene view shows per vehicle a disc in the colour of
/// its level and, near a junction, what it decided and believes (P(rival goes), commitment, hesitation) with a line to its rival.
/// Values changed in play mode are lost when play mode ends (as for any component); change them outside play mode to keep them.
/// </summary>
public class TrafficGameWindow : EditorWindow
{
    [MenuItem("Hanoi/Traffic/Hành vi trò chơi (game theory)", priority = 30)]
    static void Open() => GetWindow<TrafficGameWindow>("Hành vi trò chơi");

    TrafficSystem sys;
    SerializedObject so;
    Vector2 scroll;
    int pairA = 1, pairB = 2, pairKindB;
    bool pairOnly = true;
    double nextRepaint;
    static bool labels = true;
    static TrafficGameWindow open;
    string lastCsv;

    void OnEnable() { open = this; SceneView.duringSceneGui += OnScene; }
    void OnDisable() { if (open == this) open = null; SceneView.duringSceneGui -= OnScene; }

    void Update()
    {
        if (!Application.isPlaying) return;
        double now = EditorApplication.timeSinceStartup;
        if (now < nextRepaint) return;
        nextRepaint = now + 0.25;
        Repaint();
        if (labels && sys != null && sys.gameOn) SceneView.RepaintAll();
    }

    void Find()
    {
        if (sys == null) { sys = FindAnyObjectByType<TrafficSystem>(); so = null; }
        if (sys != null && (so == null || so.targetObject != sys)) so = new SerializedObject(sys);
    }

    static GUIContent L(string text, string tip = null) => new GUIContent(text, tip);

    void Prop(string name, string label, string tip = null)
    {
        var p = so.FindProperty(name);
        if (p != null) EditorGUILayout.PropertyField(p, L(label, tip), true);
    }

    void OnGUI()
    {
        Find();
        if (sys == null)
        {
            EditorGUILayout.HelpBox("Không có TrafficSystem trong các scene đang mở. Mở khu thí nghiệm ngã tư (Areas/xroad) hoặc một khu khác.", MessageType.Info);
            if (!Application.isPlaying && GUILayout.Button("Mở khu ngã tư thí nghiệm (xroad)")) TrafficBuilder.OpenArea("xroad");
            return;
        }
        so.Update();
        scroll = EditorGUILayout.BeginScrollView(scroll);

        EditorGUI.BeginChangeCheck();
        Prop("gameOn", "Bật mô hình trò chơi", "Tắt = traffic bình thường (y như bản release).");
        bool retint = EditorGUI.EndChangeCheck();
        if (Application.isPlaying) EditorGUILayout.HelpBox("Đang Play: chỉnh có hiệu lực ngay, nhưng sẽ mất khi thoát Play.", MessageType.None);

        Section("Quần thể (Level-k / Cognitive Hierarchy)");
        Prop("gameModel", "Mô hình niềm tin", "LevelK: Lk tin đối thủ là L(k-1). CognitiveHierarchy: Lk tin đối thủ phân bố Poisson(τ) trên 0..k-1.");
        Prop("gameTau", "τ (bậc nhận thức TB)", "Phân bố Poisson của bậc trong quần thể; Camerer: 1.5–2.2.");
        Prop("levelShares", "Tỉ lệ ép tay L0..L3", "Để trống (size 0) hoặc toàn 0 = dùng Poisson(τ).");
        so.ApplyModifiedProperties();
        LevelBars(sys.LevelWeights());

        Section("Quyết định ở ngã tư (trò Chicken)");
        Prop("payoffGain", "G: lợi khi đi trước (s)");
        Prop("payoffDelay", "D: mất khi nhường (s)");
        Prop("payoffCrash", "C: chi phí va chạm (s)");
        so.ApplyModifiedProperties();
        EditorGUILayout.LabelField($"→ đi khi P(đối thủ đi) < (G+D)/(G+C) = {sys.GoThreshold:F3}", EditorStyles.miniBoldLabel);
        Prop("criticalGap", "Khoảng tới hạn (s)", "Hai xe tới cách nhau hơn mức này: xe tới trước đi, không có trò chơi.");
        Prop("gameLook", "Bắt đầu cân nhắc trước vạch (s)");

        Section("Niềm tin Bayes");
        Prop("bayesOn", "Cập nhật Bayes");
        Prop("bayesRate", "Tốc độ học (s / 1 lần bằng chứng)");
        Prop("bayesPriorMix", "Trộn đều vào prior");
        Prop("bayesNoise", "Nhiễu quan sát gia tốc (m/s²)");

        Section("Chìa đầu xe (cam kết không đảo ngược)");
        Prop("commitOn", "L2+ chìa đầu / cam kết sớm");
        Prop("commitTime", "Cam kết trước vạch (s)");
        Prop("noseIn", "Chìa đầu qua vạch (m)");
        Prop("commitSeen", "Thời gian để người khác thấy cam kết (s)");

        Section("Leader ⇄ Follower");
        Prop("switchCostOn", "Chi phí chuyển trạng thái");
        Prop("switchCost", "Do dự mỗi lần đổi ý (s)");
        Prop("patienceSpread", "Độ lệch kiên nhẫn giữa người");

        Section("Ảo giác vận tốc–kích thước (tạt đầu xe lớn)");
        Prop("bigShare", "Tỉ lệ xe lớn trong số ô tô", "Xe lớn = ô tô phóng to (~8 m), tăng tốc/phanh 60 %, phanh gấp tối đa 5 m/s².");
        Prop("gapRuleOn", "Xe máy ước lượng TTC trước khi lách", "Không lách vào trước xe đang áp sát nếu TTC cảm nhận ngắn hơn mức chấp nhận.");
        Prop("acceptCalm", "TTC chấp nhận: người thận trọng (s)");
        Prop("acceptBold", "TTC chấp nhận: người liều (s)");
        Prop("illusionK", "k ảo giác", "Tốc độ giãn nở cảm nhận × (cỡ xe máy / cỡ xe)^k: xe càng to càng tưởng chậm. 0 = nhìn đúng.");
        Prop("cutDanger", "Tạt đầu nguy hiểm khi TTC thật dưới (s)");
        so.ApplyModifiedProperties();
        EditorGUILayout.LabelField($"→ TTC cảm nhận / thật: ô tô ×{sys.IllusionCar:F2}, xe lớn ×{sys.IllusionBig:F2}", EditorStyles.miniBoldLabel);

        Section("Vượt đèn đỏ: chiến lược + quy chuẩn miêu tả");
        Prop("redLightOn", "Bật (khu có đèn, ví dụ xroad_sig)");
        Prop("violShare", "Tỉ lệ người vượt đèn (chiến lược)");
        Prop("violRate", "Người vượt: xác suất đi mỗi giây");
        Prop("baseRedRate", "Người tuân thủ: xác suất tự phát mỗi giây");
        Prop("normsOn", "Quy chuẩn miêu tả (theo đám đông)", "Mô hình ngưỡng Granovetter: đi khi tỉ lệ người đang vượt quanh mình ≥ ngưỡng của mình.");
        Prop("normRadius", "Bán kính nhìn đám đông (m)");
        Prop("normThreshold", "Khoảng ngưỡng (min, max)");
        Prop("normMinSeen", "Tối thiểu số người cùng gặp đèn đỏ");

        Section("Tiến hóa chiến lược (EGT, replicator)");
        Prop("egtFine", "Phạt vượt đèn (s quy đổi)");
        Prop("egtCatch", "Xác suất bị bắt");
        Prop("egtNearMiss", "Chi phí mỗi lần suýt va chạm (s)", "Phanh gấp hoặc PET dưới ngưỡng.");
        Prop("egtEta", "Tốc độ học η (1/s chi phí)");
        Prop("egtMutation", "Đột biến");
        Prop("egtGenerations", "Số thế hệ");
        Prop("egtMinutes", "Phút mô phỏng mỗi thế hệ");
        so.ApplyModifiedProperties();
        EvolutionPanel();

        Section("Hiển thị / đo");
        EditorGUI.BeginChangeCheck();
        Prop("gameColors", "Tô màu xe + mũ theo bậc");
        retint |= EditorGUI.EndChangeCheck();
        labels = EditorGUILayout.Toggle(L("Nhãn trên Scene view", "Vòng màu theo bậc, quyết định, P(đối thủ đi), đường tới đối thủ."), labels);
        Prop("petSerious", "PET nguy hiểm dưới (s)", "Post-encroachment time: từ lúc xe trước rời vùng xung đột tới lúc xe sau vào.");
        so.ApplyModifiedProperties();
        if (retint && Application.isPlaying) sys.GameRetint();

        if (Application.isPlaying) PlayControls();
        else EditorGUILayout.HelpBox("Bấm Play để chạy; thống kê và nút thả cặp xe hiện ở đây khi đang Play.", MessageType.Info);

        EditorGUILayout.EndScrollView();
    }

    static void Section(string title)
    {
        EditorGUILayout.Space(6);
        EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
    }

    static void LevelBars(float[] w)
    {
        var r = GUILayoutUtility.GetRect(10, 22, GUILayout.ExpandWidth(true));
        float x = r.x;
        for (int k = 0; k < w.Length; k++)
        {
            float wk = r.width * w[k];
            var rk = new Rect(x, r.y, wk, r.height);
            EditorGUI.DrawRect(rk, TrafficSystem.LevelColors[k]);
            if (wk > 34) GUI.Label(rk, $" L{k} {w[k] * 100f:F0}%", EditorStyles.whiteMiniLabel);
            x += wk;
        }
    }

    void PlayControls()
    {
        Section("Thả cặp xe (demo)");
        var names = TrafficSystem.LevelNames;
        using (new EditorGUILayout.HorizontalScope())
        {
            pairA = EditorGUILayout.Popup("Xe A", pairA, names);
            pairB = EditorGUILayout.Popup("Xe B", pairB, names);
        }
        pairKindB = EditorGUILayout.Popup(L("Loại xe B", "Ô tô / xe lớn: thử tạt đầu xe lớn với k ảo giác."), pairKindB, new[] { "Xe máy", "Ô tô", "Xe lớn" });
        pairOnly = EditorGUILayout.Toggle(L("Xoá traffic khác", "Chỉ còn hai xe này (traffic ngẫu nhiên tắt cho tới khi bấm Traffic ngẫu nhiên)."), pairOnly);
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Thả cặp xe"))
            {
                if (pairOnly) { if (sys.targetCount > 0) savedCount = sys.targetCount; sys.targetCount = 0; sys.Init(); }
                if (!sys.SpawnPair(pairA, pairB, out _, out _, kindB: pairKindB)) Debug.LogWarning("[Game] khu này không có hai làn vuông góc đi thẳng cắt nhau, hoặc hết xe trống");
            }
            if (GUILayout.Button("Traffic ngẫu nhiên"))
            {
                if (sys.targetCount == 0) sys.targetCount = savedCount;
                sys.Restart();
            }
        }

        Section("Thống kê (từ lần khởi động traffic)");
        var g = sys.gameStats;
        EditorGUILayout.LabelField($"Lượt vào ngã tư {g.approaches}, có tranh chấp {g.contested}: thắng {g.wentFirst} / nhường {g.yielded}");
        EditorGUILayout.LabelField($"Deadlock {g.deadlocks}, phanh gấp {g.emergencies}, đổi ý {g.flips}, tê liệt (≥3 lần đổi) {g.paralysis}, hết kiên nhẫn chen {g.forced}");
        EditorGUILayout.LabelField($"PET < {sys.petSerious:F1} s: {g.petSerious}/{g.entries}" + (g.entries > 0 ? $", PET TB {g.petSum / g.entries:F2} s" : "") +
                                   $", chạm nhau trong ngã tư {sys.stats.contactsLink} khung hình");
        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.Label("", GUILayout.Width(16));
            foreach (var h in new[] { "Bậc", "Xe", "Lượt", "Thắng %", "Chờ TB", "Phanh gấp", "PET nguy" })
                GUILayout.Label(h, EditorStyles.miniBoldLabel, GUILayout.Width(62));
        }
        for (int k = 0; k <= TrafficSystem.MaxLevel; k++)
            using (new EditorGUILayout.HorizontalScope())
            {
                var r = GUILayoutUtility.GetRect(12, 12, GUILayout.Width(12));
                EditorGUI.DrawRect(new Rect(r.x, r.y + 3, 10, 10), TrafficSystem.LevelColors[k]);
                int con = g.wonBy[k] + g.yieldedBy[k];
                Cell($"L{k}");
                Cell(g.spawnedBy[k].ToString());
                Cell(g.approachesBy[k].ToString());
                Cell(con > 0 ? $"{100f * g.wonBy[k] / con:F0}%" : "—");
                Cell(g.approachesBy[k] > 0 ? $"{g.waitBy[k] / g.approachesBy[k]:F1} s" : "—");
                Cell(g.emergBy[k].ToString());
                Cell(g.petSeriousBy[k].ToString());
            }
        string Rate(int n, double s) => s > 60 ? $"{n / (s / 3600.0):F1}/giờ" : "—";
        EditorGUILayout.LabelField($"Tạt đầu ô tô {g.cutCar} ({Rate(g.cutCar, g.carTime)}, nguy hiểm {g.cutCarDanger}), " +
                                   $"xe lớn {g.cutBig} ({Rate(g.cutBig, g.bigTime)}, nguy hiểm {g.cutBigDanger}); xe lớn đã ra {g.bigSpawned}");
        if (sys.redLightOn)
            EditorGUILayout.LabelField($"Vượt đèn đỏ: {g.redRunsSpont} tự phát + {g.redRunsSocial} theo đám đông " +
                                       $"(người tuân thủ {g.redRunsBy[0]}, người vượt {g.redRunsBy[1]}); người vượt đã ra {g.violSpawned}");
        EditorGUILayout.LabelField($"Traffic: đang chạy {sys.ActiveCount}, đã ra khỏi map {sys.stats.finished}, tốc độ TB {sys.stats.AvgKmh:F1} km/h" +
                                   (sys.measure ? "" : " (đo chạm nhau tắt trong Play: bật 'measure' trên TrafficSystem)"), EditorStyles.miniLabel);

        Section("Xuất dữ liệu");
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button($"Xuất CSV sự kiện ({g.events.Count} dòng)"))
            {
                string dir = Path.GetFullPath(Path.Combine(HanoiSetup.ProjectDir, "../Unity_logs/game"));
                Directory.CreateDirectory(dir);
                lastCsv = Path.Combine(dir, $"events_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
                File.WriteAllText(lastCsv, sys.EventsCsv(), new UTF8Encoding(false));
                Debug.Log("[Game] " + lastCsv);
            }
            if (lastCsv != null && GUILayout.Button("Mở thư mục", GUILayout.Width(90))) EditorUtility.RevealInFinder(lastCsv);
        }
    }

    int savedCount = 40;

    // ------------------------------------------------------------------ evolution
    GameEvolution.Mode egtMode;
    GameEvolution.Result egt;
    static readonly Color[] RedColors = { new Color(0.2f, 0.75f, 0.35f), new Color(0.92f, 0.12f, 0.08f) };

    void EvolutionPanel()
    {
        egtMode = (GameEvolution.Mode)EditorGUILayout.Popup("Chế độ", (int)egtMode, new[] { "Tuân thủ / vượt đèn (khu có đèn)", "L0..L3 (ngã tư)" });
        using (new EditorGUI.DisabledScope(Application.isPlaying))
            if (GUILayout.Button(Application.isPlaying ? "Thoát Play để chạy tiến hóa" : $"Chạy {sys.egtGenerations} thế hệ × {sys.egtMinutes:F0} phút"))
                RunEvolution();
        if (egt == null) return;
        var colors = egt.mode == GameEvolution.Mode.RedLight ? RedColors : TrafficSystem.LevelColors;
        var r = GUILayoutUtility.GetRect(10, 130, GUILayout.ExpandWidth(true));
        EditorGUI.DrawRect(r, new Color(0.13f, 0.13f, 0.15f));
        for (int q = 1; q < 4; q++) EditorGUI.DrawRect(new Rect(r.x, r.y + r.height * q / 4f, r.width, 1), new Color(1, 1, 1, 0.08f));
        int n = egt.shares.Count;
        if (n >= 2 && Event.current.type == EventType.Repaint)
            for (int i = 0; i < egt.names.Length; i++)
            {
                var pts = new Vector3[n];
                for (int gen = 0; gen < n; gen++)
                    pts[gen] = new Vector3(r.x + r.width * gen / (n - 1f), r.yMax - r.height * egt.shares[gen][i], 0f);
                Handles.color = colors[i];
                Handles.DrawAAPolyLine(2.5f, pts);
            }
        using (new EditorGUILayout.HorizontalScope())
            for (int i = 0; i < egt.names.Length; i++)
            {
                var c = GUILayoutUtility.GetRect(10, 12, GUILayout.Width(10));
                EditorGUI.DrawRect(new Rect(c.x, c.y + 3, 10, 10), colors[i]);
                GUILayout.Label($"{egt.names[i]} {egt.shares[0][i] * 100f:F0}% → {egt.shares[n - 1][i] * 100f:F0}%", GUILayout.ExpandWidth(false));
            }
        if (GUILayout.Button("Lưu CSV tiến hóa"))
        {
            string dir = Path.GetFullPath(Path.Combine(HanoiSetup.ProjectDir, "../Unity_logs/game"));
            Directory.CreateDirectory(dir);
            lastCsv = Path.Combine(dir, $"evolution_{egt.mode}_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            File.WriteAllText(lastCsv, GameEvolution.Csv(egt), new UTF8Encoding(false));
            Debug.Log("[Game] " + lastCsv);
        }
    }

    /// Runs the generations on the open traffic scene, then puts the open scenes back as they were (the simulation moves the
    /// vehicles and overwrites the traffic state).
    void RunEvolution()
    {
        if (!UnityEditor.SceneManagement.EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        var setup = UnityEditor.SceneManagement.EditorSceneManager.GetSceneManagerSetup();
        int gens = sys.egtGenerations;
        bool cancelled = false;
        try
        {
            egt = GameEvolution.Run(sys, egtMode, gens, sys.egtMinutes, 100,
                gen => !(cancelled = EditorUtility.DisplayCancelableProgressBar("Tiến hóa chiến lược", $"Thế hệ {gen + 1}/{gens}", (float)gen / gens)));
        }
        finally
        {
            EditorUtility.ClearProgressBar();
            // reopen from disk (drops the simulated state), in the same order, loaded or not, same active scene
            for (int i = 0; i < setup.Length; i++)
            {
                var mode = i == 0 ? UnityEditor.SceneManagement.OpenSceneMode.Single
                         : setup[i].isLoaded ? UnityEditor.SceneManagement.OpenSceneMode.Additive : UnityEditor.SceneManagement.OpenSceneMode.AdditiveWithoutLoading;
                var sc = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(setup[i].path, mode);
                if (setup[i].isActive) UnityEngine.SceneManagement.SceneManager.SetActiveScene(sc);
            }
            sys = null;
            so = null;
        }
        if (cancelled) Debug.Log("[Game] tiến hóa dừng giữa chừng");
    }

    static void Cell(string s) => GUILayout.Label(s, GUILayout.Width(62));

    // ------------------------------------------------------------------ Scene view
    static GUIStyle tag;

    void OnScene(SceneView sv)
    {
        if (!labels || !Application.isPlaying || sys == null || !sys.gameOn) return;
        if (tag == null)
        {
            tag = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, fontSize = 10, padding = new RectOffset(3, 3, 1, 1) };
            tag.normal.background = Texture2D.whiteTexture;
        }
        var cam = sv.camera;
        for (int i = 0; i < sys.PoolSize; i++)
        {
            if (!sys.GameStateOf(i, out var g)) continue;
            var c = TrafficSystem.LevelColors[Mathf.Clamp(g.level, 0, 3)];
            Handles.color = new Color(c.r, c.g, c.b, 0.85f);
            Handles.DrawSolidDisc(g.pos + Vector3.up * 0.06f, Vector3.up, 0.8f);
            if (g.committed) { Handles.color = Color.white; Handles.DrawWireDisc(g.pos + Vector3.up * 0.08f, Vector3.up, 1.15f, 3f); }
            if (g.runningRed)
            {
                Handles.color = new Color(1f, 0.1f, 0.1f, 0.9f);
                Handles.DrawWireDisc(g.pos + Vector3.up * 0.1f, Vector3.up, 1.5f, 4f);
                Handles.Label(g.pos + Vector3.up * 3.4f, "VƯỢT ĐỎ", EditorStyles.boldLabel);
            }
            if (!g.inGame) continue;
            if ((g.pos - cam.transform.position).sqrMagnitude > 90f * 90f) continue;
            if (g.hasRival)
            {
                Handles.color = new Color(1f, 1f, 1f, 0.6f);
                Handles.DrawDottedLine(g.pos + Vector3.up * 1.2f, g.rivalPos + Vector3.up * 1.2f, 3f);
            }
            var sb = new StringBuilder($"L{g.level} ");
            sb.Append(g.going ? "ĐI" : "NHƯỜNG");
            if (g.pGo >= 0f) sb.Append($"  P(đi) {g.pGo:F2}");
            if (g.nose) sb.Append("  chìa đầu");
            if (g.hesitate > 0f) sb.Append("  do dự");
            if (g.wait > 0.5f) sb.Append($"  chờ {g.wait:F0}s");
            var bg = GUI.backgroundColor;
            GUI.backgroundColor = new Color(c.r * 0.5f, c.g * 0.5f, c.b * 0.5f, 0.85f);
            tag.normal.textColor = Color.white;
            Handles.Label(g.pos + Vector3.up * 2.4f, sb.ToString(), tag);
            GUI.backgroundColor = bg;
        }
    }
}
