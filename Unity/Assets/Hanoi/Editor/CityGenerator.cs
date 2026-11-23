using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Window "Hanoi/Tạo môi trường từ OSM": pick (or drop) an .osm file and get a traffic environment of that area.
///   1. python Map/osm_pipeline.py &lt;file.osm&gt; --out Map/out_&lt;slug&gt; [--scenario ...] [--poly-buildings]   (child process, log shown here)
///   2. CityPlacer.Run  -> Assets/Hanoi/Areas/&lt;slug&gt;/Chunks + &lt;slug&gt;_Main.unity   (houses, ground, trees, parked bikes, props)
///   3. ChunkBuilder.Run (HLOD for the far view)
///   4. FlyoverBuilder.Build (flyovers found in the OSM data, own scene Flyovers.unity)
///   5. TrafficBuilder (Traffic.unity: lanes, traffic lights, pooled motorbikes + cars; random traffic until people are planned)
///   6. open the result
/// The window also lists the areas already built (open / rebuild traffic / delete).
/// Every area is a CityTarget of its own (CityTarget.Area). The Blender-made assets (library, trees, bikes, props) must
/// already be imported in the project (they are, in the repository).
/// Batch (Editor closed):
///   Unity.exe -batchmode -quit -projectPath Unity -executeMethod CityGenerator.RunBatch -osm &lt;file.osm&gt; -area &lt;name&gt;
///             [-python &lt;exe&gt;] [-poly] [-notraffic] [-shots]
/// (without -osm only the Unity half runs, on an existing Map/out_&lt;name&gt;/city.json)
/// </summary>
public class CityGenerator : EditorWindow
{
    const string PrefPython = "Hanoi.CityGenerator.python";
    const string PrefLastDir = "Hanoi.CityGenerator.lastDir";

    // inputs
    string osmPath = "", areaName = "", scenarioPath = "";
    bool nameTouched, scenarioTouched;
    bool trees = true, motos = true, props = true, flyovers = true, hlod = true, traffic = true, poly = true, openAfter = true;
    string python;

    // state
    enum Stage { Idle, Pipeline, Unity }
    Stage stage = Stage.Idle;
    Process proc;
    readonly ConcurrentQueue<string> lines = new ConcurrentQueue<string>();
    readonly StringBuilder log = new StringBuilder();
    string lastLine = "", pythonStatus = "";
    bool pythonOk;
    Vector2 scroll, logScroll;
    CityTarget.T target;
    int errorsSeen;
    DateTime started;
    string[] areas = new string[0];

    [MenuItem("Hanoi/Tạo môi trường từ OSM…", priority = 0)]
    public static void Open()
    {
        var w = GetWindow<CityGenerator>("Tạo môi trường");
        w.minSize = new Vector2(480f, 560f);
    }

    void OnEnable()
    {
        python = EditorPrefs.GetString(PrefPython, "python");
        CheckPython();
        areas = CityTarget.Areas();
        EditorApplication.update += Tick;
    }

    void OnDisable()
    {
        EditorApplication.update -= Tick;
        Kill();
    }

    void OnFocus() => areas = CityTarget.Areas();

    // ------------------------------------------------------------------ helpers
    static string MapDir => Path.GetFullPath(Path.Combine(HanoiSetup.ProjectDir, "../Map"));

