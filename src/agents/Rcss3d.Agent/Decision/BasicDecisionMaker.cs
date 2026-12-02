using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Decision;

/// <summary>
/// 基本の意思決定器: 立っている間は手を振り（歩行指令があれば IK 歩行し）、転倒したら起き上がる（仕様 §3 の状態機械）。
/// beam 可能モード（<c>BeforeKickOff</c> / <c>Goal_*</c>）では起き上がらず <c>AgentRuntime</c> の <c>beam</c> でリセットする
/// （UT <c>naobehavior.cc</c>）。中断不可の起き上がりは <see cref="SkillExecutor"/> が完了まで継続し、
/// 完了後も倒れたままなら再選択によりリセットして再試行する。
/// </summary>
public sealed class BasicDecisionMaker : IDecisionMaker
{
    /// <summary>転倒試験スキル（無効なら <c>null</c>）。</summary>
    private readonly ISkill? _fallTest;

    /// <summary>転倒試験で一度倒れたか（以降は試験スキルを選ばない）。</summary>
    private bool _fallTestDone;

    /// <summary>ロボットタイプに合わせた起き上がりスキルを準備する。</summary>
    /// <param name="type">ロボットタイプ（起き上がりモーションの選択に使用）。</param>
    /// <param name="fallTest">診断用の転倒方向。<c>null</c> なら転倒試験なし。</param>
    /// <param name="walkCommand">直立中の歩行指令。<c>null</c> なら歩かずに手を振る。</param>
    /// <param name="tuning">外部 JSON 由来のパラメータ。<c>null</c> なら全て既定値。</param>
    public BasicDecisionMaker(RobotType type, string? fallTest = null, WalkCommand? walkCommand = null, SkillTuning? tuning = null)
    {
        tuning ??= SkillTuning.Default;
        var getUp = tuning.GetUp;
        var getUpGain = getUp?.Gain ?? KeyframeSkill.DefaultGain;
        GetUpFront = new KeyframeSkill("GetUpFront", GetUpMotions.GetUpFront(type.TypeId, getUp), getUpGain);
        GetUpBack = new KeyframeSkill("GetUpBack", GetUpMotions.GetUpBack(type.TypeId, getUp), getUpGain);
        GetUpSide = new KeyframeSkill("GetUpSide", GetUpMotions.Flip(getUp), getUpGain);
        _fallTest = fallTest is not null ? new FallTestSkill(fallTest) : null;
        if (walkCommand is { } command)
        {
            Walk = tuning.WalkOverride ?? new WalkSkill(tuning.Walk ?? WalkParameters.ForRobotType(type.TypeId));
            Walk.TargetCommand = command;
        }
    }

    /// <summary>手を振るデモスキル（既定動作）。</summary>
    public ISkill Wave { get; } = new WaveSkill();

    /// <summary>歩行スキル（F-11 の IK 歩行、または <c>--walk-onnx</c> の ONNX 方策）。歩行指令が無ければ <c>null</c>。</summary>
    public IWalkSkill? Walk { get; }

    /// <summary>うつ伏せからの起き上がり。</summary>
    public ISkill GetUpFront { get; }

    /// <summary>仰向けからの起き上がり。</summary>
    public ISkill GetUpBack { get; }

    /// <summary>横倒しからうつ伏せ／仰向けへ転がる。姿勢の再判定後に対応する起き上がりへ移る。</summary>
    public ISkill GetUpSide { get; }

    /// <summary>プレイモードと転倒状態から今サイクルのスキルを選ぶ。</summary>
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
            FallState.Upright when Walk is not null => Walk,
            _ => Wave,
        };
    }
}
