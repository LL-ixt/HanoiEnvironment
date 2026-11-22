using System;

/// <summary>
/// Plan TB: how one kind of vehicle drives (TrafficSystem.motoProfile / carProfile). Read every step, so a change is
/// live in play mode. Moto() / Car() = the values the traffic was tuned and tested with.
/// </summary>
[Serializable]
public class TrafficProfile
{
    public float maxKmh = 40f;              // km/h
    public float limitFactor = 1f;          // lane / curve speed limit x this (> 1 = speeding)
    public float factorMin = 0.65f, factorMax = 1f;   // each vehicle's own share of the allowed speed: rolled at spawn
    public float accel = 1.6f;              // IDM a, m/s2
    public float brake = 2.5f;              // IDM b (comfortable braking), m/s2
    public float headway = 0.6f;            // IDM T, s (bikes ride close behind each other)
    public float minGap = 0.4f;             // IDM s0, m: gap left standing in a queue (Hanoi bikes wait almost touching)
    public float sideGap = 1f;              // m: a vehicle further than this sideways is not followed (the larger of the pair counts)
    public float patience = 6f;             // s blocked at a junction before forcing the entry
    public float straightBias = 4f;         // weight of going straight at a junction, a turn = 1
    public float lateralSpeed = 1.2f;       // m/s: fastest sideways towards the own place across the lane
    public float lateralAccel = 1.5f;       // m/s2: how hard the sideways speed may change (swerve, straighten up)
    public float maxYaw = 20f;              // deg: the most the nose points off the lane while moving sideways
    public float boldMin = 0f, boldMax = 1f;   // range of the riders' boldness (gap seeking, side gap, paddling into gaps)

    public float MaxSpeed => maxKmh / 3.6f;

    public static TrafficProfile Moto() => new TrafficProfile();
    public static TrafficProfile Car() => new TrafficProfile { maxKmh = 45f, factorMin = 0.75f, headway = 0.9f, minGap = 1f, sideGap = 1.7f, lateralSpeed = 0.6f, lateralAccel = 1f, maxYaw = 8f };
    public TrafficProfile Clone() => (TrafficProfile)MemberwiseClone();
}
