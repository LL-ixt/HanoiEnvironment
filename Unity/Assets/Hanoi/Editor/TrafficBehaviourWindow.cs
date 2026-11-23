using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Plan TB: window "Hanoi/Traffic/Hành vi xe": sliders for how motorbikes and cars drive (TrafficProfile),
/// the density and the presets (Assets/Hanoi/Traffic/Presets). Edits the TrafficSystem of the open scene: in edit mode
/// they are saved with the scene, in play mode they act at once and "Giữ thay đổi" carries them over the end of play.
/// </summary>
public class TrafficBehaviourWindow : EditorWindow
{
    const string KeepKey = "Hanoi.TrafficBehaviour.keep";
    static readonly string[] Tabs = { "Xe máy", "Ô tô" };
    const int DenseCount = 40;     // measured (TrafficBuilder.RunPresets and tuning runs): from about here rare contacts appear, whatever the profile

    TrafficSystem sys;
    SerializedObject so;
    TrafficPreset[] presets = new TrafficPreset[0];
    [SerializeField] int presetIdx, tab;    // survive the domain reload of entering play mode
    string newName = "";
    Vector2 scroll;
    // TB2: the vehicle whose State is shown (index in the pool, valid while sys.generation == pickedGen)
    int picked = -1, pickedGen;
    bool pickMode, follow = true;
    double lastFollow;
    const float ObstacleRange = 30f;    // m: something nearer than this counts as "obstacle ahead"

    [MenuItem("Hanoi/Traffic/Hành vi xe", priority = 20)]
    public static void OpenMenu() => Open();

    public static TrafficBehaviourWindow Open()
    {
        var w = GetWindow<TrafficBehaviourWindow>("Hành vi giao thông");
        w.minSize = new Vector2(420f, 560f);
        return w;
    }

    void OnEnable()
    {
        ReloadPresets();
        SceneView.duringSceneGui += OnScene;
        EditorApplication.update += FollowPicked;
    }

    void OnDisable()
    {
        SceneView.duringSceneGui -= OnScene;
        EditorApplication.update -= FollowPicked;
    }

    void OnProjectChange() { ReloadPresets(); Repaint(); }
    void OnInspectorUpdate() { if (Application.isPlaying) Repaint(); }

    void ReloadPresets()
    {
        presets = AssetDatabase.IsValidFolder(TrafficBuilder.PresetDir) ? TrafficBuilder.LoadPresets() : new TrafficPreset[0];
        presetIdx = Mathf.Clamp(presetIdx, 0, Mathf.Max(0, presets.Length - 1));
    }

    // ------------------------------------------------------------------ actions
    void Changed()
    {
        so?.Update();
        if (!Application.isPlaying) EditorSceneManager.MarkSceneDirty(sys.gameObject.scene);
    }

    public void SelectTab(int i) { tab = i; Repaint(); }

    /// Finds the system of the open scene (null if there is none).
    TrafficSystem FindSystem()
    {
        if (sys == null) sys = FindAnyObjectByType<TrafficSystem>();
        return sys;
    }

    public void ApplyPreset(string name)
    {
        ReloadPresets();
        int i = System.Array.FindIndex(presets, p => p.name == name);
        if (i >= 0 && FindSystem() != null) ApplyPreset(i);
    }

    void ApplyPreset(int i)
    {
        Undo.RecordObject(sys, "Traffic preset");
        presets[i].ApplyTo(sys);
        presetIdx = i;
        Changed();
    }

    void ResetDefaults()
    {
        Undo.RecordObject(sys, "Traffic defaults");
        var d = CreateInstance<TrafficPreset>();
        d.ApplyTo(sys);
        DestroyImmediate(d);
        Changed();
    }

    void OverwritePreset(TrafficPreset p)
    {
        if (!EditorUtility.DisplayDialog("Lưu đè preset", $"Ghi các giá trị hiện tại vào preset \"{p.name}\"?", "Lưu đè", "Thôi")) return;
        p.CaptureFrom(sys);
        EditorUtility.SetDirty(p);
        AssetDatabase.SaveAssets();
    }

