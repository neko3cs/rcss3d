namespace Rcss3d.Agent.Communication;

/// <summary>
/// Left/right symmetry fix (specification §1.4.1). These joints rotate around an axis opposite
/// to their mirror counterpart, so their sign is flipped on both the perceptor and effector side
/// (FCP <c>Robot.FIX_PERCEPTOR_SET</c>). Only the communication boundary may use this class.
/// </summary>
public static class JointSymmetry
{
    private static readonly HashSet<string> FlippedPerceptors = ["rlj2", "rlj6", "raj2", "laj3", "laj4"];

    public static bool IsFlipped(string perceptor) => FlippedPerceptors.Contains(perceptor);

    /// <summary>Converts between server and internal convention (the operation is its own inverse).</summary>
    public static double Apply(string perceptor, double value) => IsFlipped(perceptor) ? -value : value;
}
