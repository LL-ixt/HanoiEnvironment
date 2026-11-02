using UnityEngine;

/// <summary>
/// Plan TB: a named set of traffic behaviour (both profiles + density), Assets/Hanoi/Traffic/Presets. Copied into a
/// TrafficSystem by the window Hanoi/Flyover Test/Traffic/Behaviour; nothing references it at run time.
/// </summary>
public class TrafficPreset : ScriptableObject
{
    public TrafficProfile moto = TrafficProfile.Moto(), car = TrafficProfile.Car();
    public int targetCount = 40;
    [Range(0f, 1f)] public float carShare = 0.15f;
    public Vector2 spawnInterval = new Vector2(1f, 2.5f);

    public void ApplyTo(TrafficSystem s)
    {
        s.motoProfile = moto.Clone();
        s.carProfile = car.Clone();
        s.targetCount = targetCount;
        s.carShare = carShare;
        s.spawnInterval = spawnInterval;
    }

    public void CaptureFrom(TrafficSystem s)
    {
        moto = s.motoProfile.Clone();
        car = s.carProfile.Clone();
        targetCount = s.targetCount;
        carShare = s.carShare;
        spawnInterval = s.spawnInterval;
    }

    public bool Matches(TrafficSystem s) =>
        targetCount == s.targetCount && carShare == s.carShare && spawnInterval == s.spawnInterval &&
        JsonUtility.ToJson(moto) == JsonUtility.ToJson(s.motoProfile) && JsonUtility.ToJson(car) == JsonUtility.ToJson(s.carProfile);
}
