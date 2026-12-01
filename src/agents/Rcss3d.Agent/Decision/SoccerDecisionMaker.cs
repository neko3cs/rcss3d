using System.Numerics;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Decision;

/// <summary>RoboViz 描画用に、意思決定器が現在向かっている目標を公開する（任意実装）。</summary>
public interface IPathDebugInfo
{
    /// <summary>現在の最終目標地点（m、自チーム基準）。移動していなければ <c>null</c>。</summary>
    Vector2? CurrentTarget { get; }

    /// <summary>現在の中間目標（m、自チーム基準）。移動していなければ <c>null</c>。</summary>
    Vector2? CurrentWaypoint { get; }
}

/// <summary><see cref="SoccerDecisionMaker"/> の状態。</summary>
public enum SoccerState
{
    /// <summary>beam 可能モード・試合終了などで待機している。</summary>
    Waiting,

    /// <summary>転倒から起き上がっている。</summary>
    GettingUp,

    /// <summary>ボール（または自己位置）を見失い、旋回しながら探している。</summary>
    Searching,

    /// <summary>ボール後方のキック位置へ移動している。</summary>
    Approaching,

    /// <summary>キックを実行している。</summary>
    Kicking,
}

/// <summary>
/// 1 対 1 サッカーの基本行動選択（F-12）。待機 → 起き上がり → ボール探索 → 回り込み・位置合わせ（F-16）→ キックの順に判定する
/// （仕様 §3 の状態機械）。キックと起き上がりは中断不可で、<see cref="SkillExecutor"/> が完了まで継続する。
/// 首振りは <c>AgentRuntime</c> の <see cref="HeadSkill"/> 上書きに任せる。
/// </summary>
public sealed class SoccerDecisionMaker : IDecisionMaker, IPathDebugInfo
{
    /// <summary>キックできるボールの胴体基準 x の下限（m）。</summary>
    public const double KickMinX = 0.10;

    /// <summary>キックできるボールの胴体基準 x の上限（m）。</summary>
    public const double KickMaxX = 0.28;

    /// <summary>キックできるボールの胴体基準 y の下限（m、右足の外側）。</summary>
    public const double KickMinY = -0.15;

    /// <summary>キックできるボールの胴体基準 y の上限（m、胴体中心線。実機で位置合わせの誤差を吸収するため広めに取る）。</summary>
    public const double KickMaxY = 0.0;

    /// <summary>キック時に胴体の向きが許される、狙う方向からのずれ（deg）。</summary>
    public const double KickHeadingToleranceDeg = 30.0;

    /// <summary>ボール探索時の旋回指令（速度比）。</summary>
    public const double SearchTurn = 0.5;

    /// <summary>位置合わせで目指すボールの胴体基準位置（m、右足の前。FCP <c>Basic_Kick</c> のキック領域を参考）。</summary>
    public static Vector2 KickBallOffset { get; } = new(0.17f, -0.08f);

    /// <summary>相手ゴール中央（m、自チーム基準）。</summary>
    public static Vector2 OpponentGoal { get; } = new((float)(FieldLandmarks.FieldLength / 2.0), 0f);

    /// <summary>経路計画器。</summary>
    private readonly PathPlanner _planner;

    /// <summary>キック方向に加えるバイアス（deg）。</summary>
    private readonly double _kickDirectionBiasDeg;

    /// <summary>前サイクルでボール後方に回れていたか。</summary>
    private bool _behindBall;

    /// <summary>ロボットタイプに合わせたスキルを準備する。</summary>
    /// <param name="type">ロボットタイプ（起き上がり・キック・歩行の選択に使用）。</param>
    /// <param name="planner">経路計画器。<c>null</c> なら既定の回避半径で作成する。</param>
    /// <param name="kickDirectionBiasDeg">
    /// 胴体の向きを狙う方向から左へずらす角度（deg）。キックで球が右へ逸れる場合の補正用（FCP は 22〜29°）。既定 0。
    /// </param>
    public SoccerDecisionMaker(RobotType type, PathPlanner? planner = null, double kickDirectionBiasDeg = 0.0)
    {
        _planner = planner ?? new PathPlanner();
        _kickDirectionBiasDeg = double.IsFinite(kickDirectionBiasDeg) ? kickDirectionBiasDeg : 0.0;
        GetUpFront = new KeyframeSkill("GetUpFront", GetUpMotions.GetUpFront(type.TypeId));
        GetUpBack = new KeyframeSkill("GetUpBack", GetUpMotions.GetUpBack(type.TypeId));
        GetUpSide = new KeyframeSkill("GetUpSide", GetUpMotions.Flip());
        Kick = new KeyframeSkill("Kick", KickMotions.BasicKick(type.TypeId));
        Walk = new WalkSkill(type);
    }

