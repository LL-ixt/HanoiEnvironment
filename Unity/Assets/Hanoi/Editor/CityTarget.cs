using System;
using System.IO;

/// <summary>
/// Which area CityPlacer / ChunkBuilder / FlyoverBuilder / TrafficBuilder work on: Map/out_&lt;slug&gt;/city.json ->
/// Assets/Hanoi/Areas/&lt;slug&gt; (own folder, chunk-scene prefix and block-ground material). Not persisted: set for the
/// duration of a call with CityTarget.With(CityTarget.Area(slug), ...).
/// </summary>
public static class CityTarget
{
    public class T
    {
        public string name, dir, json, prefix;
    }

    /// An area made by the CityGenerator window: Map/out_<slug>/city.json -> Assets/Hanoi/Areas/<slug>.
    public static T Area(string slug) => new T
    {
        name = slug, dir = AreasDir + "/" + slug, json = "../Map/out_" + slug + "/city.json", prefix = slug + "_",
    };

    public const string AreasDir = "Assets/Hanoi/Areas";

    /// The area that ships with the project (menu Hanoi/Mở bản đồ mẫu).
    public const string SampleArea = "sample";

    /// Name shown in the UI for an area folder.
    public static string DisplayName(string slug) => slug == SampleArea ? "Bản đồ mẫu" : slug;

    /// Areas already built: folders of Assets/Hanoi/Areas holding <slug>_Main.unity (sample first).
    public static string[] Areas()
    {
        string root = Path.Combine(HanoiSetup.ProjectDir, AreasDir);
        if (!Directory.Exists(root)) return new string[0];
        var list = new System.Collections.Generic.List<string>();
        foreach (var d in Directory.GetDirectories(root))
        {
            string slug = Path.GetFileName(d);
            if (File.Exists(Path.Combine(d, slug + "_Main.unity"))) list.Add(slug);
        }
        list.Sort((a, b) => a == SampleArea ? -1 : b == SampleArea ? 1 : string.CompareOrdinal(a, b));
        return list.ToArray();
    }

    /// The area a scene belongs to (Assets/Hanoi/Areas/<slug>/...), or null.
    public static string AreaOf(string scenePath)
    {
        if (string.IsNullOrEmpty(scenePath) || !scenePath.StartsWith(AreasDir + "/")) return null;
        var rest = scenePath.Substring(AreasDir.Length + 1);
        int i = rest.IndexOf('/');
        return i > 0 ? rest.Substring(0, i) : null;
    }

    static T current;

    /// The area being built; only valid inside CityTarget.With.
    public static T Current => current ?? throw new InvalidOperationException("no area selected: call inside CityTarget.With(CityTarget.Area(...), ...)");

    public static string Dir => Current.dir;
    public static string ChunkDir => Dir + "/Chunks";
    public static string HlodDir => Dir + "/HLOD";
    public static string MainScene => $"{Dir}/{Current.name}_Main.unity";
    public static string RecordPath => Dir + "/CityPlacement.asset";
    public static string CityJson => Path.GetFullPath(Path.Combine(HanoiSetup.ProjectDir, Current.json));
    public static string BlockGroundMat => "M_BlockGround_" + Current.name;

    public static void With(T t, Action a)
    {
        var prev = current;
        current = t;
        try { a(); }
        finally { current = prev; }
    }
}
