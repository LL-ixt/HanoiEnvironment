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
    public float headway = 0.9f;            // IDM T, s
    public float minGap = 1f;               // IDM s0, m
    public float sideGap = 1f;              // m: a vehicle further than this sideways is not followed (the larger of the pair counts)
    public float patience = 6f;             // s blocked at a junction before forcing the entry
    public float straightBias = 4f;         // weight of going straight at a junction, a turn = 1
    public float lateralSpeed = 0.6f;       // m/s towards the own lateral offset (bikes; cars keep the lane centre)

    public float MaxSpeed => maxKmh / 3.6f;

    public static TrafficProfile Moto() => new TrafficProfile();
    public static TrafficProfile Car() => new TrafficProfile { maxKmh = 45f, factorMin = 0.75f, sideGap = 1.7f };
    public TrafficProfile Clone() => (TrafficProfile)MemberwiseClone();
}