    /// <summary>待機中の手振り（脚は伸ばして静止）。</summary>
    public ISkill Wave { get; } = new WaveSkill();

    /// <summary>探索・移動に使う IK 歩行。指令は毎サイクル更新する。</summary>
    public WalkSkill Walk { get; }

    /// <summary>右足の前方キック（中断不可）。</summary>
    public ISkill Kick { get; }

    /// <summary>うつ伏せからの起き上がり。</summary>
    public ISkill GetUpFront { get; }

    /// <summary>仰向けからの起き上がり。</summary>
    public ISkill GetUpBack { get; }

    /// <summary>横倒しからうつ伏せ／仰向けへ転がる。</summary>
    public ISkill GetUpSide { get; }

    /// <summary>直近の判定結果の状態。</summary>
    public SoccerState State { get; private set; } = SoccerState.Waiting;

    /// <summary>現在の最終目標地点（回り込み目標またはキック位置）。移動中でなければ <c>null</c>。</summary>
    public Vector2? CurrentTarget { get; private set; }

    /// <summary>現在の中間目標（障害物回避後）。移動中でなければ <c>null</c>。</summary>
    public Vector2? CurrentWaypoint { get; private set; }

    /// <summary>世界状態と身体状態から今サイクルのスキルを選ぶ。</summary>
    public ISkill SelectSkill(WorldModel world, BodyModel body)
    {
        if (world.IsBeamable || world.PlayMode == "GameOver")
        {
            return Enter(SoccerState.Waiting, Wave);
        }
        switch (body.FallState)
        {
            case FallState.FallenFront:
                return Enter(SoccerState.GettingUp, GetUpFront);
            case FallState.FallenBack:
                return Enter(SoccerState.GettingUp, GetUpBack);
            case FallState.FallenLeft or FallState.FallenRight:
                return Enter(SoccerState.GettingUp, GetUpSide);
            case FallState.Unknown:
                return Enter(SoccerState.Waiting, Wave);
        }

        if (!world.IsBallFresh || !world.SelfPose.HasEstimate || world.Ball.FieldPosition is not { } ballField)
        {
            // 最後にボールが見えた側へ回る（未観測なら左回り）。
            var turn = world.Ball.IsKnown && world.Ball.TorsoPosition.Y < 0f ? -SearchTurn : SearchTurn;
            Walk.TargetCommand = new WalkCommand(0.0, 0.0, turn);
            return Enter(SoccerState.Searching, Walk);
        }

        var ball = new Vector2(ballField.X, ballField.Y);
        var kickYaw = Pose3D.NormalizeDeg(PathPlanner.DirectionDeg(ball, OpponentGoal) + _kickDirectionBiasDeg);
        if (CanKick(world, kickYaw))
        {
            return Enter(SoccerState.Kicking, Kick);
        }

        var obstacles = world.OtherPlayers.Select(p => p.Position2D).ToList();
        var plan = _planner.PlanKickApproach(world.SelfPose, ball, OpponentGoal, kickYaw, KickBallOffset, obstacles, _behindBall);
        _behindBall = plan.IsBehindBall;
        Walk.TargetCommand = plan.Path.Command;
        var walk = Enter(SoccerState.Approaching, Walk);
        CurrentTarget = plan.Path.Target;
        CurrentWaypoint = plan.Path.Waypoint;
        return walk;
    }

    /// <summary>
    /// ボールが胴体基準のキック領域（x ∈ [<see cref="KickMinX"/>, <see cref="KickMaxX"/>]、y ∈ [<see cref="KickMinY"/>, <see cref="KickMaxY"/>]）にあり、
    /// 胴体の向きが <paramref name="kickYawDeg"/> から ±<see cref="KickHeadingToleranceDeg"/> 以内ならキックできる。
    /// 向きの判定に自己位置を使うため、自己位置が未推定ならキックしない。
    /// </summary>
    internal static bool CanKick(WorldModel world, double kickYawDeg)
    {
        var ball = world.Ball.TorsoPosition;
        return world.IsBallFresh
            && world.SelfPose.HasEstimate
            && ball.X >= KickMinX && ball.X <= KickMaxX
            && ball.Y >= KickMinY && ball.Y <= KickMaxY
            && Math.Abs(Pose3D.NormalizeDeg(world.SelfPose.YawDeg - kickYawDeg)) <= KickHeadingToleranceDeg;
    }

    /// <summary>状態を記録し、移動以外の状態では目標をクリアしてスキルを返す。</summary>
    private ISkill Enter(SoccerState state, ISkill skill)
    {
        State = state;
        CurrentTarget = null;
        CurrentWaypoint = null;
        if (state != SoccerState.Approaching)
        {
            _behindBall = false;
        }
        return skill;
    }
}
