using System.Numerics;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Decision;

/// <summary>GK の行動の種類。</summary>
public enum GoalkeeperActionKind
{
    /// <summary>ボールと自陣ゴール中央を結ぶ線上の待機位置へ移動する。</summary>
    Position,

    /// <summary>シュートの通過点へ横歩きで先回りする（到達まで時間の余裕がある）。</summary>
    Intercept,

    /// <summary>正面に来るシュートを腰を落として止める。</summary>
    BlockCenter,

    /// <summary>左側へ倒れ込んでシュートを止める。</summary>
    DiveLeft,

    /// <summary>右側へ倒れ込んでシュートを止める。</summary>
    DiveRight,

    /// <summary>ペナルティエリア内のボールを安全な方向へ蹴り出す。</summary>
    Clear,
}

/// <summary>GK の行動計画。</summary>
/// <param name="Kind">行動の種類。</param>
/// <param name="Target">移動・ブロックの目標地点（m、自チーム基準）。</param>
/// <param name="FaceYawDeg">向くべき方向（deg、ボールの方向）。</param>
/// <param name="WalkCommand">移動の歩行指令（ダイブ・ブロックでは停止）。</param>
public readonly record struct GoalkeeperPlan(GoalkeeperActionKind Kind, Vector2 Target, double FaceYawDeg, WalkCommand WalkCommand);

/// <summary>
/// GK（背番号 1）専用の行動（ポジショニング・シュート予測によるブロック／ダイビング・ペナルティエリア内のクリア）。
/// 判定はテストしやすい純粋関数で、<see cref="SoccerDecisionMaker"/> がロール割り当て後に呼び出す。座標は自チーム基準（自陣ゴールが −x）。
/// </summary>
public static class GoalkeeperBehavior
{
    /// <summary>自陣ゴール中央（m）。</summary>
    public static Vector2 OwnGoalCenter { get; } = new((float)(-FieldLandmarks.FieldLength / 2.0), 0f);

    /// <summary>ゴール幅の半分（m、仕様 §1.6 のゴール幅 2.1 m）。</summary>
    public const double GoalHalfWidth = 1.05;

    /// <summary>シュートとみなすゴールライン交点の、ゴールポスト外側への余裕（m）。</summary>
    public const double ShotDetectMargin = 0.20;

    /// <summary>シュートとみなすボールの最低速度（m/s）。これ未満の遅い球にはダイブしない。</summary>
    public const double MinShotSpeed = 1.0;

    /// <summary>シュートを予測する時間の上限（s）。</summary>
    public const double MaxShotLookaheadSeconds = 2.5;

    /// <summary>GK のラインへの到達時間がこれ以内（s）ならダイブ／正面ブロックする。</summary>
    public const double DiveTriggerSeconds = 0.8;

    /// <summary>胴体基準の横ずれがこれ以内（m）なら正面ブロックにする。</summary>
    public const double CenterBlockHalfWidth = 0.25;

    /// <summary>ダイブで届く胴体基準の横ずれの上限（m）。</summary>
    public const double MaxDiveReach = 1.35;

    /// <summary>待機位置の x の下限（m、ゴールラインから 0.5 m 前）。</summary>
    public const double PositionMinX = -14.5;

    /// <summary>待機位置の x の上限（m、ペナルティエリア内）。</summary>
    public const double PositionMaxX = -13.4;

    /// <summary>待機位置の y の半幅（m、ゴール幅内）。</summary>
    public const double PositionHalfWidth = 1.0;

    /// <summary>ゴール中央からボールまでの距離に対する、待機位置を前へ出す割合。</summary>
    public const double AdvanceRatio = 0.18;

    /// <summary>ゴール中央から前へ出る距離の下限（m）。</summary>
    public const double MinAdvance = 0.5;

    /// <summary>ゴール中央から前へ出る距離の上限（m）。</summary>
    public const double MaxAdvance = 1.6;

    /// <summary>シュートの通過点を調べる GK のライン x の下限（m）。</summary>
    public const double InterceptLineMinX = -14.8;

    /// <summary>シュートの通過点を調べる GK のライン x の上限（m）。</summary>
    public const double InterceptLineMaxX = -13.2;

    /// <summary>横歩きで目標にこの距離（m）以内まで近づいたら到着とみなす。</summary>
    public const double StrafeArrivalTolerance = 0.10;

    /// <summary>到着後、ボール方向とのずれがこの角度（deg）以内なら足踏みを止める。</summary>
    public const double StrafeFacingToleranceDeg = 10.0;

    /// <summary>目標がこの距離（m）より遠ければ横歩きをやめ、目標へ向かって前進する（チェイス後の帰陣など）。</summary>
    public const double StrafeMaxDistance = 1.5;

    /// <summary>横歩きで前後のずれがこの値（m）で前後指令が最大になる。</summary>
    public const double StrafeForwardSaturation = 0.30;

    /// <summary>横歩きで左右のずれがこの値（m）で左右指令が最大になる。</summary>
    public const double StrafeSidewaysSaturation = 0.20;

