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

    /// <summary>チーム戦術（F-13）で割り当てられた現在の役割。割り当てていなければ <c>null</c>。</summary>
    TeamRole? CurrentRole { get; }

    /// <summary>割り当てられたフォーメーション枠の目標位置（m、自チーム基準）。チェイサーや未割り当てなら <c>null</c>。</summary>
    Vector2? FormationTarget { get; }
}

/// <summary>FatProxy（F-18）で <c>(proxy kick ...)</c> を出すために、意思決定器がキックの狙いを公開する（任意実装）。</summary>
public interface IKickIntent
{
    /// <summary>今サイクルにキックする方向（deg、自チーム基準のフィールド座標の向き）。キックしないなら <c>null</c>。</summary>
    double? KickDirectionDeg { get; }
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

    /// <summary>チェイサー以外の役割で、割り当てられたフォーメーション位置へ移動している（F-13）。</summary>
    Positioning,

    /// <summary>GK がシュートを正面ブロック・ダイビングで止めている（<see cref="GoalkeeperBehavior"/>）。</summary>
    Diving,
}

/// <summary>
/// サッカーの行動選択（F-12・F-13）。待機 → 起き上がり → ボール探索 → ロール割り当て（<see cref="RoleAssignment"/>）の順に判定し、
/// チェイサーなら回り込み・位置合わせ（F-16）→ キック（シュートまたは前方の空いた味方へのパス）、
/// それ以外の役割ならフォーメーション位置へ移動してボールを向く（仕様 §3 の状態機械）。
/// 味方がいない・自分の背番号が不明なら自分がチェイサーとなり 1 対 1 と同じに動く。
/// プレイモード（<see cref="PlayModeRules"/>）に応じて反則を避ける（仕様 §1.11）: 相手のキックオフ・セットプレーでは GK を含む全員がボールから
/// <see cref="SetPlayRules.OpponentRestartKeepOutRadius"/> の外に留まり、自チームの再開ではキッカー 1 人以外が
/// <see cref="SetPlayRules.OwnRestartSupportDistance"/> 離れ、通常のプレーではチェイサーとサポーター 1 人以外が
/// <see cref="SetPlayRules.CrowdingKeepOutRadius"/> の外に留まる。キックオフの局面では相手陣に入らず、キッカーは二度蹴りしない
/// （<see cref="IsKickOffGuardActive"/>）。
/// キックと起き上がりは中断不可で、<see cref="SkillExecutor"/> が完了まで継続する。首振りは <c>AgentRuntime</c> の <see cref="HeadSkill"/> 上書きに任せる。
/// </summary>
public sealed class SoccerDecisionMaker : IDecisionMaker, IPathDebugInfo, IKickIntent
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

    /// <summary>転がるボールへの到達時間を見積もるときの自機の歩行速度（m/s）。</summary>
    public const double InterceptWalkSpeed = 0.4;

    /// <summary>転がるボールの迎撃点を予測する時間の上限（s）。</summary>
    public const double MaxInterceptSeconds = 4.0;

    /// <summary>フォーメーション位置にこの距離（m）以内まで近づいたら到着とみなす。</summary>
    public const double ArrivalTolerance = 0.25;

    /// <summary>到着後、ボールの方向とのずれがこの角度（deg）以内なら足踏みを止める。</summary>
    public const double FacingToleranceDeg = 15.0;

    /// <summary>キックの進路から相手選手がこの距離（m）以内にいれば進路が塞がれているとみなす。</summary>
    public const double LaneBlockRadius = 0.8;

    /// <summary>シュートの進路を塞ぐか判定する相手選手の、ボールからの距離の上限（m。ゴール前の GK だけで塞がれたとみなさない）。</summary>
    public const double ShotBlockCheckDistance = 4.0;

    /// <summary>パスの最短距離（m）。</summary>
    public const double PassMinDistance = 1.5;

    /// <summary>パスの最長距離（m）。</summary>
    public const double PassMaxDistance = 8.0;

    /// <summary>パスの受け手がボールよりこの距離（m）以上前（相手ゴール側）にいること。</summary>
    public const double PassMinAdvance = 1.0;

    /// <summary>位置合わせで目指すボールの胴体基準位置（m、右足の前。FCP <c>Basic_Kick</c> のキック領域を参考）。</summary>
    public static Vector2 KickBallOffset { get; } = new(0.17f, -0.08f);

    /// <summary>相手ゴール中央（m、自チーム基準）。</summary>
    public static Vector2 OpponentGoal { get; } = new((float)(FieldLandmarks.FieldLength / 2.0), 0f);

    /// <summary>経路計画器。</summary>
    private readonly PathPlanner _planner;

    /// <summary>キック方向に加えるバイアス（deg）。</summary>
    private readonly double _kickDirectionBiasDeg;

    /// <summary>戦術係数（フォーメーション・ロール割り当て・パス判定）。</summary>
    private readonly TacticsParameters _tactics;

    /// <summary>前サイクルでボール後方に回れていたか。</summary>
    private bool _behindBall;

    /// <summary>自分の背番号（<see cref="WorldModel.Unum"/> が未受信のときに使う）。<c>null</c> なら不明。</summary>
    private readonly int? _unum;

    /// <summary>ロボットタイプに合わせたスキルを準備する。</summary>
    /// <param name="type">ロボットタイプ（起き上がり・キック・歩行の選択に使用）。</param>
    /// <param name="planner">経路計画器。<c>null</c> なら既定の回避半径で作成する。</param>
    /// <param name="kickDirectionBiasDeg">
    /// 胴体の向きを狙う方向から左へずらす角度（deg）。キックで球が右へ逸れる場合の補正用（FCP は 22〜29°）。既定 0。
    /// </param>
    /// <param name="unum">
    /// 自分の背番号（1〜11）。サーバーの <c>GS unum</c> を受信するまでのロール割り当てに使う。<c>null</c> で両方とも不明なら
    /// ロール割り当てをせず常にチェイサーとして動く。
    /// </param>
    /// <param name="tuning">外部 JSON 由来のパラメータ。<c>null</c> なら全て既定値。</param>
    /// <param name="tactics">外部 JSON 由来の戦術係数。<c>null</c> なら <see cref="TacticsParameters.Default"/>。</param>
    public SoccerDecisionMaker(RobotType type, PathPlanner? planner = null, double kickDirectionBiasDeg = 0.0, int? unum = null, SkillTuning? tuning = null, TacticsParameters? tactics = null)
    {
        _tactics = tactics ?? TacticsParameters.Default;
        _planner = planner ?? new PathPlanner();
        _unum = unum is >= 1 and <= Formation.SlotCount ? unum : null;
        _kickDirectionBiasDeg = double.IsFinite(kickDirectionBiasDeg) ? kickDirectionBiasDeg : 0.0;
        tuning ??= SkillTuning.Default;
        var getUp = tuning.GetUp;
        var getUpGain = getUp?.Gain ?? KeyframeSkill.DefaultGain;
        GetUpFront = new KeyframeSkill("GetUpFront", GetUpMotions.GetUpFront(type.TypeId, getUp), getUpGain);
        GetUpBack = new KeyframeSkill("GetUpBack", GetUpMotions.GetUpBack(type.TypeId, getUp), getUpGain);
        GetUpSide = new KeyframeSkill("GetUpSide", GetUpMotions.Flip(getUp), getUpGain);
        Kick = new KeyframeSkill("Kick", KickMotions.BasicKick(type.TypeId, tuning.Kick), tuning.Kick?.Gain ?? KeyframeSkill.DefaultGain);
        Walk = tuning.WalkOverride ?? new WalkSkill(tuning.Walk ?? WalkParameters.ForRobotType(type.TypeId));
        DiveLeft = new KeyframeSkill("DiveLeft", GoalkeeperMotions.DiveLeft());
        DiveRight = new KeyframeSkill("DiveRight", GoalkeeperMotions.DiveRight());
        BlockCenter = new KeyframeSkill("BlockCenter", GoalkeeperMotions.BlockCenter());
    }

    /// <summary>GK の左ダイブ（中断不可）。転倒したら通常の起き上がりで復帰する。</summary>
    public ISkill DiveLeft { get; }

    /// <summary>GK の右ダイブ（中断不可）。転倒したら通常の起き上がりで復帰する。</summary>
    public ISkill DiveRight { get; }

    /// <summary>GK の正面ブロック（中断不可）。</summary>
    public ISkill BlockCenter { get; }

    /// <summary>待機中の手振り（脚は伸ばして静止）。</summary>
    public ISkill Wave { get; } = new WaveSkill();

    /// <summary>探索・移動に使う歩行（既定は IK 歩行、<c>--walk-onnx</c> なら ONNX 方策）。指令は毎サイクル更新する。</summary>
    public IWalkSkill Walk { get; }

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

    /// <summary>直近に割り当てられた役割（F-13）。待機・起き上がり・探索中は <c>null</c>。</summary>
    public TeamRole? CurrentRole { get; private set; }

    /// <summary>割り当てられたフォーメーション枠の目標位置。チェイサーや未割り当てなら <c>null</c>。</summary>
    public Vector2? FormationTarget { get; private set; }

    /// <summary>チェイサーとして狙っているキック先（相手ゴールまたはパスの受け手、m）。チェイサーでなければ <c>null</c>。</summary>
    public Vector2? KickTarget { get; private set; }

    /// <summary>キック先が味方（パス）か。</summary>
    public bool IsPassing { get; private set; }

    /// <summary>今サイクルにキックする方向（deg、フィールド座標の向き）。キックを選んでいなければ <c>null</c>。</summary>
    public double? KickDirectionDeg { get; private set; }

    /// <summary>直近のロール割り当て結果。割り当てていなければ <c>null</c>。</summary>
    public RoleAssignmentResult? LastAssignment { get; private set; }

    /// <summary>直近の判定で使ったプレイモードの分類（<see cref="PlayModeRules.Classify"/>）。</summary>
    public PlayModeInfo CurrentPlayMode { get; private set; }

    /// <summary>
    /// キックオフの二度蹴り防止が有効か。自チームのキックオフで自分がキックを選んだ時点から、次のいずれかで解除するまで自分をチェイサー候補から外す
    /// （<see cref="UpdateKickOffGuard"/>）:
    /// (a) プレイモードが自チームのキックオフ・<c>PlayOn</c> 以外になった、
    /// (b) キック後 <see cref="KickOffMissRetrySeconds"/> 経っても自チームのキックオフのまま（サーバーがボールへの接触を認めておらず空振り）、
    /// (c) <c>PlayOn</c> 中に他の選手（味方・相手）がボールから <see cref="KickOffTouchDistance"/> 以内に入った（他者が触れたとみなす）、
    /// (d) キックから <see cref="KickOffDoubleTouchTimeoutSeconds"/> 経過した（1 対 1・味方なしでも固まらないための保険）。
    /// </summary>
    public bool IsKickOffGuardActive => _kickOffKickTime is not null;

    /// <summary>キックオフの二度蹴り防止の最長時間（s）。</summary>
    public const double KickOffDoubleTouchTimeoutSeconds = 6.0;

    /// <summary>キックオフのキック後、この時間（s）経っても自チームのキックオフのままなら空振りとみなし二度蹴り防止を解除する。</summary>
    public const double KickOffMissRetrySeconds = 2.0;

    /// <summary>他の選手がボールからこの距離（m）以内に入ったらボールに触れたとみなし、二度蹴り防止を解除する。</summary>
    public const double KickOffTouchDistance = 0.35;

    /// <summary>キックオフのキッカーの目標・経路の x の上限（m、ハーフウェイライン）。</summary>
    public const double KickOffKickerMaxX = 0.0;

    /// <summary>自チームのキックオフでキックを選んだサーバー時刻（s）。二度蹴り防止が無効なら <c>null</c>。</summary>
    private double? _kickOffKickTime;

    /// <summary>世界状態と身体状態から今サイクルのスキルを選ぶ。</summary>
    public ISkill SelectSkill(WorldModel world, BodyModel body)
    {
        var mode = PlayModeRules.Classify(world.PlayMode, world.Side);
        CurrentPlayMode = mode;
        UpdateKickOffGuard(world, mode);
        var skill = SelectSkillCore(world, body, mode);
        if (ReferenceEquals(skill, Kick) && mode.Phase == PlayPhase.OwnKickOff && _kickOffKickTime is null)
        {
            _kickOffKickTime = world.ServerTime;
        }
        return skill;
    }

    /// <summary>
    /// キックオフの二度蹴り防止（<see cref="IsKickOffGuardActive"/>）の解除条件を評価する。
    /// </summary>
    private void UpdateKickOffGuard(WorldModel world, PlayModeInfo mode)
    {
        if (_kickOffKickTime is not { } kickTime)
        {
            return;
        }
        var elapsed = world.ServerTime - kickTime;
        var release = mode.Phase switch
        {
            PlayPhase.OwnKickOff => elapsed >= KickOffMissRetrySeconds,
            PlayPhase.PlayOn => elapsed >= KickOffDoubleTouchTimeoutSeconds || IsBallTouchedByOther(world),
            _ => true,
        };
        if (release || elapsed < 0.0)
        {
            _kickOffKickTime = null;
        }
    }

    /// <summary>自分以外の選手（味方・相手）がボールから <see cref="KickOffTouchDistance"/> 以内にいるか。</summary>
    private static bool IsBallTouchedByOther(WorldModel world) =>
        world.BallPositionEstimate is { } ball
        && world.OtherPlayers.Any(p => Vector2.Distance(p.Position2D, ball) <= KickOffTouchDistance);

    /// <summary>プレイモードの分類を踏まえて今サイクルのスキルを選ぶ。</summary>
    private ISkill SelectSkillCore(WorldModel world, BodyModel body, PlayModeInfo mode)
    {
        if (world.IsBeamable || mode.Phase == PlayPhase.GameOver)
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

        if (!world.SelfPose.HasEstimate || world.BallPositionEstimate is not { } ballEstimate)
        {
            // 最後にボールが見えた側へ回る（未観測なら左回り）。
            var turn = world.Ball.IsKnown && world.Ball.TorsoPosition.Y < 0f ? -SearchTurn : SearchTurn;
            Walk.TargetCommand = new WalkCommand(0.0, 0.0, turn);
            return Enter(SoccerState.Searching, Walk);
        }

        var selfUnum = world.Unum is >= 1 and <= Formation.SlotCount ? world.Unum : _unum;
        if (selfUnum is not { } unum)
        {
            LastAssignment = null;
            if (mode.IsOpponentRestart)
            {
                return HoldOffForOpponentRestart(world, ballEstimate, TeamRole.Chaser, SetPlayRules.OpponentRestartMarkPosition(ballEstimate), mode);
            }
            if (IsKickOffGuardActive)
            {
                // 二度蹴り防止中は、ボールから密集回避の半径だけ離れて待つ。
                var away = SetPlayRules.ProjectOutsideCircle(world.SelfPose.Position2D, ballEstimate, SetPlayRules.CrowdingKeepOutRadius, world.SelfPose.Position2D);
                return MoveToPosition(world, ballEstimate, TeamRole.Supporter, away, SupportConstraints(world, ballEstimate, mode, keepOutBall: true));
            }
            return Chase(world, ballEstimate, null, mode);
        }
        var ownGoalKick = mode.Phase == PlayPhase.OwnSetPlay && mode.Kind == SetPlayKind.GoalKick;
        var assignment = RoleAssignment.Assign(
            CollectTeam(world, unum),
            ballEstimate,
            _tactics,
            excludeFromChase: IsKickOffGuardActive ? unum : null,
            goalkeeperMayChase: ownGoalKick);
        LastAssignment = assignment;
        var role = assignment.For(unum)!.Value;
        var isGoalkeeperUnum = unum == RoleAssignment.GoalkeeperUnum;

        if (mode.IsOpponentRestart)
        {
            // 相手のキックオフ・セットプレー: 全員（GK・チェイサー役も）ボールから FreeKickDistance + 余裕の外に留まる。
            var keepOut = new KeepOutCircle(ballEstimate, SetPlayRules.OpponentRestartKeepOutRadius);
            if (role.Role == TeamRole.Goalkeeper || (role.Role == TeamRole.Chaser && isGoalkeeperUnum))
            {
                return Goalkeep(world, ballEstimate, keepOut, allowSave: false);
            }
            var target = role.Role == TeamRole.Chaser ? SetPlayRules.OpponentRestartMarkPosition(ballEstimate) : role.Target;
            return HoldOffForOpponentRestart(world, ballEstimate, role.Role, target, mode);
        }

        if (role.Role == TeamRole.Goalkeeper)
        {
            // 通常のプレー中の GK はペナルティエリアで守るため密集回避の対象外。自チームの再開ではキッカーの邪魔をしない距離を保つ。
            return mode.IsOwnRestart
                ? Goalkeep(world, ballEstimate, new KeepOutCircle(ballEstimate, SetPlayRules.OwnRestartSupportDistance), allowSave: false)
                : Goalkeep(world, ballEstimate);
        }
        if (role.Role == TeamRole.Chaser)
        {
            if (isGoalkeeperUnum && (RoleAssignment.IsInOwnPenaltyArea(ballEstimate) || ownGoalKick))
            {
                // エリア内へ飛び込んだ高速シュートはクリアより先にダイブ／ブロックで止め、ルーズボールだけをクリアする。
                // 自チームの再開（ゴールキックなど）はボールが止まっているのでそのままクリアに行く。
                return (mode.IsOwnRestart ? null : SaveShot(world)) ?? Chase(world, ballEstimate, unum, mode, clearing: true);
            }
            return Chase(world, ballEstimate, unum, mode);
        }

        // 密集回避（MaxTouchGroupSize = 2）: 通常のプレーではチェイサーとサポーター 1 人以外、自チームの再開ではキッカー以外がボールから離れる。
        // 二度蹴り防止中のキッカーはサポーターでもボールに寄らない。
        var keepOutBall = mode.IsOwnRestart || IsKickOffGuardActive || assignment.SupporterUnum != unum;
        return MoveToFormation(world, ballEstimate, role, SupportConstraints(world, ballEstimate, mode, keepOutBall));
    }

    /// <summary>
    /// チェイサー以外のフィールドプレーヤーの経路制約: 相手選手（チャージング回避）、<paramref name="keepOutBall"/> ならボール周りの禁止円
    /// （自チームの再開は <see cref="SetPlayRules.OwnRestartSupportDistance"/>、それ以外は <see cref="SetPlayRules.CrowdingKeepOutRadius"/>）、
    /// キックオフの局面なら自陣制限（<see cref="SetPlayRules.KickOffMaxX"/>）。
    /// </summary>
    private static PathConstraints SupportConstraints(WorldModel world, Vector2 ball, PlayModeInfo mode, bool keepOutBall) => new()
    {
        Opponents = OpponentPositions(world),
        KeepOut = keepOutBall
            ? new KeepOutCircle(ball, mode.IsOwnRestart ? SetPlayRules.OwnRestartSupportDistance : SetPlayRules.CrowdingKeepOutRadius)
            : null,
        MaxX = mode.IsKickOffPhase ? SetPlayRules.KickOffMaxX : null,
    };

    /// <summary>相手選手（チーム不明を含む）の位置。</summary>
    private static List<Vector2> OpponentPositions(WorldModel world) => [.. world.Opponents.Select(p => p.Position2D)];

    /// <summary>
    /// 相手のキックオフ・セットプレー中のフィールドプレーヤーの行動: <paramref name="target"/> を禁止円（<see cref="SetPlayRules.OpponentRestartKeepOutRadius"/>）の外へ押し出し、
    /// 禁止円を避ける経路で移動する。禁止円の内側にいれば真っ先に外へ退避する。キックオフなら自陣に留まる。
    /// </summary>
    private ISkill HoldOffForOpponentRestart(WorldModel world, Vector2 ball, TeamRole role, Vector2 target, PlayModeInfo mode)
    {
        var constraints = new PathConstraints
        {
            Opponents = OpponentPositions(world),
            KeepOut = new KeepOutCircle(ball, SetPlayRules.OpponentRestartKeepOutRadius),
            MaxX = mode.IsKickOffPhase ? SetPlayRules.KickOffMaxX : null,
        };
        return MoveToPosition(world, ball, role, target, constraints);
    }

    /// <summary>
    /// GK の行動: <paramref name="allowSave"/> でシュートを検知すれば正面ブロック・左右ダイブ・通過点への横歩きを選び（<see cref="SaveShot"/>）、
    /// 検知しなければボールと自陣ゴール中央を結ぶ線上の待機位置（<see cref="GoalkeeperBehavior.ComputePosition"/>）へボールを向いたまま移動する。
    /// <paramref name="keepOut"/> があれば待機位置を禁止円の外へ押し出し、自機が円の内側にいるか経路が円を横切るなら経路計画で円を避ける。
    /// </summary>
    private ISkill Goalkeep(WorldModel world, Vector2 ballEstimate, KeepOutCircle? keepOut = null, bool allowSave = true)
    {
        if (allowSave && SaveShot(world) is { } save)
        {
            return save;
        }

        var self = world.SelfPose;
        var position = self.Position2D;
        var faceYaw = PathPlanner.DirectionDeg(position, ballEstimate);
        var target = GoalkeeperBehavior.ComputePosition(ballEstimate);
        if (keepOut is { } k)
        {
            target = SetPlayRules.ProjectOutsideCircle(target, k.Center, k.Radius, position);
            if (Vector2.Distance(position, k.Center) < k.Radius
                || PathPlanner.SegmentIntersectsCircle(position, target, k.Center, (float)k.Radius))
            {
                var walkAround = MoveToPosition(world, ballEstimate, TeamRole.Goalkeeper, target, new PathConstraints
                {
                    Opponents = OpponentPositions(world),
                    KeepOut = k,
                });
                return walkAround;
            }
        }
        Walk.TargetCommand = GoalkeeperBehavior.ComputeStrafeWalk(self, target, faceYaw);
        var walk = Enter(SoccerState.Positioning, Walk);
        CurrentTarget = target;
        CurrentRole = TeamRole.Goalkeeper;
        FormationTarget = target;
        return walk;
    }

    /// <summary>
    /// GK のシュート対応: <see cref="GoalkeeperBehavior.EvaluateShot(WorldModel, Vector2, double)"/> がシュートを検知すれば
    /// 正面ブロック・左右ダイブ（<see cref="SoccerState.Diving"/>）または通過点への横歩き（<see cref="SoccerState.Positioning"/>）を返す。
    /// シュートでなければ <c>null</c>。
    /// </summary>
    private ISkill? SaveShot(WorldModel world)
    {
        var self = world.SelfPose;
        if (GoalkeeperBehavior.EvaluateShot(world, self.Position2D, self.YawDeg) is not { } plan)
        {
            return null;
        }
        var dive = plan.Kind switch
        {
            GoalkeeperActionKind.BlockCenter => BlockCenter,
            GoalkeeperActionKind.DiveLeft => DiveLeft,
            GoalkeeperActionKind.DiveRight => DiveRight,
            _ => null,
        };
        ISkill skill;
        if (dive is not null)
        {
            skill = Enter(SoccerState.Diving, dive);
        }
        else
        {
            Walk.TargetCommand = plan.WalkCommand;
            skill = Enter(SoccerState.Positioning, Walk);
        }
        CurrentTarget = plan.Target;
        CurrentRole = TeamRole.Goalkeeper;
        return skill;
    }

    /// <summary>
    /// 自分と、背番号の分かっている味方（視覚・聴覚）をロール割り当ての入力にまとめる。自分は直立中として扱う。
    /// </summary>
    internal static List<TeamPlayer> CollectTeam(WorldModel world, int selfUnum)
    {
        var team = new List<TeamPlayer> { new(selfUnum, world.SelfPose.Position2D, false) };
        foreach (var mate in world.Teammates)
        {
            if (mate.Id is { } id && id != selfUnum)
            {
                team.Add(new TeamPlayer(id, mate.Position2D, mate.IsFallen));
            }
        }
        return team;
    }

    /// <summary>
    /// チェイサーの行動: ボール（転がっていれば迎撃点）の後方へ回り込み、キック先（シュートまたはパス）へ向けて位置と向きが揃えばキックする。
    /// <paramref name="clearing"/> なら GK のクリアとして、キック先を <see cref="GoalkeeperBehavior.SelectClearTarget(WorldModel, Vector2, double)"/> の安全な前方にする。
    /// </summary>
    /// <remarks>
    /// 経路は相手選手を広めに避け正面で減速する（チャージング回避）。自チームのキックオフでは相手陣へ入らないよう x ≤ <see cref="KickOffKickerMaxX"/> に留める。
    /// </remarks>
    private ISkill Chase(WorldModel world, Vector2 ballEstimate, int? selfUnum, PlayModeInfo mode, bool clearing = false)
    {
        var ball = world.IsBallFromTeam ? ballEstimate : InterceptPoint(world.SelfPose.Position2D, world.Ball, ballEstimate);
        var (kickTarget, passing) = clearing
            ? (GoalkeeperBehavior.SelectClearTarget(world, ball, _tactics.LaneBlockRadius), false)
            : SelectKickTarget(world, ball, selfUnum, _tactics);
        var kickYaw = Pose3D.NormalizeDeg(PathPlanner.DirectionDeg(ball, kickTarget) + _kickDirectionBiasDeg);
        if (CanKick(world, kickYaw))
        {
            var kick = Enter(SoccerState.Kicking, Kick);
            SetChaserInfo(kickTarget, passing);
            KickDirectionDeg = kickYaw;
            return kick;
        }

        var obstacles = world.OtherPlayers.Select(p => p.Position2D).ToList();
        var constraints = new PathConstraints
        {
            Opponents = OpponentPositions(world),
            MaxX = mode.Phase == PlayPhase.OwnKickOff ? KickOffKickerMaxX : null,
        };
        var plan = _planner.PlanKickApproach(world.SelfPose, ball, kickTarget, kickYaw, KickBallOffset, obstacles, _behindBall, constraints);
        _behindBall = plan.IsBehindBall;
        Walk.TargetCommand = plan.Path.Command;
        var walk = Enter(SoccerState.Approaching, Walk);
        CurrentTarget = plan.Path.Target;
        CurrentWaypoint = plan.Path.Waypoint;
        SetChaserInfo(kickTarget, passing);
        return walk;
    }

    /// <summary>
    /// チェイサー以外の行動: 割り当てられたフォーメーション位置へ障害物（他選手とボール）を避けて移動し、近づいたらボールの方を向く。
    /// 到着してボールを向いていれば足踏みを止める。<paramref name="constraints"/> の禁止円・自陣制限で目標を補正する。
    /// </summary>
    private ISkill MoveToFormation(WorldModel world, Vector2 ball, AssignedRole role, PathConstraints constraints) =>
        MoveToPosition(world, ball, role.Role, role.Target, constraints);

    /// <summary>
    /// <paramref name="target"/>（<paramref name="constraints"/> で禁止円の外・自陣へ補正したもの）へ障害物（他選手とボール）を避けて移動し、
    /// 近づいたらボールの方を向く。到着してボールを向き、禁止円の外（中心から半径以上）にいれば足踏みを止める。
    /// 禁止円の内側では到着とみなさず、自己位置の誤差で <c>FreeKickDistance</c> を割らないよう半径の外へ出るまで退避を続ける。
    /// </summary>
    private ISkill MoveToPosition(WorldModel world, Vector2 ball, TeamRole role, Vector2 target, PathConstraints constraints)
    {
        var self = world.SelfPose;
        var position = self.Position2D;
        var faceYaw = PathPlanner.DirectionDeg(position, ball);
        List<Vector2> obstacles = [.. world.OtherPlayers.Select(p => p.Position2D), ball];
        var plan = _planner.Plan(self, target, faceYaw, obstacles, constraints);
        var outsideKeepOut = constraints.KeepOut is not { } k || Vector2.Distance(position, k.Center) >= k.Radius;
        var arrived = outsideKeepOut
            && Vector2.Distance(position, plan.Target) <= ArrivalTolerance
            && Math.Abs(Pose3D.NormalizeDeg(faceYaw - self.YawDeg)) <= FacingToleranceDeg;
        Walk.TargetCommand = arrived ? WalkCommand.Stop : plan.Command;
        var walk = Enter(SoccerState.Positioning, Walk);
        CurrentTarget = plan.Target;
        CurrentWaypoint = plan.Waypoint;
        CurrentRole = role;
        FormationTarget = plan.Target;
        return walk;
    }

    /// <summary>
    /// 転がるボールの迎撃点（F-08）: 自機が歩いて届くまでの時間後のボール位置を予測し、それを 3 回反復して詰める。
    /// ボールが止まっていれば現在の位置をそのまま返す。
    /// </summary>
    internal static Vector2 InterceptPoint(Vector2 self, BallState ball, Vector2 current)
    {
        if (!ball.IsMoving)
        {
            return current;
        }
        var target = current;
        for (var i = 0; i < 3; i++)
        {
            var seconds = Math.Min(MaxInterceptSeconds, Vector2.Distance(self, target) / InterceptWalkSpeed);
            target = ball.PredictPosition(seconds) ?? current;
        }
        return target;
    }

    /// <summary>
    /// キック先を選ぶ。ボールから相手ゴールへの進路がボール近くの相手選手に塞がれていなければ相手ゴール。塞がれていれば、
    /// 直立中でボールより <see cref="PassMinAdvance"/> 以上前にいて、距離が [<see cref="PassMinDistance"/>, <see cref="PassMaxDistance"/>]、
    /// パスの進路が空いている味方のうち最も前にいる選手へパスする。該当者がいなければ相手ゴール。
    /// </summary>
    internal static (Vector2 Target, bool IsPass) SelectKickTarget(WorldModel world, Vector2 ball, int? selfUnum, TacticsParameters? tactics = null)
    {
        var t = tactics ?? TacticsParameters.Default;
        var opponents = world.Opponents.Select(p => p.Position2D).ToList();
        var nearOpponents = opponents.Where(o => Vector2.Distance(o, ball) <= t.ShotBlockCheckDistance).ToList();
        if (!IsLaneBlocked(ball, OpponentGoal, nearOpponents, t.LaneBlockRadius))
        {
            return (OpponentGoal, false);
        }
        var receiver = world.Teammates
            .Where(m => m.Id != selfUnum && !m.IsFallen)
            .Select(m => m.Position2D)
            .Where(m => m.X >= ball.X + t.PassMinAdvance)
            .Where(m =>
            {
                var d = Vector2.Distance(m, ball);
                return d >= t.PassMinDistance && d <= t.PassMaxDistance;
            })
            .Where(m => !IsLaneBlocked(ball, m, opponents, t.LaneBlockRadius))
            .OrderByDescending(m => m.X)
            .Cast<Vector2?>()
            .FirstOrDefault();
        return receiver is { } r ? (r, true) : (OpponentGoal, false);
    }

    /// <summary>
    /// <paramref name="from"/> から <paramref name="to"/> への線分上（両端を除く）から <paramref name="laneBlockRadius"/> 以内に障害物があるか。
    /// </summary>
    /// <param name="from">線分の始点（m）。</param>
    /// <param name="to">線分の終点（m）。</param>
    /// <param name="obstacles">障害物（相手選手）の位置。</param>
    /// <param name="laneBlockRadius">進路が塞がれているとみなす距離（m）。既定は <see cref="LaneBlockRadius"/>。</param>
    internal static bool IsLaneBlocked(Vector2 from, Vector2 to, IEnumerable<Vector2> obstacles, double laneBlockRadius = LaneBlockRadius)
    {
        var lane = to - from;
        var length = lane.Length();
        if (length < 1e-4f)
        {
            return false;
        }
        var direction = lane / length;
        foreach (var o in obstacles)
        {
            var along = Vector2.Dot(o - from, direction);
            if (along <= 0f || along >= length)
            {
                continue;
            }
            var perpendicular = Vector2.Distance(from + (direction * along), o);
            if (perpendicular <= laneBlockRadius)
            {
                return true;
            }
        }
        return false;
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

    /// <summary>チェイサーとしての役割とキック先を記録する。</summary>
    private void SetChaserInfo(Vector2 kickTarget, bool passing)
    {
        CurrentRole = TeamRole.Chaser;
        KickTarget = kickTarget;
        IsPassing = passing;
    }

    /// <summary>状態を記録し、目標・役割・キック情報をクリアしてスキルを返す（移動系の状態では呼び出し側が設定し直す）。</summary>
    private ISkill Enter(SoccerState state, ISkill skill)
    {
        State = state;
        CurrentTarget = null;
        CurrentWaypoint = null;
        CurrentRole = null;
        FormationTarget = null;
        KickTarget = null;
        IsPassing = false;
        KickDirectionDeg = null;
        if (state != SoccerState.Approaching)
        {
            _behindBall = false;
        }
        return skill;
    }
}
