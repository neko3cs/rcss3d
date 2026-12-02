namespace Rcss3d.Agent.Skill;

/// <summary>
/// 外部 JSON から与える歩行・キック・起き上がりのパラメータ一式。<c>null</c> の項目はロボットタイプ別の既定値を使う。
/// </summary>
/// <param name="Walk">歩行パラメータ（<c>--walk-params</c>）。</param>
/// <param name="Kick">キックパラメータ（<c>--kick-params</c>）。</param>
/// <param name="GetUp">起き上がりパラメータ（<c>--getup-params</c>）。</param>
/// <param name="WalkOverride">歩行スキルそのものの差し替え（<c>--walk-onnx</c> の <see cref="OnnxWalkSkill"/>）。<c>null</c> なら <see cref="WalkSkill"/>。</param>
public sealed record SkillTuning(WalkParameters? Walk = null, KickParameters? Kick = null, GetUpParameters? GetUp = null, IWalkSkill? WalkOverride = null)
{
    /// <summary>全項目が既定値（従来動作）。</summary>
    public static SkillTuning Default { get; } = new();
}