    /// <summary>横歩きで向きのずれがこの角度（deg）で旋回指令が最大になる。</summary>
    public const double StrafeTurnSaturationDeg = 30.0;

    /// <summary>クリアでボールから前方へ蹴り出す距離（m、サイド前方）。</summary>
    public const double ClearForward = 6.0;

    /// <summary>クリアでボールから横へ逃がす距離（m、サイド前方）。</summary>
    public const double ClearSideways = 5.0;

    /// <summary>サイドが両方塞がれているときに正面へ蹴り出す距離（m）。</summary>
    public const double ClearStraightForward = 8.0;

    /// <summary>
    /// ボールと自陣ゴール中央を結ぶ線上の待機位置を返す。ゴール中央からボール方向へ距離の <see cref="AdvanceRatio"/>
    /// （[<see cref="MinAdvance"/>, <see cref="MaxAdvance"/>] にクランプ）だけ前へ出てシュート角度を狭め、
    /// x ∈ [<see cref="PositionMinX"/>, <see cref="PositionMaxX"/>]、|y| ≤ <see cref="PositionHalfWidth"/> に収める。
    /// </summary>
    /// <param name="ball">ボール位置（m）。非有限ならゴール正面の既定位置を返す。</param>
    public static Vector2 ComputePosition(Vector2 ball)
    {
        var toBall = ball - OwnGoalCenter;
        var distance = toBall.Length();
        var direction = float.IsFinite(distance) && distance > 1e-4f ? toBall / distance : Vector2.UnitX;
        var advance = Math.Clamp((float.IsFinite(distance) ? distance : 0f) * AdvanceRatio, MinAdvance, MaxAdvance);
        var position = OwnGoalCenter + (direction * (float)advance);
        return new Vector2(
            (float)Math.Clamp(position.X, PositionMinX, PositionMaxX),
            (float)Math.Clamp(position.Y, -PositionHalfWidth, PositionHalfWidth));
    }

    /// <summary>
    /// 世界モデルのボール推定からシュートを判定する。味方から聞いたボール位置は速度を持たないため静止とみなす。
    /// ボールが不明なら <c>null</c>。
    /// </summary>
    /// <param name="world">世界モデル。</param>
    /// <param name="selfPos">GK の位置（m）。</param>
    /// <param name="selfYawDeg">GK の胴体の向き（deg）。</param>
    public static GoalkeeperPlan? EvaluateShot(WorldModel world, Vector2 selfPos, double selfYawDeg) =>
        world.BallPositionEstimate is { } ball
            ? EvaluateShot(ball, world.IsBallFromTeam ? Vector2.Zero : world.Ball.Velocity, selfPos, selfYawDeg)
            : null;

    /// <summary>
    /// ボールがゴール枠（±(<see cref="GoalHalfWidth"/> + <see cref="ShotDetectMargin"/>)）へ <see cref="MaxShotLookaheadSeconds"/> 以内に
    /// <see cref="MinShotSpeed"/> 以上で向かっていればシュートと判定し、GK の x ライン上の通過点への到達時間と胴体基準の横ずれから
    /// 正面ブロック・左右ダイブ・横歩きでの先回り（<see cref="GoalkeeperActionKind.Intercept"/>）を選ぶ。シュートでなければ <c>null</c>。
    /// </summary>
    /// <param name="ballPos">ボール位置（m）。</param>
    /// <param name="ballVel">ボール速度（m/s）。</param>
    /// <param name="selfPos">GK の位置（m）。</param>
    /// <param name="selfYawDeg">GK の胴体の向き（deg）。</param>
    public static GoalkeeperPlan? EvaluateShot(Vector2 ballPos, Vector2 ballVel, Vector2 selfPos, double selfYawDeg)
    {
        if (!float.IsFinite(selfPos.X) || !float.IsFinite(selfPos.Y) || !double.IsFinite(selfYawDeg) || ballVel.Length() < MinShotSpeed)
        {
            return null;
        }
        if (BallPredictor.PredictXCrossing(ballPos, ballVel, OwnGoalCenter.X) is not { } goalCross
            || goalCross.TimeSeconds <= 0.0
            || goalCross.TimeSeconds > MaxShotLookaheadSeconds
            || Math.Abs(goalCross.Y) > GoalHalfWidth + ShotDetectMargin)
        {
            return null;
        }

        var interceptX = Math.Clamp(selfPos.X, InterceptLineMinX, InterceptLineMaxX);
        var crossing = BallPredictor.PredictXCrossing(ballPos, ballVel, interceptX);
        if (crossing is null)
        {
            interceptX = OwnGoalCenter.X;
            crossing = goalCross;
        }
        var (tIntercept, interceptY) = crossing.Value;

        var self = new Pose3D(new Vector3(selfPos, 0f), selfYawDeg, true, 1.0);
        var faceYaw = PathPlanner.DirectionDeg(selfPos, ballPos);
        var torsoY = self.FieldToLevel(new Vector3((float)interceptX, (float)interceptY, 0f)).Y;
        var crossPoint = new Vector2((float)interceptX, (float)interceptY);
        if (tIntercept <= DiveTriggerSeconds && Math.Abs(torsoY) <= MaxDiveReach)
        {
            var kind = Math.Abs(torsoY) <= CenterBlockHalfWidth
                ? GoalkeeperActionKind.BlockCenter
                : torsoY > 0 ? GoalkeeperActionKind.DiveLeft : GoalkeeperActionKind.DiveRight;
            return new GoalkeeperPlan(kind, crossPoint, faceYaw, WalkCommand.Stop);
        }

        var target = new Vector2((float)interceptX, (float)Math.Clamp(interceptY, -GoalHalfWidth, GoalHalfWidth));
        return new GoalkeeperPlan(GoalkeeperActionKind.Intercept, target, faceYaw, ComputeStrafeWalk(self, target, faceYaw));
    }

