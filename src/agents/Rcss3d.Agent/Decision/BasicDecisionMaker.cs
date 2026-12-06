using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Decision;

/// <summary>
/// 基本の意思決定器: 立っている間は手を振り（歩行指令があれば IK 歩行し）、転倒したら起き上がる（仕様 §3 の状態機械）。
/// beam 可能モード（<c>BeforeKickOff</c> / <c>Goal_*</c>）では起き上がらず <c>AgentRuntime</c> の <c>beam</c> でリセットする
/// （UT <c>naobehavior.cc</c>）。中断不可の起き上がりは <see cref="SkillExecutor"/> が完了まで継続し、
/// 完了後も倒れたままなら再選択によりリセットして再試行する。キック試験（<c>--kick-test</c>）では手を振らずに中腰で立ち、
/// 直立が <see cref="KickTestDelaySeconds"/> 続いたら指定のキックを 1 回だけ蹴る。
/// </summary>
public sealed class BasicDecisionMaker : IDecisionMaker
{
    /// <summary>転倒試験スキル（無効なら <c>null</c>）。</summary>
    private readonly ISkill? _fallTest;

    /// <summary>転倒試験で一度倒れたか（以降は試験スキルを選ばない）。</summary>
    private bool _fallTestDone;

    /// <summary>キック試験で直立が続き始めたサーバー時刻（s）。直立していない・beam 可能なら <c>null</c>。</summary>
    private double? _uprightSince;

    /// <summary>キック試験のキックを蹴り終えたか（以降は中腰で立ち続ける）。</summary>
    private bool _kickTestDone;

    /// <summary>
    /// キック試験で蹴り始めるまでに直立を保つサーバー時間（s）。beam・配置の直後の着地の揺れが収まるのを待つ。
    /// </summary>
    public const double KickTestDelaySeconds = 1.5;

    /// <summary>キック試験の中腰姿勢を 1 回保持する時間（s）。完了後は再選択により繰り返す。</summary>
    public const double StanceHoldSeconds = 0.2;

    /// <summary>ロボットタイプに合わせた起き上がりスキルを準備する。</summary>
    /// <param name="type">ロボットタイプ（起き上がりモーションの選択に使用）。</param>
    /// <param name="fallTest">診断用の転倒方向。<c>null</c> なら転倒試験なし。</param>
    /// <param name="walkCommand">直立中の歩行指令。<c>null</c> なら歩かずに手を振る。</param>
    /// <param name="tuning">外部 JSON 由来のパラメータ。<c>null</c> なら全て既定値。</param>
    /// <param name="kickTest">キック試験で 1 回だけ蹴るキックの種類。<c>null</c> ならキック試験なし。</param>
    public BasicDecisionMaker(RobotType type, string? fallTest = null, WalkCommand? walkCommand = null, SkillTuning? tuning = null, KickKind? kickTest = null)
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
        if (kickTest is { } kind)
        {
            KickTest = new KeyframeSkill($"KickTest({kind})", KickMotions.Create(kind, type.TypeId, tuning.Kick), tuning.Kick?.Gain ?? KeyframeSkill.DefaultGain);
            Stance = new KeyframeSkill("Stance", [new KeyframeSlot(StanceHoldSeconds, KickMotions.StancePose(type.TypeId))]);
        }
    }

    /// <summary>キック試験で 1 回だけ蹴るキック（無効なら <c>null</c>）。</summary>
    public ISkill? KickTest { get; }

    /// <summary>キック試験で蹴る前後に保つ中腰姿勢（キック試験が無効なら <c>null</c>）。手を振らないので重心が揺れない。</summary>
    public ISkill? Stance { get; }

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
        if (KickTest is not null && Stance is not null)
        {
            return SelectKickTestSkill(world, body, KickTest, Stance);
        }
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

    /// <summary>
    /// キック試験のスキルを選ぶ。直立が <see cref="KickTestDelaySeconds"/> 続いたらキックを選び、実行し終えるまで選び続ける
    /// （中腰の保持が中断不可で終わっていない間はキックが始まらないため、1 サイクルだけ選ぶと取りこぼす）。
    /// 蹴り終えた後・待っている間は中腰で立ち、転倒したら起き上がって待ち時間を数え直す。
    /// </summary>
    private ISkill SelectKickTestSkill(WorldModel world, BodyModel body, ISkill kick, ISkill stance)
    {
        if (kick.IsFinished())
        {
            _kickTestDone = true;
        }
        if (world.IsBeamable || body.FallState != FallState.Upright)
        {
            _uprightSince = null;
            return world.IsBeamable ? stance : body.FallState switch
            {
                FallState.FallenFront => GetUpFront,
                FallState.FallenBack => GetUpBack,
                FallState.FallenLeft or FallState.FallenRight => GetUpSide,
                _ => stance,
            };
        }
        if (_uprightSince is null || world.ServerTime < _uprightSince.Value)
        {
            _uprightSince = world.ServerTime;
        }
        return !_kickTestDone && world.ServerTime - _uprightSince.Value >= KickTestDelaySeconds ? kick : stance;
    }
}
