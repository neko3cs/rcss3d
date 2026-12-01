using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Skill;

/// <summary>
/// Runs the selected skill, honouring non-interruptible skills. The skill is reset when switching to it,
/// and also when a finished skill is selected again (e.g. retrying a failed get-up).
/// </summary>
public sealed class SkillExecutor
{
    private ISkill? _current;

    public ISkill? Current => _current;

    public JointTargets Execute(ISkill next, WorldModel world, BodyModel body)
    {
        var keepCurrent = _current is { Interruptible: false } && !_current.IsFinished();
        if (!keepCurrent && (!ReferenceEquals(_current, next) || next.IsFinished()))
        {
            next.Reset();
            _current = next;
        }
        return _current!.Execute(world, body);
    }

    /// <summary>Clears the active skill immediately, even if non-interruptible (used on <c>beam</c>).</summary>
    public void Reset() => _current = null;
}
