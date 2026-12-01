using System.Numerics;

namespace Rcss3d.Agent.Communication;

public enum TeamSide
{
    Unknown,
    Left,
    Right,
}

/// <summary>Contents of the <c>GS</c> perceptor. Fields absent from a frame are <c>null</c>.</summary>
public sealed record GameStateInfo(
    double? GameTime,
    string? PlayMode,
    int? Unum,
    TeamSide? Side,
    int? ScoreLeft,
    int? ScoreRight);

/// <summary>Foot pressure (<c>FRP</c>), in foot-local coordinates.</summary>
public sealed record ForceResistance(string Name, Vector3 Point, Vector3 Force);

/// <summary>A <c>hear</c> message. <see cref="Direction"/> is <c>null</c> for the agent's own utterance.</summary>
public sealed record HeardMessage(string Team, double Time, double? Direction, string Message);

/// <summary>Everything perceived in one server frame (sense step). Joint angles use the internal (symmetry-corrected) convention.</summary>
public sealed class Perception
{
    public double? ServerTime { get; init; }

    public GameStateInfo? GameState { get; init; }

    /// <summary>Perceptor name (e.g. <c>laj1</c>) → angle in degrees, symmetry-corrected.</summary>
    public required IReadOnlyDictionary<string, double> JointAngles { get; init; }

    /// <summary>Torso angular velocity in deg/s.</summary>
    public Vector3? Gyro { get; init; }

    /// <summary>Torso acceleration in m/s².</summary>
    public Vector3? Accel { get; init; }

    public required IReadOnlyList<ForceResistance> FootForces { get; init; }

    public required IReadOnlyList<HeardMessage> HeardMessages { get; init; }

    /// <summary>Raw <c>See</c> node (camera-relative polar coordinates), or <c>null</c> when vision was not sent this cycle.</summary>
    public SExpNode? Vision { get; init; }

    public bool HasVision => Vision is not null;
}
