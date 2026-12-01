using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Skill;

/// <summary>
/// 選択されたスキルを実行する。中断不可スキルは完了まで継続する。スキル切替時と、完了済みスキルの再選択時
/// （失敗した起き上がりの再試行など）にスキルをリセットする。
/// </summary>
public sealed class SkillExecutor
{
    /// <summary>実行中のスキル。</summary>
    private ISkill? _current;

    /// <summary>実行中のスキル（未選択なら <c>null</c>）。</summary>
    public ISkill? Current => _current;

    /// <summary><paramref name="next"/> を選択して 1 サイクル実行し、目標角を返す（中断不可スキル実行中はそちらを優先）。</summary>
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

    /// <summary>中断不可でも実行中のスキルを即座に破棄する（<c>beam</c> 時に使用）。</summary>
    public void Reset() => _current = null;
}
