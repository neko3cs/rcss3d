using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Decision;

/// <summary>
/// Milestone 2 decision maker: waves while standing and gets up when fallen (specification §3 state machine).
/// In beamable play modes (<c>BeforeKickOff</c> / <c>Goal_*</c>) a fallen robot is reset by <c>beam</c> in
/// <c>AgentRuntime</c> instead of getting up (UT <c>naobehavior.cc</c>). Non-interruptible get-ups are kept
/// running to completion by <see cref="SkillExecutor"/>; a get-up that finished while the robot is still down
/// is restarted (it is reset when selected again).
/// </summary>
public sealed class BasicDecisionMaker : IDecisionMaker
{
    private readonly ISkill? _fallTest;
    private bool _fallTestDone;

    public BasicDecisionMaker(RobotType type, string? fallTest = null)
    {
        GetUpFront = new KeyframeSkill("GetUpFront", GetUpMotions.GetUpFront(type.TypeId));
        GetUpBack = new KeyframeSkill("GetUpBack", GetUpMotions.GetUpBack(type.TypeId));
        GetUpSide = new KeyframeSkill("GetUpSide", GetUpMotions.Flip());
        _fallTest = fallTest is not null ? new FallTestSkill(fallTest) : null;
    }

    public ISkill Wave { get; } = new WaveSkill();

    public ISkill GetUpFront { get; }

    public ISkill GetUpBack { get; }

    /// <summary>Rolls from a side onto front/back; the matching get-up is chosen once the posture is re-evaluated.</summary>
    public ISkill GetUpSide { get; }

    public ISkill SelectSkill(WorldModel world, BodyModel body)
    {
        if (world.IsBeamable)
        {
            return Wave;
        }
        if (body.FallState.IsFallen)
        {
            _fallTestDone = true;
        }
        if (_fallTest is not null && !_fallTestDone && body.FallState == FallState.Upright)
        {
            return _fallTest;
        }
        return body.FallState switch
        {
            FallState.FallenFront => GetUpFront,
            FallState.FallenBack => GetUpBack,
            FallState.FallenLeft or FallState.FallenRight => GetUpSide,
            _ => Wave,
        };
    }
}
