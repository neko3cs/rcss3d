using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Decision;

/// <summary>Selects the skill to run this cycle. Knows nothing about joints or the protocol.</summary>
public interface IDecisionMaker
{
    ISkill SelectSkill(WorldModel world, BodyModel body);
}

/// <summary>Demo decision maker that always waves (equivalent of <c>wave_agent.py</c>).</summary>
public sealed class WaveDecisionMaker : IDecisionMaker
{
    private readonly WaveSkill _wave = new();

    public ISkill SelectSkill(WorldModel world, BodyModel body) => _wave;
}
