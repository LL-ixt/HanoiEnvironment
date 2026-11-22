using UnityEngine;

/// <summary>
/// TRAFFIC T2: the riding motorbike (Editor/HanoiMotos builds it from Export/Vehicles/FBX/SM_Moto_SH_Rig.fbx).
/// Hierarchy: Lean (pivot on the ground under the wheelbase midpoint = the tyre contact line) holding Body_LODn,
/// Steer (pivot on the steering head: Steer_LODn + WheelF pivot) and WheelR; a rider (HanoiRiders.Ride) sits under
/// Lean too, so he leans with the bike. Origin = ground under the wheelbase midpoint, nose = +z.
///
/// Kinematic only (traffic moves the root along its lane): Drive(distance, steer, lean) rolls each wheel by
/// distance / its radius, turns Steer about steerAxis (vehicles.json rig.steer_axis, raked) up to the steering lock
/// (rig.steer_lock, Blender/scripts/moto_steer_check.py) and rolls Lean about the contact line. The rider's arms follow
/// the handlebar (CHAOS B3): the shown angle goes to the rider renderers as their shader user value, read by the
/// Hanoi/Vehicle _VAT vertex animation (Blender/scripts/bake_rider_vat.py). LeanFor / SteerFor give the angles of a
/// steady turn.
/// Foot down (CHAOS): Drive's speed puts the rider's LEFT foot on the ground below footDownBelow and back on the
/// floorboard above footUpAbove (hysteresis), eased over footTime; the foot weight goes to the riders in the high 16 bits
/// of the same user value (foot-down sets of the VAT) and the bike leans footLean onto the foot. Riders whose VAT has no
/// foot sets (_VatSets 1) and bikes without a rider are left as before. Outside Play mode the foot snaps (tools / shots).
/// </summary>
public class MotoRig : MonoBehaviour
{
    public Transform lean, steer, wheelF, wheelR;
    public float wheelRadiusF = 0.259f, wheelRadiusR = 0.274f;
    [Tooltip("Steering axis in the Lean space (vehicles.json rig.steer_axis): up, its top leaning back.")]
    public Vector3 steerAxis = new Vector3(0f, 0.9543f, -0.299f);
    public float wheelbase = 1.353f;
    [Tooltip("Steering lock (deg): the front assembly turns this far before it would hit the body (vehicles.json rig.steer_lock).")]
    public float maxSteer = 35f;
    public float maxLean = 30f;
    [Tooltip("Bike renderers that take the paint material (not the rider's).")]
    public Renderer[] paintRenderers;

    [Tooltip("Rider renderers with the _VAT material keyword; found under Lean when empty.")]
    public MeshRenderer[] riderRenderers;

    [Header("Foot down (rider's left foot on the ground when slow)")]
    [Tooltip("Speed (m/s) under which the rider starts putting his left foot down.")]
    public float footDownBelow = 1.4f;
    [Tooltip("Speed (m/s) over which he lifts it back onto the floorboard (> footDownBelow: no flicker in between).")]
    public float footUpAbove = 2.2f;
    [Tooltip("Seconds the foot takes to go down / up.")]
    public float footTime = 0.4f;
    [Tooltip("Lean (deg) of the bike onto the foot when it is down; = vehicles.json SM_Rider_M.vat.foot.lean " +
             "(bake_rider_vat.py FOOT_LEAN): the foot is baked to touch the ground at exactly this lean.")]
    public float footLean = 5f;

    float spinF, spinR;
    long shownValue = -1;            // last user value sent to the riders (-1 = none yet)
    bool ridersLooked;
    int footSupport = -1;            // the riders' VAT has foot-down sets: -1 unknown, 0 no, 1 yes
    bool footWanted, snapFoot = true;
    float footPhase;                // 0 = feet on the floorboard .. 1 = left foot on the ground (linear in time)

    /// Shown foot weight 0..1 (eased; 0 when the riders have no foot-down VAT).
    public float FootWeight => FootSupported() ? Mathf.SmoothStep(0f, 1f, footPhase) : 0f;

