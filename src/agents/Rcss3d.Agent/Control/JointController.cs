using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Control;

/// <summary>
/// P controller converting target angles (deg) to hinge velocities (rad/s). Targets are clamped to
/// the joint range and velocities to <see cref="MaxVelocity"/>. Every joint of the robot type gets
/// a command each cycle (joints without a target are stopped), because the server keeps applying
/// the last velocity.
/// </summary>
public sealed class JointController(double kp = 0.12, double maxVelocity = 6.0)
{
    /// <summary>Default gain in (rad/s) per degree of error (overridable per cycle by <see cref="JointTargets.Gain"/>).</summary>
    public double Kp { get; } = kp;

    public double MaxVelocity { get; } = Math.Min(maxVelocity, RobotType.ServerMaxJointSpeedRadPerSec);

    public IReadOnlyList<(JointInfo Joint, double Velocity)> ComputeVelocities(
        RobotType type, IReadOnlyDictionary<string, double> currentAngles, JointTargets targets)
    {
        var result = new List<(JointInfo, double)>(type.JointCount);
        var kp = targets.Gain is { } gain && double.IsFinite(gain) && gain > 0.0 ? gain : Kp;
        foreach (var joint in type.Joints)
        {
            var velocity = 0.0;
            if (targets.TryGetValue(joint.Perceptor, out var target)
                && currentAngles.TryGetValue(joint.Perceptor, out var current))
            {
                velocity = Math.Clamp(kp * (joint.Clamp(target) - current), -MaxVelocity, MaxVelocity);
            }
            result.Add((joint, velocity));
        }
        return result;
    }
}
