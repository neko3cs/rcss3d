using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Skill;

/// <summary>Diagnostic skill that deliberately tips the robot over to test fall detection and get-up.</summary>
public sealed class FallTestSkill(string direction) : ISkill
{
    public string Name => $"FallTest({direction})";

    public bool Interruptible => true;

    public bool IsReady(WorldModel world, BodyModel body) => true;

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

    public bool IsFinished() => false;

    public void Reset()
    {
    }
}