    void SaveNewPreset()
    {
        string name = newName.Trim();
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c.ToString(), "");
        if (name.Length == 0) return;
        TrafficBuilder.EnsurePresets();
        var p = CreateInstance<TrafficPreset>();
        p.CaptureFrom(sys);
        AssetDatabase.CreateAsset(p, AssetDatabase.GenerateUniqueAssetPath($"{TrafficBuilder.PresetDir}/{name}.asset"));
        AssetDatabase.SaveAssets();
        ReloadPresets();
        presetIdx = System.Array.IndexOf(presets, p);
        newName = "";
    }

    /// Play mode: remember the current values, written into the scene's TrafficSystem when play ends.
    public void KeepAfterPlay()
    {
        if (FindSystem() == null) return;
        var p = CreateInstance<TrafficPreset>();
        p.CaptureFrom(sys);
        SessionState.SetString(KeepKey, JsonUtility.ToJson(p));
        DestroyImmediate(p);
        ShowNotification(new GUIContent("Sẽ giữ các giá trị này khi thoát Play"));
    }

    [InitializeOnLoadMethod]
    static void HookPlayMode() => EditorApplication.playModeStateChanged += state =>
    {
        if (state != PlayModeStateChange.EnteredEditMode) return;
        string json = SessionState.GetString(KeepKey, "");
        if (json.Length == 0) return;
        SessionState.EraseString(KeepKey);
        var s = FindAnyObjectByType<TrafficSystem>();
        if (s == null) return;
        var p = CreateInstance<TrafficPreset>();
        JsonUtility.FromJsonOverwrite(json, p);
        Undo.RecordObject(s, "Keep traffic behaviour");
        p.ApplyTo(s);
        DestroyImmediate(p);
        EditorSceneManager.MarkSceneDirty(s.gameObject.scene);
        Debug.Log("[TB] đã giữ các giá trị lúc Play vào scene Traffic (nhớ Ctrl+S để lưu scene)");
    };

    // ------------------------------------------------------------------ TB2: pick a vehicle, show its State
    bool PickedInfo(out TrafficSystem.VehicleInfo info)
    {
        info = default;
        return sys != null && Application.isPlaying && picked >= 0 && pickedGen == sys.generation && sys.GetInfo(picked, out info);
    }

    public void Pick(int i, bool focus = true)
    {
        if (FindSystem() == null) return;
        picked = i;
        pickedGen = sys.generation;
        pickMode = false;
        if (focus && PickedInfo(out var info) && SceneView.lastActiveSceneView != null)
        {
            var sv = SceneView.lastActiveSceneView;
            sv.LookAt(info.pos, sv.rotation, 30f);
        }
        Repaint();
    }

    /// Scene view: click in pick mode selects the vehicle nearest to the ray; the selected one is ringed, with a line to what holds it back.
    void OnScene(SceneView sv)
    {
        if (sys == null || !Application.isPlaying) return;
        var e = Event.current;
        if (pickMode)
        {
            if (e.type == EventType.Layout) HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape) { pickMode = false; e.Use(); Repaint(); }
            else if (e.type == EventType.MouseDown && e.button == 0 && !e.alt)
            {
                int i = sys.PickVehicle(HandleUtility.GUIPointToWorldRay(e.mousePosition), 3f);
                if (i >= 0) Pick(i);
                e.Use();
            }
        }
        if (e.type != EventType.Repaint || !PickedInfo(out var info)) return;
        Handles.color = new Color(1f, 0.85f, 0.1f);
        Handles.DrawWireDisc(info.pos, Vector3.up, info.car ? 2.2f : 1.2f, 3f);
        Handles.DrawLine(info.pos, info.pos + Vector3.up * 6f, 2f);
        Handles.Label(info.pos + Vector3.up * 6.5f, $"{info.speed * 3.6f:F0} km/h");
        if (info.leadKind != 0)
        {
            Handles.color = info.leadKind == 1 ? Color.red : info.leadKind == 3 ? new Color(1f, 0.5f, 0f) : info.leadKind == 4 ? Color.magenta : Color.cyan;
            Handles.DrawLine(info.pos + Vector3.up * 0.8f, info.leadPos + Vector3.up * 0.8f, 3f);
            Handles.DrawWireDisc(info.leadPos, Vector3.up, 0.8f, 3f);
        }
    }

    /// Scene camera keeps the selected vehicle in the centre (zoom and angle stay as the user set them).
    void FollowPicked()
    {
        if (!follow || !PickedInfo(out var info)) return;
        var sv = SceneView.lastActiveSceneView;
        if (sv == null) return;
        // glide towards the vehicle (exponential, ~0.25 s): a hard lock shakes against the uneven frame times of the Editor.
        // No Repaint(): the Scene view already redraws every frame in play mode, a second one halves the frame rate
        double now = EditorApplication.timeSinceStartup;
        float dt = Mathf.Clamp((float)(now - lastFollow), 0f, 0.1f);
        lastFollow = now;
        float k = 1f - Mathf.Exp(-dt / 0.25f * 3f);
        sv.pivot = (sv.pivot - info.pos).sqrMagnitude > 2500f ? info.pos : Vector3.Lerp(sv.pivot, info.pos, k);
    }

    static string StateText(TrafficSystem.VehicleInfo i)
    {
        if (i.atRed) return i.speed < 0.5f ? "Dừng đèn đỏ" : "Giảm tốc vì đèn đỏ";
        if (i.forced) return "Chen vào ngã tư";
        if (i.blocked) return i.speed < 0.5f ? "Chờ ngã tư (nhường xe)" : "Giảm tốc trước ngã tư";
        if (HasObstacle(i) && i.leadKind == 1 && i.speed < i.wanted * 0.9f) return "Bám xe phía trước";
        if (i.isLink) return "Đang qua ngã tư";
        if (i.speed < 0.5f) return "Đứng yên";
        return "Chạy tự do";
    }

    static bool HasObstacle(TrafficSystem.VehicleInfo i) => i.leadKind != 0 && i.leadGap <= ObstacleRange;

    static string ObstacleText(TrafficSystem.VehicleInfo i)
    {
        if (!HasObstacle(i)) return "Không";
        switch (i.leadKind)
        {
            case 1: return $"Có xe, cách {i.leadGap:F1} m, đang chạy {i.leadSpeed * 3.6f:F0} km/h";
            case 3: return $"Có vạch dừng ngã tư, cách {i.leadGap:F1} m";
            case 4: return $"Có đèn đỏ, cách vạch {i.leadGap:F1} m";
            default: return $"Có khúc cua / làn chậm hơn, cách {i.leadGap:F1} m ({i.leadSpeed * 3.6f:F0} km/h)";
        }
    }

    void PickedGUI()
    {
        EditorGUILayout.LabelField("Xem trạng thái từng xe", EditorStyles.boldLabel);
        using (new EditorGUILayout.HorizontalScope())
        {
            pickMode = GUILayout.Toggle(pickMode, pickMode ? "Bấm vào xe trong Scene view… (Esc: huỷ)" : "Chọn xe", "Button");
            using (new EditorGUI.DisabledScope(picked < 0))
                if (GUILayout.Button("Bỏ chọn", GUILayout.Width(70f))) picked = -1;
        }
        follow = EditorGUILayout.ToggleLeft("Camera Scene bám theo xe", follow);
        if (picked < 0) return;
        if (!PickedInfo(out var i))
        {
            EditorGUILayout.HelpBox("Xe này đã ra khỏi map (hoặc traffic vừa khởi động lại). Chọn xe khác.", MessageType.Info);
            return;
        }
        EditorGUILayout.LabelField("Loại xe", i.car ? "Ô tô" : "Xe máy");
        EditorGUILayout.LabelField("Trạng thái", StateText(i));
        EditorGUILayout.LabelField("Tốc độ", $"{i.speed * 3.6f:F1} km/h  (muốn {i.wanted * 3.6f:F0} km/h, gia tốc {i.accel:+0.0;-0.0;0.0} m/s²)");
        EditorGUILayout.LabelField("Vật cản phía trước", ObstacleText(i));
        EditorGUILayout.LabelField("Làn", $"#{i.lane}{(i.isLink ? " (trong ngã tư)" : "")}{(i.onFly ? ", trên cầu vượt" : "")}, lệch ngang {i.lat:+0.0;-0.0;0.0} m");
        EditorGUILayout.LabelField("Lách", $"dạt {i.latSpeed:+0.00;-0.00;0.00} m/s, đầu xe {i.yaw:+0;-0;0}°, tay lái {i.steer:+0;-0;0}°, nghiêng {i.lean:+0;-0;0}°");
        EditorGUILayout.LabelField("Chờ ngã tư", i.blocked ? $"{i.wait:F1} / {i.patience:F0} s" : "không");
    }

    // ------------------------------------------------------------------ GUI
    void OnGUI()
    {
        if (FindSystem() == null)
        {
            EditorGUILayout.HelpBox("Chưa mở scene traffic của khu nào. Mở bản đồ mẫu, hoặc mở / tạo khu trong cửa sổ Tạo môi trường từ OSM.", MessageType.Info);
            using (new EditorGUI.DisabledScope(Application.isPlaying))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Mở bản đồ mẫu")) { TrafficBuilder.OpenSample(); GUIUtility.ExitGUI(); }
                if (GUILayout.Button("Tạo môi trường từ OSM…")) { CityGenerator.Open(); GUIUtility.ExitGUI(); }
            }
            return;
        }
        if (so == null || so.targetObject != sys) so = new SerializedObject(sys);
        so.Update();
        scroll = EditorGUILayout.BeginScrollView(scroll);
        PresetsGUI();
        EditorGUILayout.Space(6);
        tab = GUILayout.Toolbar(tab, Tabs);
        ProfileGUI(so.FindProperty(tab == 0 ? "motoProfile" : "carProfile"), tab == 1);
        DensityGUI();
        SignalsGUI();
        EditorGUILayout.Space(6);
        if (Application.isPlaying) LiveGUI();
        else EditorGUILayout.HelpBox("Bấm Play rồi kéo slider để xem xe đổi hành vi ngay; số liệu chạy hiện ở đây.", MessageType.None);
        EditorGUILayout.EndScrollView();
        so.ApplyModifiedProperties();
    }

    void PresetsGUI()
    {
        EditorGUILayout.LabelField("Preset", EditorStyles.boldLabel);
        if (presets.Length == 0)
        {
            if (GUILayout.Button("Tạo các preset mặc định")) { TrafficBuilder.EnsurePresets(); ReloadPresets(); }
        }
        else
        {
            var names = new string[presets.Length];
            for (int i = 0; i < names.Length; i++) names[i] = presets[i].name + (presets[i].Matches(sys) ? "  (đang dùng)" : "");
            using (new EditorGUILayout.HorizontalScope())
            {
                presetIdx = EditorGUILayout.Popup(presetIdx, names);
                if (GUILayout.Button("Áp dụng", GUILayout.Width(64f))) ApplyPreset(presetIdx);
                if (GUILayout.Button("Lưu đè", GUILayout.Width(64f))) OverwritePreset(presets[presetIdx]);
            }
        }
        using (new EditorGUILayout.HorizontalScope())
        {
            newName = EditorGUILayout.TextField(newName);
            using (new EditorGUI.DisabledScope(newName.Trim().Length == 0))
                if (GUILayout.Button("Lưu thành preset mới", GUILayout.Width(136f))) SaveNewPreset();
        }
        if (GUILayout.Button("Về giá trị mặc định")) ResetDefaults();
    }

    void ProfileGUI(SerializedProperty p, bool isCar)
    {
        Group("Tốc độ");
        Row(p, "maxKmh", "Tốc độ tối đa (km/h)", "Tốc độ xe muốn đạt khi đường trống.", 15f, 80f);
        Row(p, "limitFactor", "Hệ số giới hạn làn", "Nhân với giới hạn tốc độ của làn và khúc cua. 1 = tuân thủ, trên 1 = chạy quá tốc độ.", 0.7f, 1.5f);
        MinMax(p.FindPropertyRelative("factorMin"), p.FindPropertyRelative("factorMax"), "Chênh lệch giữa các xe",
               "Mỗi xe chạy theo một tỷ lệ riêng của tốc độ cho phép, lấy ngẫu nhiên trong khoảng này.", 0.3f, 1.2f);
        Group("Tăng tốc, phanh");
        Row(p, "accel", "Gia tốc (m/s²)", "Xe tăng tốc mạnh đến đâu.", 0.6f, 4f);
        Row(p, "brake", "Phanh êm (m/s²)", "Mức phanh dễ chịu. Thấp = phanh sớm và từ từ; cao = phanh muộn và gấp.", 1f, 6f);
        Group("Giữ khoảng cách");
        Row(p, "headway", "Bám xe trước (giây)", "Khoảng cách thời gian tới xe phía trước. Thấp = bám sát.", 0.3f, 3f);
        Row(p, "minGap", "Khoảng cách khi dừng (m)", "Khoảng trống tới xe trước khi đứng yên.", 0.3f, 5f);
        Row(p, "sideGap", "Khoảng cách ngang (m)", isCar
            ? "Xe lệch ngang xa hơn khoảng này thì không cần bám theo (xét số lớn hơn của hai xe)."
            : "Xe lệch ngang xa hơn khoảng này thì đi song song được. Thấp = chen sát nhau, đi được nhiều hàng.", isCar ? 1.4f : 0.8f, 3f);
        Group("Ở ngã tư");
        Row(p, "patience", "Kiên nhẫn (giây)", "Bị chặn lâu hơn thời gian này thì xe chen vào ngã tư. Thấp = dễ chen, có thể va chạm. Ở ngã tư có đèn xe chờ thêm một chu kỳ đèn.", 1f, 20f);
        Row(p, "straightBias", "Ưu tiên đi thẳng", "Trọng số đi thẳng so với rẽ (rẽ = 1). 0 = luôn rẽ nếu có đường rẽ.", 0f, 10f);
        Group("Dạt ngang");
        Row(p, "lateralSpeed", "Tốc độ dạt ngang (m/s)", "Nhanh nhất xe dạt sang chỗ của nó trong làn.", 0.1f, 2f);
        Row(p, "lateralAccel", "Độ gắt khi lách (m/s²)", "Tốc độ dạt ngang thay đổi nhanh đến đâu: cao = bẻ lái gắt rồi trả lái gắt.", 0.3f, 4f);
        Row(p, "maxYaw", "Góc đầu xe tối đa (độ)", "Đầu xe lệch khỏi hướng làn nhiều nhất bao nhiêu khi lách. Xe đứng yên thì không dạt ngang được.", 3f, 35f);
        MinMax(p.FindPropertyRelative("boldMin"), p.FindPropertyRelative("boldMax"), "Độ bạo dạn",
               "Mỗi người lái một mức, lấy ngẫu nhiên trong khoảng này. Bạo dạn = tìm khe thường hơn, ngại dạt ngang ít hơn, đi sát hơn (khoảng cách ngang còn 80 %), lết chân chen vào khe khi tắc.", 0f, 1f);
    }

    void DensityGUI()
    {
        Group("Mật độ");
        EditorGUILayout.IntSlider(so.FindProperty("targetCount"), 0, sys.slots.Count,
            new GUIContent("Số xe tối đa", $"Số xe đang chạy cùng lúc, tối đa bằng số xe có trong pool ({sys.slots.Count})."));
        EditorGUILayout.Slider(so.FindProperty("carShare"), 0f, 1f,
            new GUIContent("Tỷ lệ ô tô", "Phần ô tô trong xe mới sinh. Hết ô tô trong pool thì xe máy thay vào; ô tô chỉ đi làn rộng từ 3 m."));
        if (so.FindProperty("targetCount").intValue > DenseCount)
            EditorGUILayout.HelpBox($"Trên khoảng {DenseCount} xe, xe thỉnh thoảng chạm nhau ở chỗ nhập làn: giới hạn của mô hình traffic hiện tại, không phải do thông số hành vi.", MessageType.Warning);
        var si = so.FindProperty("spawnInterval");
        MinMax(si.FindPropertyRelative("x"), si.FindPropertyRelative("y"), "Giãn cách sinh xe (giây)", "Thời gian giữa hai xe mới vào từ mép bản đồ.", 0.1f, 6f);
    }

    void SignalsGUI()
    {
        Group("Đèn giao thông");
        EditorGUILayout.PropertyField(so.FindProperty("useSignals"), new GUIContent("Bật đèn", "Tắt = đèn tối, xe chỉ nhường nhau ở ngã tư như trước."));
        using (new EditorGUI.DisabledScope(!so.FindProperty("useSignals").boolValue))
        {
            EditorGUILayout.Slider(so.FindProperty("signalGreen"), 5f, 60f, new GUIContent("Đèn xanh (giây)", "Thời gian xanh của mỗi pha."));
            EditorGUILayout.Slider(so.FindProperty("signalYellow"), 1f, 6f, new GUIContent("Đèn vàng (giây)", "Xe đủ xa thì dừng, xe quá gần vạch thì đi tiếp."));
            EditorGUILayout.Slider(so.FindProperty("signalAllRed"), 0f, 5f, new GUIContent("Đỏ cả hai pha (giây)", "Khoảng trống giữa hai pha để xe trong ngã tư đi hết."));
            EditorGUILayout.Slider(so.FindProperty("runRedChance"), 0f, 1f, new GUIContent("Tỷ lệ vượt đèn đỏ", "Phần xe không dừng khi đèn không xanh. Xe vượt vẫn nhường xe đang ở trong ngã tư."));
        }
    }

    void LiveGUI()
    {
        EditorGUILayout.LabelField("Đang chạy", EditorStyles.boldLabel);
        EditorGUILayout.LabelField("Số xe", $"{sys.ActiveCount} ({sys.ActiveCars} ô tô)");
        EditorGUILayout.LabelField("Tốc độ trung bình", $"{sys.CurrentKmh:F1} km/h");
        EditorGUILayout.LabelField("Đang chờ ở ngã tư", $"{sys.BlockedCount} xe, lâu nhất {sys.stats.maxWait:F1} s");
        EditorGUILayout.LabelField("Đã chen ngã tư", sys.stats.forced.ToString());
        if (sys.poles.Count > 0)
        {
            EditorGUILayout.LabelField("Đèn", sys.LightStatus(sys.poles[0].junction));
            EditorGUILayout.LabelField("Đang dừng đèn đỏ", $"{sys.AtRedCount} xe, đã qua vạch lúc đỏ {sys.stats.redCrossed}");
        }
        EditorGUILayout.LabelField("Đã ra khỏi map", sys.stats.finished.ToString());
        using (new EditorGUILayout.HorizontalScope())
        {
            sys.measure = EditorGUILayout.ToggleLeft("Đếm va chạm", sys.measure, GUILayout.Width(110f));
            GUILayout.Label(sys.measure ? $"{sys.stats.collisionFrames} khung hình, gần nhất {sys.stats.minDist:F2} m" : "(đang tắt)");
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Xoá số liệu", GUILayout.Width(80f))) sys.stats = new TrafficSystem.Stats();
        }
        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Khởi động lại traffic")) sys.Restart();
            if (GUILayout.Button("Giữ thay đổi sau khi thoát Play")) KeepAfterPlay();
        }
        EditorGUILayout.Space(6);
        PickedGUI();
    }

    static void Group(string title)
    {
        EditorGUILayout.Space(4);
        EditorGUILayout.LabelField(title, EditorStyles.miniBoldLabel);
    }

    static void Row(SerializedProperty p, string field, string label, string tip, float min, float max) =>
        EditorGUILayout.Slider(p.FindPropertyRelative(field), min, max, new GUIContent(label, tip));

    static void MinMax(SerializedProperty lo, SerializedProperty hi, string label, string tip, float min, float max)
    {
        float a = lo.floatValue, b = hi.floatValue;
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.MinMaxSlider(new GUIContent(label, tip), ref a, ref b, min, max);
            if (EditorGUI.EndChangeCheck()) { lo.floatValue = a; hi.floatValue = b; }
            GUILayout.Label($"{a:0.00} – {b:0.00}", GUILayout.Width(76f));
        }
    }
}
