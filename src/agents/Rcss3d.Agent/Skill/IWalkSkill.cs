namespace Rcss3d.Agent.Skill;

/// <summary>
/// 速度指令（<see cref="WalkCommand"/>）に従う歩行スキル。解析的 IK 歩行（<see cref="WalkSkill"/>）と
/// 学習済み ONNX 方策（<see cref="OnnxWalkSkill"/>）を意思決定層から同じように扱うための抽象。
/// </summary>
public interface IWalkSkill : ISkill
{
    /// <summary>目標の歩行指令。設定時に非有限値の除去と [-1, 1] へのクランプを行う。</summary>
    WalkCommand TargetCommand { get; set; }
}
