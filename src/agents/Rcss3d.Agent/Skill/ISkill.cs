using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Skill;

/// <summary>Target joint angles in degrees (internal convention), keyed by perceptor name.</summary>
public sealed class JointTargets : Dictionary<string, double>;

/// <summary>A motion skill (walk, kick, get-up, ...). Skills only output target angles.</summary>
public interface ISkill
{
    string Name { get; }

    /// <summary>When <c>false</c>, <see cref="SkillExecutor"/> keeps running it until it finishes.</summary>
    bool Interruptible { get; }

    bool IsReady(WorldModel world, BodyModel body);

    JointTargets Execute(WorldModel world, BodyModel body);

    bool IsFinished();

    void Reset();
}
