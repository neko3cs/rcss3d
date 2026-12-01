using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Skill;

/// <summary>転倒検知と起き上がりを試験するため、意図的にロボットを倒す診断用スキル。</summary>
/// <param name="direction">倒す方向（<c>front</c> / <c>back</c> / <c>left</c> / <c>right</c>）。それ以外は目標なし。</param>
public sealed class FallTestSkill(string direction) : ISkill
{
    /// <summary>スキル名（方向付き）。</summary>
    public string Name => $"FallTest({direction})";

    /// <summary>常に中断可能。</summary>
    public bool Interruptible => true;

    /// <summary>常に実行可能。</summary>
    public bool IsReady(WorldModel world, BodyModel body) => true;

    /// <summary>指定方向へ倒れる姿勢の目標角（deg・内部表現）を返す。</summary>
    public JointTargets Execute(WorldModel world, BodyModel body) => direction switch
    {
        "back" => new JointTargets
        {
            Gain = 0.35,
            ["llj5"] = -45.0, ["rlj5"] = -45.0,
            ["llj3"] = 60.0, ["rlj3"] = 60.0,
            ["laj1"] = 90.0, ["raj1"] = 90.0,
        },
        "front" => new JointTargets
        {
            Gain = 0.35,
            ["llj5"] = 70.0, ["rlj5"] = 70.0,
            ["llj3"] = -25.0, ["rlj3"] = -25.0,
            ["laj1"] = -90.0, ["raj1"] = -90.0,
        },
        "left" => new JointTargets
        {
            Gain = 0.35,
            ["llj6"] = -45.0, ["rlj6"] = 25.0,
            ["llj2"] = 45.0, ["rlj2"] = -25.0,
        },
        "right" => new JointTargets
        {
            Gain = 0.35,
            ["llj6"] = 25.0, ["rlj6"] = -45.0,
            ["llj2"] = -25.0, ["rlj2"] = 45.0,
        },
        _ => [],
    };

    /// <summary>終了しない（常に <c>false</c>）。</summary>
    public bool IsFinished() => false;

    /// <summary>状態を持たないため何もしない。</summary>
    public void Reset()
    {
    }
}
