using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Plan TB: end-to-end check of the Behaviour window in the real Editor GUI (OnGUI does not run in -batchmode):
/// Unity.exe -projectPath ... -executeMethod TrafficBehaviourCheck.Run (no -batchmode, the Editor must be closed).
/// Opens the scene and the window, applies a preset, plays, changes a value live, keeps it over the end of play, logs
/// "[TB-GUI]" lines, takes tb1_window_* into the shots folder and quits without saving. The stage survives the domain
/// reload of entering play mode through SessionState.
/// </summary>
[InitializeOnLoad]
public static class TrafficBehaviourCheck
{
    const string Key = "Hanoi.TrafficBehaviourCheck.stage";
    static double next;

    static TrafficBehaviourCheck()
    {
        if (SessionState.GetInt(Key, 0) <= 0) return;
        next = EditorApplication.timeSinceStartup + 8.0;
        EditorApplication.update += Tick;
    }

    public static void Run()
    {
        TrafficBuilder.Open();
        var w = TrafficBehaviourWindow.Open();
        w.position = new Rect(120f, 60f, 460f, 720f);
        Application.runInBackground = true;
        SessionState.SetInt(Key, 1);
        next = EditorApplication.timeSinceStartup + 5.0;
        EditorApplication.update += Tick;
    }

    static TrafficSystem Sys => Object.FindFirstObjectByType<TrafficSystem>();

    /// The window's own back buffer (internal GUIView.GrabPixels): works behind other applications, never reads the desktop.
    static void Capture(EditorWindow w, string name)
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var view = typeof(EditorWindow).GetField("m_Parent", Any).GetValue(w);
        var grab = view.GetType().GetMethod("GrabPixels", Any);
        float k = EditorGUIUtility.pixelsPerPoint;
        int width = Mathf.RoundToInt(w.position.width * k), height = Mathf.RoundToInt(w.position.height * k);
        var rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        grab.Invoke(view, new object[] { rt, new Rect(0f, 0f, width, height) });
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0f, 0f, width, height), 0, 0);
        var px = tex.GetPixels32();                      // the back buffer is upside down
        var flipped = new Color32[px.Length];
        for (int y = 0; y < height; y++) System.Array.Copy(px, y * width, flipped, (height - 1 - y) * width, width);
        tex.SetPixels32(flipped);
        tex.Apply();
        RenderTexture.active = prev;
        Directory.CreateDirectory(HanoiSetup.ShotsDir);
        File.WriteAllBytes(Path.Combine(HanoiSetup.ShotsDir, name + ".png"), tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        rt.Release();
    }

    static void Tick()
    {
        if (EditorApplication.timeSinceStartup < next) return;
        int stage = SessionState.GetInt(Key, 0);
        void Go(int s, double wait) { SessionState.SetInt(Key, s); next = EditorApplication.timeSinceStartup + wait; }
        var w = TrafficBehaviourWindow.Open();
        switch (stage)
        {
            case 1:      // edit mode: the bike tab
                w.Repaint();
                Capture(w, "tb1_window_edit_moto");
                w.SelectTab(1);
                Go(2, 1.0);
                break;
            case 2:      // the car tab, then a preset, then play
                Capture(w, "tb1_window_edit_car");
                w.SelectTab(0);
                w.ApplyPreset("Giờ cao điểm");
                Debug.Log($"[TB-GUI] preset applied in edit mode: target {Sys.targetCount}, moto max {Sys.motoProfile.maxKmh}");
                Go(3, 2.0);
                EditorApplication.isPlaying = true;
                break;
            case 3:      // playing: numbers before the live change
                if (!Application.isPlaying) { next = EditorApplication.timeSinceStartup + 1.0; break; }
                Application.runInBackground = true;
                Debug.Log($"[TB-GUI] play: {Sys.ActiveCount} vehicles, {Sys.CurrentKmh:F1} km/h, moto max {Sys.motoProfile.maxKmh}");
                Capture(w, "tb1_window_play");
                var so = new SerializedObject(Sys);              // what a slider does
                so.FindProperty("motoProfile").FindPropertyRelative("maxKmh").floatValue = 20f;
                so.FindProperty("carProfile").FindPropertyRelative("maxKmh").floatValue = 20f;
                so.ApplyModifiedProperties();
                Go(4, 15.0);
                break;
            case 4:      // after the live change: keep it and stop
                Debug.Log($"[TB-GUI] play, max speed 20 after 15 s: {Sys.ActiveCount} vehicles, {Sys.CurrentKmh:F1} km/h");
                Capture(w, "tb1_window_play_changed");
                w.KeepAfterPlay();
                Go(5, 3.0);
                EditorApplication.isPlaying = false;
                break;
            case 5:      // back in edit mode: the value must have stayed
                if (Application.isPlaying) { next = EditorApplication.timeSinceStartup + 1.0; break; }
                Debug.Log($"[TB-GUI] after play: moto max {Sys.motoProfile.maxKmh} (kept = {Sys.motoProfile.maxKmh == 20f})");
                SessionState.EraseInt(Key);
                EditorApplication.update -= Tick;
                EditorApplication.Exit(0);
                break;
        }
    }
}