    /// + steer / + lean = to the right. speed (m/s) drives the rider's foot (default: riding = feet up).
    public void Drive(float distance, float steerDeg, float leanDeg, float speed = float.PositiveInfinity)
    {
        spinF = Mathf.Repeat(spinF + distance / Mathf.Max(wheelRadiusF, 0.01f) * Mathf.Rad2Deg, 360f);
        spinR = Mathf.Repeat(spinR + distance / Mathf.Max(wheelRadiusR, 0.01f) * Mathf.Rad2Deg, 360f);
        if (wheelF) wheelF.localRotation = Quaternion.AngleAxis(spinF, Vector3.right);
        if (wheelR) wheelR.localRotation = Quaternion.AngleAxis(spinR, Vector3.right);
        float st = Mathf.Clamp(steerDeg, -maxSteer, maxSteer);
        if (steer) steer.localRotation = Quaternion.AngleAxis(st, steerAxis.normalized);
        if (!ridersLooked && (riderRenderers == null || riderRenderers.Length == 0)) FindRiders();
        UpdateFoot(speed);
        float fw = FootWeight;
        ShowRider(st, fw);
        // Unity is left-handed: a positive roll about +z leans to -x (left); the foot is on the left
        if (lean) lean.localRotation = Quaternion.AngleAxis(-Mathf.Clamp(leanDeg - footLean * fw, -maxLean, maxLean), Vector3.forward);
    }

    /// Pooled bikes (TrafficSystem) are re-enabled for every new trip: the first Drive puts the foot where it belongs.
    void OnEnable()
    {
        snapFoot = true;
        footWanted = false;
    }

    /// Hysteresis on the speed, then the foot moves at 1 / footTime per second (snaps outside Play mode and on the first
    /// Drive after OnEnable).
    void UpdateFoot(float speed)
    {
        if (speed < footDownBelow) footWanted = true;
        else if (speed > footUpAbove) footWanted = false;
        float step = Application.isPlaying && !snapFoot ? Mathf.Min(Time.deltaTime, 0.1f) / Mathf.Max(footTime, 0.01f) : 1f;
        snapFoot = false;
        footPhase = Mathf.MoveTowards(footPhase, footWanted ? 1f : 0f, step);
    }

    bool FootSupported()
    {
        if (footSupport < 0)
        {
            footSupport = 0;
            if (riderRenderers != null)
                foreach (var r in riderRenderers)
                {
                    var m = r ? r.sharedMaterial : null;
                    if (m == null) continue;
                    footSupport = m.HasProperty("_VatSets") && m.GetFloat("_VatSets") > 1.5f ? 1 : 0;
                    break;
                }
        }
        return footSupport == 1;
    }

    /// The rider's hands follow a handlebar turned `deg` (+ = right) and his left foot goes down by `foot` (0..1):
    /// shader user value = signed 16-bit angle in 1/100 deg (low half, HanoiCommon.hlsl HanoiVatSteer) | foot weight
    /// x 65535 (high half, HanoiVatFoot). Only sent when it changes.
    void ShowRider(float deg, float foot)
    {
        if (riderRenderers == null) return;
        int c = Mathf.Clamp(Mathf.RoundToInt(deg * 100f), -32767, 32767);
        uint f = (uint)Mathf.Clamp(Mathf.RoundToInt(foot * 65535f), 0, 65535);
        uint v = (uint)(c & 0xFFFF) | (f << 16);
        if (v == shownValue) return;
        shownValue = v;
        foreach (var r in riderRenderers) if (r) r.SetShaderUserValue(v);
    }

    /// The renderers under Lean whose material animates with the handlebar (riders, any LOD).
    public void FindRiders()
    {
        ridersLooked = true;
        var root = lean ? lean : transform;
        var list = new System.Collections.Generic.List<MeshRenderer>();
        foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
            if (r.sharedMaterial != null && r.sharedMaterial.IsKeywordEnabled("_VAT")) list.Add(r);
        riderRenderers = list.ToArray();
        shownValue = -1;
        footSupport = -1;
    }

    public void SetPaint(Material m)
    {
        if (paintRenderers == null) return;
        foreach (var r in paintRenderers) if (r) r.sharedMaterial = m;
    }

    /// Lean (deg) of a steady turn at `speed` m/s on a path of `curvature` 1/m (+ = turning right).
    public static float LeanFor(float speed, float curvature) =>
        Mathf.Atan(speed * speed * curvature / 9.81f) * Mathf.Rad2Deg;

    /// Kinematic steering angle (deg) for that curvature.
    public float SteerFor(float curvature) => Mathf.Atan(wheelbase * curvature) * Mathf.Rad2Deg;
}
