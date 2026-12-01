using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Control;

/// <summary>
/// 目標角（deg）をヒンジ速度（rad/s）へ変換する P 制御器。目標は可動範囲、速度は <see cref="MaxVelocity"/> でクランプする。
/// サーバーは最後の速度を適用し続けるため、毎サイクル全関節に指令を出す（目標のない関節は停止）。
/// </summary>
/// <param name="kp">既定ゲイン（(rad/s)/deg）。</param>
/// <param name="maxVelocity">速度上限（rad/s）。サーバー上限を超える値は切り詰める。</param>
public sealed class JointController(double kp = 0.12, double maxVelocity = 6.0)
{
    /// <summary>既定ゲイン（(rad/s)/deg）。<see cref="JointTargets.Gain"/> でサイクルごとに上書き可能。</summary>
    public double Kp { get; } = kp;

    /// <summary>速度上限（rad/s）。<see cref="RobotType.ServerMaxJointSpeedRadPerSec"/> 以下。</summary>
    public double MaxVelocity { get; } = Math.Min(maxVelocity, RobotType.ServerMaxJointSpeedRadPerSec);

    /// <summary>全関節の速度指令（rad/s・内部表現）を計算する。目標または現在角が無い関節は 0。</summary>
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
