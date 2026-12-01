using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Skill;

/// <summary>
/// Port of <c>src/agents/wave_agent.py</c>: legs held at 0°, arms raised and waving, head turning.
/// Angles are in internal convention, so <c>laj3</c>/<c>laj4</c>/<c>raj2</c> have the opposite sign
/// of the Python script while producing the same physical motion.
/// </summary>
public sealed class WaveSkill : ISkill
{
    private static readonly string[] LegJoints =
        ["llj1", "llj2", "llj3", "llj4", "llj5", "llj6", "rlj1", "rlj2", "rlj3", "rlj4", "rlj5", "rlj6"];

    public string Name => "Wave";

    public bool Interruptible => true;

    public bool IsReady(WorldModel world, BodyModel body) => true;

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

    public bool IsFinished() => false;

    public void Reset()
    {
    }
}
