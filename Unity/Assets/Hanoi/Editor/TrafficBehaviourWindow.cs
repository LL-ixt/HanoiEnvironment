using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Plan TB: window "Hanoi/Flyover Test/Traffic/Behaviour": sliders for how motorbikes and cars drive (TrafficProfile),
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

    [MenuItem("Hanoi/Flyover Test/Traffic/Behaviour")]
    public static void OpenMenu() => Open();

    public static TrafficBehaviourWindow Open()
    {
        var w = GetWindow<TrafficBehaviourWindow>("Hành vi giao thông");
        w.minSize = new Vector2(420f, 560f);
        return w;
    }

    void OnEnable() => ReloadPresets();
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
        if (sys == null) sys = FindFirstObjectByType<TrafficSystem>();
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
        var s = FindFirstObjectByType<TrafficSystem>();
        if (s == null) return;
        var p = CreateInstance<TrafficPreset>();
        JsonUtility.FromJsonOverwrite(json, p);
        Undo.RecordObject(s, "Keep traffic behaviour");
        p.ApplyTo(s);
        DestroyImmediate(p);
        EditorSceneManager.MarkSceneDirty(s.gameObject.scene);
        Debug.Log("[TB] đã giữ các giá trị lúc Play vào scene Traffic (nhớ Ctrl+S để lưu scene)");
    };

    // ------------------------------------------------------------------ GUI
    void OnGUI()
    {
        if (FindSystem() == null)
        {
            EditorGUILayout.HelpBox("Chưa mở scene traffic (Assets/Hanoi/FlyoverTest/Traffic.unity).", MessageType.Info);
            using (new EditorGUI.DisabledScope(Application.isPlaying))
                if (GUILayout.Button("Mở city + flyover + traffic"))
                {
                    if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) TrafficBuilder.Open();
                    GUIUtility.ExitGUI();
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
        Row(p, "patience", "Kiên nhẫn (giây)", "Bị chặn lâu hơn thời gian này thì xe chen vào ngã tư. Thấp = dễ chen, có thể va chạm.", 1f, 20f);
        Row(p, "straightBias", "Ưu tiên đi thẳng", "Trọng số đi thẳng so với rẽ (rẽ = 1). 0 = luôn rẽ nếu có đường rẽ.", 0f, 10f);
        if (!isCar) Row(p, "lateralSpeed", "Tốc độ dạt ngang (m/s)", "Xe máy dạt về vị trí riêng trong làn nhanh đến đâu.", 0.1f, 2f);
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

    void LiveGUI()
    {
        EditorGUILayout.LabelField("Đang chạy", EditorStyles.boldLabel);
        EditorGUILayout.LabelField("Số xe", $"{sys.ActiveCount} ({sys.ActiveCars} ô tô)");
        EditorGUILayout.LabelField("Tốc độ trung bình", $"{sys.CurrentKmh:F1} km/h");
        EditorGUILayout.LabelField("Đang chờ ở ngã tư", $"{sys.BlockedCount} xe, lâu nhất {sys.stats.maxWait:F1} s");
        EditorGUILayout.LabelField("Đã chen ngã tư", sys.stats.forced.ToString());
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
