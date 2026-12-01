using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Model;

/// <summary>
/// A hinge joint. <see cref="Min"/>/<see cref="Max"/> are in degrees in the internal
/// (symmetry-corrected) convention.
/// </summary>
public sealed record JointInfo(string Perceptor, string Effector, double Min, double Max)
{
    /// <summary>Creates a joint from the server-convention range (specification §1.4 table).</summary>
    public static JointInfo FromServerRange(string perceptor, string effector, double serverMin, double serverMax) =>
        JointSymmetry.IsFlipped(perceptor)
            ? new JointInfo(perceptor, effector, -serverMax, -serverMin)
            : new JointInfo(perceptor, effector, serverMin, serverMax);

    public double Clamp(double degrees) => Math.Clamp(degrees, Min, Max);
}

/// <summary>Robot-type data (joint set, limits, beam height). See architecture §6-7.</summary>
public sealed class RobotType
{
    /// <summary>Server hinge speed limit (<c>$MaxAbsJointSpeed</c> = 351.77 deg/s).</summary>
    public const double ServerMaxJointSpeedRadPerSec = 6.1395;

    private readonly Dictionary<string, JointInfo> _byPerceptor;

    private RobotType(int typeId, IReadOnlyList<JointInfo> joints, double beamHeight)
    {
        TypeId = typeId;
        Joints = joints;
        BeamHeight = beamHeight;
        _byPerceptor = joints.ToDictionary(j => j.Perceptor);
    }

    public int TypeId { get; }

    public IReadOnlyList<JointInfo> Joints { get; }

    public int JointCount => Joints.Count;

    /// <summary>Recommended height for unofficial beam (FCP <c>Robot.BEAM_HEIGHTS</c>).</summary>
    public double BeamHeight { get; }

    public JointInfo? FindJoint(string perceptor) => _byPerceptor.GetValueOrDefault(perceptor);

    private static readonly double[] BeamHeights = [0.4, 0.43, 0.4, 0.46, 0.4];

    /// <summary>Creates the joint table for NAO hetero type 0–4 (type 4 adds toe joints).</summary>
    public static RobotType Nao(int typeId = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(typeId);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(typeId, 4);

        List<JointInfo> joints =
        [
            JointInfo.FromServerRange("hj1", "he1", -120, 120),
            JointInfo.FromServerRange("hj2", "he2", -45, 45),
            JointInfo.FromServerRange("laj1", "lae1", -120, 120),
            JointInfo.FromServerRange("laj2", "lae2", -1, 95),
            JointInfo.FromServerRange("laj3", "lae3", -120, 120),
            JointInfo.FromServerRange("laj4", "lae4", -90, 1),
            JointInfo.FromServerRange("raj1", "rae1", -120, 120),
            JointInfo.FromServerRange("raj2", "rae2", -95, 1),
            JointInfo.FromServerRange("raj3", "rae3", -120, 120),
            JointInfo.FromServerRange("raj4", "rae4", -1, 90),
            JointInfo.FromServerRange("llj1", "lle1", -90, 1),
            JointInfo.FromServerRange("llj2", "lle2", -25, 45),
            JointInfo.FromServerRange("llj3", "lle3", -25, 100),
            JointInfo.FromServerRange("llj4", "lle4", -130, 1),
            JointInfo.FromServerRange("llj5", "lle5", -45, 75),
            JointInfo.FromServerRange("llj6", "lle6", -45, 25),
            JointInfo.FromServerRange("rlj1", "rle1", -90, 1),
            JointInfo.FromServerRange("rlj2", "rle2", -45, 25),
            JointInfo.FromServerRange("rlj3", "rle3", -25, 100),
            JointInfo.FromServerRange("rlj4", "rle4", -130, 1),
            JointInfo.FromServerRange("rlj5", "rle5", -45, 75),
            JointInfo.FromServerRange("rlj6", "rle6", -25, 45),
        ];
        if (typeId == 4)
        {
            joints.Add(JointInfo.FromServerRange("llj7", "lle7", -1, 70));
            joints.Add(JointInfo.FromServerRange("rlj7", "rle7", -1, 70));
        }
        return new RobotType(typeId, joints, BeamHeights[typeId]);
    }
}
