using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Decision;

/// <summary>今サイクルに実行するスキルを選ぶ。関節やプロトコルには関知しない。</summary>
public interface IDecisionMaker
{
    /// <summary>世界状態と身体状態から実行するスキルを選ぶ。</summary>
    ISkill SelectSkill(WorldModel world, BodyModel body);
}

/// <summary>常に <see cref="WaveSkill"/> を選ぶデモ用意思決定器。</summary>
public sealed class WaveDecisionMaker : IDecisionMaker
{
    /// <summary>常に返す手振りスキル。</summary>
    private readonly WaveSkill _wave = new();

    /// <summary>常に <see cref="WaveSkill"/> を返す。</summary>
    public ISkill SelectSkill(WorldModel world, BodyModel body) => _wave;
}