    /// "Phố Huế (1).osm" -> "pho_hue_1": a name safe for folders, scene names and the chunk prefix.
    public static string Slug(string s)
    {
        var d = (s ?? "").Replace('đ', 'd').Replace('Đ', 'D').Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (char c in d)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            char l = char.ToLowerInvariant(c);
            if ((l >= 'a' && l <= 'z') || (l >= '0' && l <= '9')) sb.Append(l);
            else if (sb.Length > 0 && sb[sb.Length - 1] != '_') sb.Append('_');
        }
        return sb.ToString().Trim('_');
    }

    string Slug() => Slug(areaName);

    /// Map/scenarios/<slug>.json: extra settings of an area, used automatically when it exists.
    static string DefaultScenario(string slug)
    {
        string p = Path.Combine(MapDir, "scenarios", slug + ".json");
        return slug.Length > 0 && File.Exists(p) ? p : "";
    }

    void Log(string s)
    {
        log.AppendLine(s);
        lastLine = s;
        logScroll.y = float.MaxValue;
        if (Application.isBatchMode) Console.WriteLine("[CityGenerator] " + s);
    }

    void SetOsm(string path)
    {
        osmPath = path;
        EditorPrefs.SetString(PrefLastDir, Path.GetDirectoryName(path) ?? "");
        if (!nameTouched || string.IsNullOrEmpty(areaName)) areaName = Slug(Path.GetFileNameWithoutExtension(path));
        if (!scenarioTouched) scenarioPath = DefaultScenario(Slug());
        Repaint();
    }

    void CheckPython()
    {
        pythonOk = false;
        try
        {
            var psi = new ProcessStartInfo(python, "-c \"import shapely,numpy,matplotlib,sys;print('Python', sys.version.split()[0], '/ shapely', shapely.__version__)\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using (var p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd().Trim(), e = p.StandardError.ReadToEnd().Trim();
                if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } pythonStatus = "Python không trả lời (quá 15 s)"; return; }
                if (p.ExitCode == 0) { pythonOk = true; pythonStatus = o; }
                else pythonStatus = e.Contains("No module named") ? "Python thiếu thư viện: pip install -r Map/requirements.txt" : "Python lỗi: " + e.Split('\n').LastOrDefault();
            }
        }
        catch (Exception ex) { pythonStatus = "Không chạy được '" + python + "': " + ex.Message; }
    }

    // ------------------------------------------------------------------ GUI
    void OnGUI()
    {
        bool busy = stage != Stage.Idle;
        scroll = EditorGUILayout.BeginScrollView(scroll, GUILayout.ExpandHeight(false));
        EditorGUILayout.Space(4);
        EditorGUILayout.LabelField("Dựng môi trường giao thông từ file OpenStreetMap", EditorStyles.boldLabel);

        using (new EditorGUI.DisabledScope(busy || EditorApplication.isPlaying))
        {
            DropZone();
            using (new EditorGUILayout.HorizontalScope())
            {
                osmPath = EditorGUILayout.TextField("File .osm", osmPath);
                if (GUILayout.Button("Chọn…", GUILayout.Width(60f)))
                {
                    string p = EditorUtility.OpenFilePanel("Chọn file OSM", EditorPrefs.GetString(PrefLastDir, ""), "osm");
                    if (!string.IsNullOrEmpty(p)) SetOsm(p);
                }
            }
            EditorGUI.BeginChangeCheck();
            areaName = EditorGUILayout.TextField("Tên khu vực", areaName);
            if (EditorGUI.EndChangeCheck())
            {
                nameTouched = true;
                if (!scenarioTouched) scenarioPath = DefaultScenario(Slug());
            }
            string slug = Slug();
            EditorGUILayout.LabelField(" ", slug.Length == 0 ? "(chưa có tên)" : $"{CityTarget.AreasDir}/{slug}   ·   Map/out_{slug}", EditorStyles.miniLabel);

            EditorGUILayout.Space(2);
            EditorGUILayout.LabelField("Dựng gì", EditorStyles.boldLabel);
            traffic = EditorGUILayout.ToggleLeft("Xe cộ + đèn giao thông (xe chạy ngẫu nhiên; lộ trình từng người: Hanoi/Traffic/Lộ trình người)", traffic);
            using (new EditorGUILayout.HorizontalScope())
            {
                trees = GUILayout.Toggle(trees, "Cây");
                motos = GUILayout.Toggle(motos, "Xe máy đỗ");
                props = GUILayout.Toggle(props, "Cột điện / biển ngõ");
                flyovers = GUILayout.Toggle(flyovers, "Cầu vượt");
            }
            poly = EditorGUILayout.ToggleLeft("Nhà lớn theo đúng hình OSM (tắt = khối chữ nhật theo thư viện nhà)", poly);
            hlod = EditorGUILayout.ToggleLeft("HLOD (nhìn xa; tắt = nhanh hơn nhưng không thấy gì từ xa)", hlod);
            openAfter = EditorGUILayout.ToggleLeft("Mở scene khi xong", openAfter);

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                scenarioPath = EditorGUILayout.TextField(new GUIContent("Tuỳ chọn khu (.json)", "Không bắt buộc. Map/scenarios/<tên khu>.json được dùng tự động; xem Map/scenarios/sample.json"), scenarioPath);
                if (EditorGUI.EndChangeCheck()) scenarioTouched = true;
                if (GUILayout.Button("Chọn…", GUILayout.Width(60f)))
                {
                    string p = EditorUtility.OpenFilePanel("Chọn file tuỳ chọn khu", Path.Combine(MapDir, "scenarios"), "json");
                    if (!string.IsNullOrEmpty(p)) { scenarioPath = p; scenarioTouched = true; }
                }
            }

            EditorGUILayout.Space(2);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                python = EditorGUILayout.TextField("Python", python);
                if (EditorGUI.EndChangeCheck()) EditorPrefs.SetString(PrefPython, python);
                if (GUILayout.Button("Kiểm tra", GUILayout.Width(70f))) CheckPython();
            }
            EditorGUILayout.HelpBox(pythonStatus.Length > 0 ? pythonStatus : "Chưa kiểm tra", pythonOk ? MessageType.None : MessageType.Warning);
        }

        EditorGUILayout.Space(4);
        using (new EditorGUILayout.HorizontalScope())
        {
            bool can = !busy && !EditorApplication.isPlaying && pythonOk && File.Exists(osmPath) && Slug().Length > 0
                       && (scenarioPath.Length == 0 || File.Exists(scenarioPath));
            using (new EditorGUI.DisabledScope(!can))
                if (GUILayout.Button("Tạo môi trường", GUILayout.Height(30f))) Generate();
            if (busy && stage == Stage.Pipeline && GUILayout.Button("Huỷ", GUILayout.Height(30f), GUILayout.Width(70f))) Cancel();
        }
        if (!busy && !File.Exists(osmPath) && osmPath.Length > 0) EditorGUILayout.HelpBox("Không thấy file: " + osmPath, MessageType.Warning);
        if (!busy && scenarioPath.Length > 0 && !File.Exists(scenarioPath)) EditorGUILayout.HelpBox("Không thấy file tuỳ chọn: " + scenarioPath, MessageType.Warning);
        if (EditorApplication.isPlaying) EditorGUILayout.HelpBox("Thoát Play mode để dựng khu vực.", MessageType.Info);

        if (busy)
        {
            var r = EditorGUILayout.GetControlRect(false, 18f);
            float t = (float)((EditorApplication.timeSinceStartup * 0.4) % 1.0);
            EditorGUI.ProgressBar(r, stage == Stage.Pipeline ? 0.1f + 0.3f * t : 0.5f,
                stage == Stage.Pipeline ? "Bước 1/2: pipeline OSM (Python)  " + (DateTime.Now - started).TotalSeconds.ToString("F0") + " s" : "Bước 2/2: dựng trong Unity");
        }

        AreasGUI(busy);
        EditorGUILayout.EndScrollView();

        if (lastLine.Length > 0) EditorGUILayout.LabelField(lastLine, EditorStyles.miniLabel);
        logScroll = EditorGUILayout.BeginScrollView(logScroll, GUILayout.ExpandHeight(true));
        EditorGUILayout.SelectableLabel(log.ToString(), EditorStyles.textArea, GUILayout.ExpandHeight(true), GUILayout.MinHeight(100f));
        EditorGUILayout.EndScrollView();
    }

    void AreasGUI(bool busy)
    {
        EditorGUILayout.Space(6);
        EditorGUILayout.LabelField("Khu vực đã dựng", EditorStyles.boldLabel);
        if (areas.Length == 0) { EditorGUILayout.LabelField("(chưa có)", EditorStyles.miniLabel); return; }
        using (new EditorGUI.DisabledScope(busy || EditorApplication.isPlaying))
            foreach (var a in areas)
                using (new EditorGUILayout.HorizontalScope())
                {
                    var t = CityTarget.Area(a);
                    bool hasTraffic = File.Exists(Path.Combine(HanoiSetup.ProjectDir, t.dir, "Traffic.unity"));
                    EditorGUILayout.LabelField(new GUIContent(CityTarget.DisplayName(a) + (hasTraffic ? "" : "  (chưa có xe)"), t.dir));
                    if (GUILayout.Button("Mở", GUILayout.Width(50f))) { TrafficBuilder.OpenArea(a); GUIUtility.ExitGUI(); }
                    bool hasJson = File.Exists(Path.GetFullPath(Path.Combine(HanoiSetup.ProjectDir, t.json)));
                    using (new EditorGUI.DisabledScope(!hasJson))
                        if (GUILayout.Button(new GUIContent(hasTraffic ? "Dựng lại xe" : "Thêm xe", "Nạp lại làn + đèn từ Map/out_" + a + "/city.json; số xe, hành vi và lộ trình người được giữ"), GUILayout.Width(90f)))
                        {
                            RebuildTraffic(a);
                            GUIUtility.ExitGUI();
                        }
                    using (new EditorGUI.DisabledScope(a == CityTarget.SampleArea))
                        if (GUILayout.Button("Xoá", GUILayout.Width(50f)))
                        {
                            DeleteArea(a);
                            GUIUtility.ExitGUI();
                        }
                }
    }

    void RebuildTraffic(string slug)
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        bool ok = false;
        CityTarget.With(CityTarget.Area(slug), () => ok = TrafficBuilder.BuildOrUpdateInTarget());
        Log(ok ? $"Đã dựng lại xe cộ của {CityTarget.DisplayName(slug)}." : $"{CityTarget.DisplayName(slug)}: bản đồ không có làn đường cho xe.");
        areas = CityTarget.Areas();
        if (ok) TrafficBuilder.OpenArea(slug);
    }

    void DeleteArea(string slug)
    {
        var t = CityTarget.Area(slug);
        if (!EditorUtility.DisplayDialog("Xoá khu vực", $"Xoá {t.dir} (mọi scene, chỉnh tay và lộ trình người của khu này)?\n\nDữ liệu pipeline Map/out_{slug} vẫn giữ.", "Xoá", "Huỷ")) return;
        for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            if (CityTarget.AreaOf(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).path) == slug)
            {
                EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
                break;
            }
        if (!AssetDatabase.DeleteAsset(t.dir)) Log("Không xoá được " + t.dir);
        else Log("Đã xoá " + t.dir);
        string mat = $"Assets/Hanoi/Materials/M_BlockGround_{slug}.mat";
        if (AssetDatabase.LoadAssetAtPath<Material>(mat) != null) AssetDatabase.DeleteAsset(mat);
        areas = CityTarget.Areas();
    }

    void DropZone()
    {
        var r = GUILayoutUtility.GetRect(0f, 54f, GUILayout.ExpandWidth(true));
        GUI.Box(r, "Kéo thả file .osm vào đây\n(tải ở openstreetmap.org → Export)", EditorStyles.helpBox);
        var e = Event.current;
        if ((e.type == EventType.DragUpdated || e.type == EventType.DragPerform) && r.Contains(e.mousePosition))
        {
            var osm = DragAndDrop.paths.FirstOrDefault(p => p.EndsWith(".osm", StringComparison.OrdinalIgnoreCase));
            DragAndDrop.visualMode = osm != null ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
            if (e.type == EventType.DragPerform && osm != null)
            {
                DragAndDrop.AcceptDrag();
                SetOsm(Path.GetFullPath(osm));
            }
            e.Use();
        }
    }

    // ------------------------------------------------------------------ run
    string PipelineArgs(string slug)
    {
        string outDir = Path.GetFullPath(Path.Combine(MapDir, "out_" + slug));
        var args = new StringBuilder($"-u \"{Path.Combine(MapDir, "osm_pipeline.py")}\" \"{osmPath}\" --out \"{outDir}\"");
        if (scenarioPath.Length > 0) args.Append($" --scenario \"{scenarioPath}\"");
        if (poly) args.Append(" --poly-buildings");
        if (!trees) args.Append(" --no-trees");
        if (!motos) args.Append(" --no-motos");
        if (!props) args.Append(" --no-props");
        return args.ToString();
    }

    ProcessStartInfo PipelineProcess(string slug)
    {
        var psi = new ProcessStartInfo(python, PipelineArgs(slug))
        {
            WorkingDirectory = MapDir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
        psi.EnvironmentVariables["PYTHONUTF8"] = "1";
        return psi;
    }

    void Generate()
    {
        string slug = Slug();
        target = CityTarget.Area(slug);
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        if (AssetDatabase.IsValidFolder(target.dir))
        {
            int pick = EditorUtility.DisplayDialogComplex("Khu vực đã có",
                $"{target.dir} đã tồn tại.\n\nThay mới: xoá hết và dựng lại (mất chỉnh sửa tay, lộ trình người, hành vi xe).\nGiữ: đặt lại nhà và làn đường; nhà đã khoá hoặc thêm tay, lộ trình người và hành vi xe vẫn được giữ.",
                "Thay mới", "Huỷ", "Giữ");
            if (pick == 1) return;
            if (pick == 0)
            {
                EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);   // release the area's scenes
                if (!AssetDatabase.DeleteAsset(target.dir)) { Log("Không xoá được " + target.dir); return; }
            }
        }

        log.Clear();
        errorsSeen = 0;
        started = DateTime.Now;
        var psi = PipelineProcess(slug);
        Log($"> {python} {psi.Arguments}");
        try
        {
            proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (s, e) => { if (e.Data != null) lines.Enqueue(e.Data); };
            proc.ErrorDataReceived += (s, e) => { if (e.Data != null) lines.Enqueue(e.Data); };
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            stage = Stage.Pipeline;
        }
        catch (Exception ex)
        {
            Log("Không chạy được Python: " + ex.Message);
            proc = null;
        }
    }

    void Cancel()
    {
        Kill();
        stage = Stage.Idle;
        Log("Đã huỷ.");
        Repaint();
    }

    void Kill()
    {
        try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { }
        proc = null;
    }

    void Tick()
    {
        if (stage != Stage.Pipeline) return;
        while (lines.TryDequeue(out var l)) Log(l);
        if (proc != null && proc.HasExited)
        {
            proc.WaitForExit();                              // flush the async readers
            while (lines.TryDequeue(out var l)) Log(l);
            int code = proc.ExitCode;
            proc = null;
            if (code != 0) { stage = Stage.Idle; Log($"Pipeline lỗi (exit {code}). Xem log ở trên."); Repaint(); return; }
            stage = Stage.Unity;
            Repaint();
            EditorApplication.delayCall += RunUnity;         // let the window repaint "step 2" first
            return;
        }
        Repaint();
    }

    /// Whole chain without the window (see the class comment for the arguments). Exit code 1 on any error or when no
    /// vehicle drives in the 120 s check.
    public static void RunBatch()
    {
        var args = Environment.GetCommandLineArgs();
        string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var g = CreateInstance<CityGenerator>();
        g.python = Arg("-python") ?? "python";
        g.osmPath = Arg("-osm") ?? "";
        g.areaName = Arg("-area") ?? (g.osmPath.Length > 0 ? Slug(Path.GetFileNameWithoutExtension(g.osmPath)) : "");
        string slug = Slug(g.areaName);
        if (slug.Length == 0) { Debug.LogError("[CityGenerator] give -area <name> and/or -osm <file.osm>"); EditorApplication.Exit(1); return; }
        g.poly = Array.IndexOf(args, "-poly") >= 0;
        g.traffic = Array.IndexOf(args, "-notraffic") < 0;
        g.scenarioPath = Arg("-scenario") ?? DefaultScenario(slug);
        g.target = CityTarget.Area(slug);
        g.openAfter = false;
        g.started = DateTime.Now;

        if (g.osmPath.Length > 0)
        {
            var psi = g.PipelineProcess(slug);
            g.Log($"> {g.python} {psi.Arguments}");
            using (var p = Process.Start(psi))
            {
                p.OutputDataReceived += (s, e) => { if (e.Data != null) Console.WriteLine("[pipeline] " + e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) Console.WriteLine("[pipeline] " + e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
                if (p.ExitCode != 0) { Debug.LogError($"[CityGenerator] pipeline failed (exit {p.ExitCode})"); EditorApplication.Exit(1); return; }
            }
        }
        g.RunUnity();
        bool ok = g.errorsSeen == 0;
        if (ok && g.traffic && File.Exists(Path.Combine(HanoiSetup.ProjectDir, g.target.dir, "Traffic.unity")))
        {
            bool drove = false;
            string summary = null;
            CityTarget.With(g.target, () => summary = TrafficBuilder.SmokeTestInTarget(out drove));
            g.Log("Kiểm tra 120 s: " + summary);
            if (!drove) { Debug.LogError("[CityGenerator] no vehicle started in 120 s"); ok = false; }
            if (Array.IndexOf(args, "-shots") >= 0) CityTarget.With(g.target, () => TrafficBuilder.ShotsInTarget("gen_" + slug + "_"));
        }
        Debug.Log(g.log.ToString());
        if (!ok) EditorApplication.Exit(1);
    }

    void RunUnity()
    {
        Application.LogCallback hook = (msg, st, type) =>
        {
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
            if (FromUnityPackage(msg, st)) { Log("[Unity, bỏ qua] " + msg); return; }
            errorsSeen++;
            Log("[Unity] " + msg);
        };
        Application.logMessageReceived += hook;
        try
        {
            if (!File.Exists(Path.GetFullPath(Path.Combine(HanoiSetup.ProjectDir, target.json))))
            {
                Log("Không thấy city.json sau pipeline.");
                errorsSeen++;
                return;
            }
            Directory.CreateDirectory(Path.Combine(HanoiSetup.ProjectDir, target.dir));
            AssetDatabase.Refresh();

            bool trafficBuilt = false;
            CityTarget.With(target, () =>
            {
                Step("Đặt nhà + mặt đất", 0.1f, () => CityPlacer.Run());
                if (hlod && errorsSeen == 0) Step("Dựng HLOD", 0.5f, () => ChunkBuilder.Run());
                if (flyovers && errorsSeen == 0)
                {
                    var (flys, _) = FlyoverBuilder.Load();
                    if (flys.Length > 0) Step($"Dựng {flys.Length} cầu vượt", 0.7f, () => FlyoverBuilder.Build());
                    else Log("Không có cầu vượt trong khu vực này.");
                }
                if (traffic && errorsSeen == 0)
                {
                    Step("Dựng xe cộ + đèn giao thông", 0.85f, () => trafficBuilt = TrafficBuilder.BuildOrUpdateInTarget());
                    if (!trafficBuilt) Log("Khu vực không có làn đường cho xe: bỏ qua xe cộ.");
                }
                AssetDatabase.SaveAssets();
            });

            if (errorsSeen > 0) { Log($"Xong nhưng có {errorsSeen} lỗi, xem log."); return; }
            Log($"Xong sau {(DateTime.Now - started).TotalSeconds:F0} s: {target.dir}" + (trafficBuilt ? "  (bấm Play để xe chạy)" : ""));
            areas = CityTarget.Areas();
            if (openAfter) CityTarget.With(target, TrafficBuilder.OpenInTarget);
        }
        catch (Exception ex)
        {
            errorsSeen++;
            Log("Lỗi: " + ex);
        }
        finally
        {
            Application.logMessageReceived -= hook;
            EditorUtility.ClearProgressBar();
            stage = Stage.Idle;
            Repaint();
        }
    }

    /// Errors of Unity's own packages (seen on the first import of a fresh clone, e.g. "Host type is not matching any asset
    /// type at Path Packages/com.unity.render-pipelines.core/...") do not stop the build: only errors of this project count.
    static bool FromUnityPackage(string msg, string stack) => (msg ?? "").Contains("Packages/com.unity.");

    void Step(string label, float frac, Action a)
    {
        Log("== " + label);
        if (!Application.isBatchMode) EditorUtility.DisplayProgressBar("Tạo môi trường", label, frac);
        a();
    }
}
