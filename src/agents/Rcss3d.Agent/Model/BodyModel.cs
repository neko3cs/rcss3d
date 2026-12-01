using System.Numerics;
using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Model;

public enum FallState
{
    Unknown,
    Upright,
    Fallen,
}

/// <summary>Proprioceptive state of the own robot. FK/IK will be added here later (F-05).</summary>
public sealed class BodyModel(RobotType type)
{
    /// <summary>When torso z-acceleration drops below this (m/s²), the robot is considered lying down.</summary>
    private const float FallenAccelZThreshold = 4.0f;

    private readonly Dictionary<string, double> _angles = [];

    public RobotType Type { get; } = type;

    /// <summary>Current joint angles in degrees (internal convention).</summary>
    public IReadOnlyDictionary<string, double> CurrentAngles => _angles;

    public Vector3 Gyro { get; private set; }

    public Vector3 Accel { get; private set; }

    public FallState FallState { get; private set; }

    public void Update(Perception perception)
    {
        foreach (var (name, angle) in perception.JointAngles)
        {
            _angles[name] = angle;
        }
        if (perception.Gyro is { } gyro)
        {
            Gyro = gyro;
        }
        if (perception.Accel is { } accel)
        {
            Accel = accel;
            FallState = accel.Z < FallenAccelZThreshold ? FallState.Fallen : FallState.Upright;
        }
    }
}
