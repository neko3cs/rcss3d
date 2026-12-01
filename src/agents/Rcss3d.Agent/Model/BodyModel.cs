using System.Numerics;
using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Model;

public enum FallState
{
    Unknown,
    Upright,

    /// <summary>Lying face down (prone).</summary>
    FallenFront,

    /// <summary>Lying on the back (supine).</summary>
    FallenBack,

    /// <summary>Lying on the left side.</summary>
    FallenLeft,

    /// <summary>Lying on the right side.</summary>
    FallenRight,
}

public static class FallStateExtensions
{
    extension(FallState state)
    {
        public bool IsFallen => state is FallState.FallenFront or FallState.FallenBack or FallState.FallenLeft or FallState.FallenRight;
    }
}

/// <summary>Proprioceptive state of the own robot. FK/IK will be added here later (F-05).</summary>
public sealed class BodyModel(RobotType type)
{
    /// <summary>EMA weight of a new accelerometer sample (UT <c>parser.cc</c> uses 0.1).</summary>
    public const float AccelSmoothing = 0.25f;

    /// <summary>A new posture must be classified this many consecutive cycles before it is committed.</summary>
    public const int ConfirmCycles = 5;

    /// <summary>Smoothed torso z-acceleration below this (m/s²) means the torso is lying down.</summary>
    public const float LyingAccelZ = 5.0f;

    /// <summary>Smoothed torso z-acceleration above this (m/s²) means upright (hysteresis vs. <see cref="LyingAccelZ"/>).</summary>
    public const float UprightAccelZ = 7.5f;

    /// <summary>Minimum horizontal gravity component (m/s²) needed to tell the fall direction (FCP <c>Get_Up.py</c> uses 4).</summary>
    public const float DirectionAccel = 4.0f;

    private readonly Dictionary<string, double> _angles = [];
    private bool _hasAccel;
    private FallState? _pending;
    private int _pendingCount;

    public RobotType Type { get; } = type;

    /// <summary>Current joint angles in degrees (internal convention).</summary>
    public IReadOnlyDictionary<string, double> CurrentAngles => _angles;

    public Vector3 Gyro { get; private set; }

    /// <summary>Raw accelerometer reading of the last frame (server torso frame: x = right, y = front, z = up).</summary>
    public Vector3 Accel { get; private set; }

    /// <summary>Exponentially smoothed <see cref="Accel"/> used for posture classification.</summary>
    public Vector3 FilteredAccel { get; private set; }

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
        if (perception.Accel is { } accel && float.IsFinite(accel.X) && float.IsFinite(accel.Y) && float.IsFinite(accel.Z))
        {
            Accel = accel;
            FilteredAccel = _hasAccel ? Vector3.Lerp(FilteredAccel, accel, AccelSmoothing) : accel;
            _hasAccel = true;
            UpdateFallState(Classify(FilteredAccel));
        }
    }

    /// <summary>
    /// Classifies the posture from the gravity reaction in the torso frame. The server <c>ACC</c> frame is
    /// x = right(+), y = front(+), z = up(+) (FCP <c>World_Parser.py</c>, UT <c>parser.cc</c>): lying face down
    /// puts the reaction along −y, on the back +y, on the right side −x, on the left side +x
    /// (consistent with UT <c>checkfall.cc</c> and FCP <c>Get_Up.py</c>).
    /// Returns <c>null</c> when the reading is ambiguous (e.g. mid-fall or in the hysteresis band).
    /// </summary>
    internal static FallState? Classify(Vector3 accel)
    {
        if (accel.Z > UprightAccelZ)
        {
            return FallState.Upright;
        }
        if (accel.Z >= LyingAccelZ || Math.Max(Math.Abs(accel.X), Math.Abs(accel.Y)) < DirectionAccel)
        {
            return null;
        }
        return Math.Abs(accel.Y) >= Math.Abs(accel.X)
            ? accel.Y < 0 ? FallState.FallenFront : FallState.FallenBack
            : accel.X < 0 ? FallState.FallenRight : FallState.FallenLeft;
    }

    private void UpdateFallState(FallState? candidate)
    {
        if (candidate is null || candidate == FallState)
        {
            _pending = null;
            _pendingCount = 0;
            return;
        }
        if (candidate != _pending)
        {
            _pending = candidate;
            _pendingCount = 0;
        }
        if (++_pendingCount >= ConfirmCycles)
        {
            FallState = candidate.Value;
            _pending = null;
            _pendingCount = 0;
        }
    }
}
