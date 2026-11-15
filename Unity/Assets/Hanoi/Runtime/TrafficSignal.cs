using UnityEngine;

/// <summary>
/// Plan TB3 / SIGNAL: one traffic light pole (SM_TrafficLight: a 3-lamp vehicle head + a 2-lamp pedestrian head).
/// A lamp is lit by swapping its material slot (the mesh has one slot per lamp, on every LOD): `lampOn` = emissive,
/// `lampOff` = dark. Slots: 0 body, 1 grey, 2 vehicle red, 3 yellow, 4 green, 5 pedestrian red, 6 pedestrian green;
/// lampOn / lampOff are indexed [vehicle red, vehicle yellow, vehicle green, pedestrian red, pedestrian green].
/// Driven from outside with SetState (TrafficSystem: the junction clock the vehicles obey) or by itself with `auto`
/// (green - yellow - red, the pedestrians cross during the red; the prefab default, for a pole on its own).
/// </summary>
public class TrafficSignal : MonoBehaviour
{
    public enum Light { Red, Yellow, Green, Off }

    [Tooltip("One renderer per LOD of the prefab (SM_TrafficLight_LOD0..2), each with the 7 material slots.")]
    public Renderer[] renderers;
    public Material[] lampOn = new Material[5], lampOff = new Material[5];

    [Header("State")]
    public Light vehicle = Light.Red;
    public bool pedestrianWalk;

    [Header("Own cycle (auto)")]
    public bool auto = true;
    [Tooltip("Seconds of green, yellow and red.")]
    public Vector3 durations = new Vector3(20f, 3f, 23f);
    [Tooltip("Seconds into the cycle at start: signals of one junction get different offsets.")]
    public float offset;
    [Tooltip("The pedestrians wait this long after the vehicles turn red (clearing the junction).")]
    public float walkDelay = 2f;

    Light applied = (Light)(-1);
    bool appliedWalk;
    float clock;

    public float Cycle => durations.x + durations.y + durations.z;

    void OnEnable()
    {
        clock = offset;
        if (auto) Tick(0f);
    }

    void OnValidate()
    {
        if (isActiveAndEnabled) Apply(true);
    }

    void Update()
    {
        if (auto && Application.isPlaying) Tick(Time.deltaTime);
    }

    void Tick(float dt)
    {
        clock = Cycle > 0f ? (clock + dt) % Cycle : 0f;
        float t = clock;
        Light l = t < durations.x ? Light.Green : t < durations.x + durations.y ? Light.Yellow : Light.Red;
        bool walk = l == Light.Red && t - durations.x - durations.y >= walkDelay;
        SetState(l, walk);
    }

    /// The lamps of the vehicle head and of the pedestrian head.
    public void SetState(Light v, bool walk)
    {
        vehicle = v;
        pedestrianWalk = walk;
        Apply(false);
    }

    void Apply(bool force)
    {
        if (!force && applied == vehicle && appliedWalk == pedestrianWalk) return;
        applied = vehicle;
        appliedWalk = pedestrianWalk;
        if (renderers == null) return;
        foreach (var r in renderers)
        {
            if (r == null) continue;
            var m = r.sharedMaterials;
            if (m.Length < 7) continue;
            m[2] = Pick(0, vehicle == Light.Red);
            m[3] = Pick(1, vehicle == Light.Yellow);
            m[4] = Pick(2, vehicle == Light.Green);
            m[5] = Pick(3, !pedestrianWalk && vehicle != Light.Off);
            m[6] = Pick(4, pedestrianWalk);
            r.sharedMaterials = m;
        }
    }

    Material Pick(int lamp, bool on) => on ? lampOn[lamp] : lampOff[lamp];
}