    /// <summary>
    /// <paramref name="faceYawDeg"/>（ボール方向）への正対を保ちながら <paramref name="target"/> へ移動する、横歩き中心の歩行指令を返す。
    /// 目標のずれを胴体基準 (x, y) に変換して前後・左右へ比例配分し、到着してボール方向を向いていれば停止する。
    /// 目標が <see cref="StrafeMaxDistance"/> より遠ければ <see cref="PathPlanner.ComputeWalkCommand"/> の遠距離モードで前進する。
    /// </summary>
    /// <param name="self">GK の姿勢（推定済みであること）。</param>
    /// <param name="target">目標地点（m）。</param>
    /// <param name="faceYawDeg">向くべき方向（deg）。</param>
    public static WalkCommand ComputeStrafeWalk(Pose3D self, Vector2 target, double faceYawDeg)
    {
        var local = self.FieldToLevel(new Vector3(target, self.Position.Z));
        double x = local.X;
        double y = local.Y;
        var distance = Math.Sqrt((x * x) + (y * y));
        var yawError = Pose3D.NormalizeDeg(faceYawDeg - self.YawDeg);
        if (distance <= StrafeArrivalTolerance && Math.Abs(yawError) <= StrafeFacingToleranceDeg)
        {
            return WalkCommand.Stop;
        }
        if (distance > StrafeMaxDistance)
        {
            return PathPlanner.ComputeWalkCommand(self, target, faceYawDeg, near: false);
        }
        return new WalkCommand(
            distance <= StrafeArrivalTolerance ? 0.0 : Math.Clamp(x / StrafeForwardSaturation, -1.0, 1.0),
            distance <= StrafeArrivalTolerance ? 0.0 : Math.Clamp(y / StrafeSidewaysSaturation, -1.0, 1.0),
            Math.Clamp(yawError / StrafeTurnSaturationDeg, -1.0, 1.0)).Normalize();
    }

    /// <summary>
    /// ペナルティエリア内のボールを蹴り出す先を返す。自陣ゴール方向へは蹴らず、ボールのいる側のサイド前方
    /// （y ≥ 0 なら <c>ball + (6, 5)</c>、y &lt; 0 なら <c>ball + (6, −5)</c>）、塞がれていれば逆サイド前方、
    /// それも塞がれていれば正面遠方 <c>ball + (8, 0)</c> を選ぶ。戻り値の x は必ずボールより大きい。
    /// </summary>
    /// <param name="world">世界モデル（相手選手の位置に使う）。</param>
    /// <param name="ball">ボール位置（m）。</param>
    /// <param name="laneBlockRadius">進路から相手選手がこの距離（m）以内にいれば塞がれているとみなす。既定は <see cref="SoccerDecisionMaker.LaneBlockRadius"/>。</param>
    public static Vector2 SelectClearTarget(WorldModel world, Vector2 ball, double laneBlockRadius = SoccerDecisionMaker.LaneBlockRadius) =>
        SelectClearTarget(ball, world.Opponents.Select(p => p.Position2D).ToList(), laneBlockRadius);

    /// <summary><see cref="SelectClearTarget(WorldModel, Vector2, double)"/> の相手選手位置を直接与える版。</summary>
    /// <param name="ball">ボール位置（m）。</param>
    /// <param name="opponents">相手選手の位置（m）。</param>
    /// <param name="laneBlockRadius">進路から相手選手がこの距離（m）以内にいれば塞がれているとみなす。既定は <see cref="SoccerDecisionMaker.LaneBlockRadius"/>。</param>
    public static Vector2 SelectClearTarget(Vector2 ball, IReadOnlyList<Vector2> opponents, double laneBlockRadius = SoccerDecisionMaker.LaneBlockRadius)
    {
        var side = ball.Y >= 0f ? 1f : -1f;
        Vector2[] candidates =
        [
            ball + new Vector2((float)ClearForward, side * (float)ClearSideways),
            ball + new Vector2((float)ClearForward, -side * (float)ClearSideways),
        ];
        foreach (var candidate in candidates)
        {
            if (!SoccerDecisionMaker.IsLaneBlocked(ball, candidate, opponents, laneBlockRadius))
            {
                return candidate;
            }
        }
        return ball + new Vector2((float)ClearStraightForward, 0f);
    }
}
