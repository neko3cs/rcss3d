using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Skill;

/// <summary>
/// デモ用スキル: 脚は 0° 固定、腕を上げて振り、頭を左右に動かす。角度は内部表現（対称補正済み）。
/// </summary>
public sealed class WaveSkill : ISkill
{
    /// <summary>0° に固定する脚の関節。</summary>
    private static readonly string[] LegJoints =
        ["llj1", "llj2", "llj3", "llj4", "llj5", "llj6", "rlj1", "rlj2", "rlj3", "rlj4", "rlj5", "rlj6"];

    /// <summary>スキル名。</summary>
    public string Name => "Wave";

    /// <summary>常に中断可能。</summary>
    public bool Interruptible => true;

    /// <summary>常に実行可能。</summary>
    public bool IsReady(WorldModel world, BodyModel body) => true;

    /// <summary>サーバー時刻に応じた正弦波の目標角を返す。</summary>
    public JointTargets Execute(WorldModel world, BodyModel body)
    {
        var t = world.ServerTime;
        var targets = new JointTargets
        {
            ["hj1"] = 45.0 * Math.Sin(2.0 * t),
            ["hj2"] = 15.0 * Math.Sin(1.5 * t),
            ["laj1"] = 60.0 + 30.0 * Math.Sin(3.0 * t),
            ["laj2"] = 45.0 + 25.0 * Math.Sin(3.0 * t),
            ["laj3"] = 0.0,
            ["laj4"] = 45.0 - 35.0 * Math.Cos(4.0 * t),
            ["raj1"] = 60.0 - 30.0 * Math.Sin(3.0 * t),
            ["raj2"] = 45.0 + 25.0 * Math.Sin(3.0 * t),
            ["raj3"] = 0.0,
            ["raj4"] = 45.0 - 35.0 * Math.Cos(4.0 * t),
        };
        foreach (var joint in LegJoints)
        {
            targets[joint] = 0.0;
        }
        return targets;
    }

    /// <summary>終了しない（常に <c>false</c>）。</summary>
    public bool IsFinished() => false;

    /// <summary>状態を持たないため何もしない。</summary>
    public void Reset()
    {
    }
}
