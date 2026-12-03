using System.Globalization;
using System.Numerics;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Decision;

/// <summary>ボールを持ったチェイサーの行動の種類（<see cref="BallActionSelector"/>）。</summary>
public enum BallActionKind
{
    /// <summary>相手ゴールへシュートする。</summary>
    Shoot,

    /// <summary>前方の空いた味方へパスする。</summary>
    Pass,

    /// <summary>ボールを歩いて押し出し、空いたスペースへ運ぶ。</summary>
    Dribble,

    /// <summary>シュート・パス・ドリブルのいずれもできない（または再開・GK のクリア）ので前方へ蹴り出す。</summary>
    Clear,
}

/// <summary>
/// チェイサーの攻撃意図（シュート・パス・ドリブル・クリア）。座標は m・自チーム基準。
/// </summary>
/// <param name="Kind">行動の種類。</param>
/// <param name="Ball">判断に使ったボール位置（転がっていれば迎撃点）。</param>
/// <param name="Target">狙う地点（シュートはゴール内の狙い点、パスは受け手、ドリブルは運ぶ先、クリアは蹴り出す先）。</param>
/// <param name="Kick">使うキックの種類。ドリブルなら <c>null</c>。</param>
/// <param name="ReceiverUnum">パスの受け手の背番号（不明・パス以外なら <c>null</c>）。</param>
public sealed record BallActionPlan(BallActionKind Kind, Vector2 Ball, Vector2 Target, KickKind? Kick, int? ReceiverUnum = null)
{
    /// <summary>キックする行動か（ドリブル以外）。</summary>
    public bool IsKick => Kick is not null;

    /// <summary>RoboViz の注釈に使う短いラベル（例: <c>PASS #9 Pass</c>）。</summary>
    public string Label => Kind switch
    {
        BallActionKind.Shoot => $"SHOOT {Kick}",
        BallActionKind.Pass => ReceiverUnum is { } unum
            ? string.Create(CultureInfo.InvariantCulture, $"PASS #{unum} {Kick}")
            : $"PASS {Kick}",
        BallActionKind.Dribble => "DRIBBLE",
        _ => $"CLEAR {Kick}",
    };
}

/// <summary>RoboViz 描画用に、意思決定器がチェイサーとして選んだ攻撃意図を公開する（任意実装）。</summary>
public interface IBallActionDebugInfo
{
    /// <summary>直近に選んだ攻撃意図。チェイサーでなければ <c>null</c>。</summary>
    BallActionPlan? CurrentBallAction { get; }
}

/// <summary>
/// チェイサーの行動選択（シュート・パス・ドリブル・クリア）とキックの種類の選択。優先順は
/// (1) 射程内・角度内でシュートコースが空いていればシュート（中央が塞がれていれば空いた隅）、
/// (2) 前方の空いた味方がいればパス、(3) 前方にスペースがあればドリブル、(4) どれもなければクリア。
/// シュート・パスでボールに斜めから近づいていれば、回り込みを減らすため横蹴りを選ぶ。
/// </summary>
public static class BallActionSelector
{
    /// <summary>シュートで狙うゴールポストの内側の余裕（m）。隅の狙い点は y = ±(<c>GoalWidth</c>/2 − この値)。</summary>
    public const double ShotPostMargin = 0.35;

    /// <summary>シュートを選ぶボールから狙い点への向きの、相手ゴール方向（+x）からのずれの上限（deg）。</summary>
    public const double ShotMaxAngleDeg = 70.0;

    /// <summary>パスの受け手として使う味方の情報の鮮度（最終更新からの経過時間の上限、s）。</summary>
    public const double TeammateFreshSeconds = 1.5;

    /// <summary>ドリブルの進路として試す、相手ゴール方向からの角度（deg、優先順）。</summary>
    public static IReadOnlyList<double> DribbleAngleCandidatesDeg { get; } = [0.0, 25.0, -25.0, 50.0, -50.0];

    /// <summary>ドリブルの行き先をタッチライン・ゴールラインからこの距離（m）より内側に保つ（相手ゴールの口の前は除く）。</summary>
    public const double DribbleSidelineMargin = 0.5;

    /// <summary>横蹴りを検討する、自機とボールの距離の上限（m）。遠ければ通常どおり回り込む。</summary>
    public const double SideKickSelectDistance = 1.5;

    /// <summary>
    /// 自機とボールの距離がこれ（m）以下なら、横蹴りの判定の基準を自機からボールへの向きではなく胴体の向きにする。
    /// キック領域ではボールが蹴り足の前（胴体の中心線から横）にあるため、自機からボールへの向きは胴体の向きから 25〜56° ずれる。
    /// </summary>
    public const double SideKickUseYawDistance = 0.4;

    /// <summary>横蹴りを選ぶ、自機からボールへの向きと狙う方向とのずれの下限（deg）。</summary>
    public const double SideKickMinAngleDeg = 35.0;

    /// <summary>横蹴りを選ぶ、自機からボールへの向きと狙う方向とのずれの上限（deg）。</summary>
    public const double SideKickMaxAngleDeg = 80.0;

    /// <summary>前サイクルと同じ向きの横蹴りを続けるときに角度範囲を広げる幅（deg、判定のちらつき防止）。</summary>
    public const double SideKickHysteresisDeg = 10.0;

    /// <summary>相手ゴール中央（m、自チーム基準）。</summary>
    private static Vector2 GoalCenter => SoccerDecisionMaker.OpponentGoal;

    /// <summary>
    /// 攻撃意図を選ぶ。
    /// </summary>
    /// <param name="world">世界状態（自己位置・味方・相手）。</param>
    /// <param name="ball">ボール位置（m、転がっていれば迎撃点）。</param>
    /// <param name="selfUnum">自分の背番号（パスの受け手から除外する）。<c>null</c> なら不明。</param>
    /// <param name="tactics">戦術係数。<c>null</c> なら <see cref="TacticsParameters.Default"/>。</param>
    /// <param name="allowDribble">ドリブルを許すか。自チームの再開ではキッカーは必ず蹴るため <c>false</c>。</param>
    /// <param name="allowSideKick">横蹴りを許すか。</param>
    /// <param name="previousKick">前サイクルに選んだキック（横蹴りのヒステリシスに使う）。</param>
    public static BallActionPlan Select(
        WorldModel world,
        Vector2 ball,
        int? selfUnum,
        TacticsParameters? tactics = null,
        bool allowDribble = true,
        bool allowSideKick = true,
        KickKind? previousKick = null)
    {
        var t = tactics ?? TacticsParameters.Default;
        var opponents = world.Opponents.Select(p => p.Position2D).Where(IsFinite).ToList();
        var self = world.SelfPose.HasEstimate ? world.SelfPose.Position2D : (Vector2?)null;
        var selfYaw = world.SelfPose.HasEstimate ? world.SelfPose.YawDeg : (double?)null;

        if (SelectShotTarget(ball, opponents, t) is { } shot)
        {
            var kick = allowSideKick ? SelectSideKick(self, ball, shot, previousKick, selfYaw) ?? KickKind.PowerShot : KickKind.PowerShot;
            return new BallActionPlan(BallActionKind.Shoot, ball, shot, kick);
        }
        if (SelectPassReceiver(world, ball, selfUnum, opponents, t) is { } receiver)
        {
            var kick = allowSideKick ? SelectSideKick(self, ball, receiver.Position, previousKick, selfYaw) ?? KickKind.Pass : KickKind.Pass;
            return new BallActionPlan(BallActionKind.Pass, ball, receiver.Position, kick, receiver.Unum);
        }
        if (allowDribble && SelectDribbleTarget(ball, opponents, t) is { } dribble)
        {
            return new BallActionPlan(BallActionKind.Dribble, ball, dribble, null);
        }
        return new BallActionPlan(BallActionKind.Clear, ball, GoalCenter, KickKind.Basic);
    }

    /// <summary>
    /// シュートの狙い点を選ぶ。ボールから相手ゴール中央が <see cref="TacticsParameters.ShootMaxDistance"/> 以内のとき、
    /// 中央と左右の隅（<see cref="ShotPostMargin"/> 内側）のうち、向きが ±<see cref="ShotMaxAngleDeg"/> 以内で
    /// ボール近く（<see cref="TacticsParameters.ShotBlockCheckDistance"/> 以内）の相手に進路を塞がれていないものから、
    /// 全ての相手（GK を含む）との余裕が最も大きい点を返す（同じなら中央を優先）。無ければ <c>null</c>。
    /// </summary>
    internal static Vector2? SelectShotTarget(Vector2 ball, IReadOnlyList<Vector2> opponents, TacticsParameters t)
    {
        if (Vector2.Distance(ball, GoalCenter) > t.ShootMaxDistance)
        {
            return null;
        }
        var nearOpponents = opponents.Where(o => Vector2.Distance(o, ball) <= t.ShotBlockCheckDistance).ToList();
        var corner = (float)((FieldLandmarks.GoalWidth / 2.0) - ShotPostMargin);
        Vector2[] candidates = [GoalCenter, GoalCenter with { Y = corner }, GoalCenter with { Y = -corner }];
        Vector2? best = null;
        var bestClearance = double.NegativeInfinity;
        foreach (var candidate in candidates)
        {
            if (Math.Abs(PathPlanner.DirectionDeg(ball, candidate)) > ShotMaxAngleDeg
                || SoccerDecisionMaker.IsLaneBlocked(ball, candidate, nearOpponents, t.LaneBlockRadius))
            {
                continue;
            }
            var clearance = LaneClearance(ball, candidate, opponents);
            if (clearance > bestClearance)
            {
                best = candidate;
                bestClearance = clearance;
            }
        }
        return best;
    }

    /// <summary>
    /// パスの受け手を選ぶ。自分以外の、直立中で情報が新しく（<see cref="TeammateFreshSeconds"/> 以内）、ボールより
    /// <see cref="TacticsParameters.PassMinAdvance"/> 以上前にいて距離が [<see cref="TacticsParameters.PassMinDistance"/>,
    /// <see cref="TacticsParameters.PassMaxDistance"/>]、パスの進路が全ての相手から空いている味方のうち、最も前（x が大きい）の選手。
    /// </summary>
    internal static (Vector2 Position, int? Unum)? SelectPassReceiver(
        WorldModel world, Vector2 ball, int? selfUnum, IReadOnlyList<Vector2> opponents, TacticsParameters t)
    {
        (Vector2 Position, int? Unum)? best = null;
        foreach (var mate in world.Teammates)
        {
            var position = mate.Position2D;
            if ((selfUnum is not null && mate.Id == selfUnum)
                || mate.IsFallen
                || world.ServerTime - mate.LastSeenTime > TeammateFreshSeconds
                || !IsFinite(position)
                || position.X < ball.X + t.PassMinAdvance)
            {
                continue;
            }
            var distance = Vector2.Distance(position, ball);
            if (distance < t.PassMinDistance || distance > t.PassMaxDistance
                || SoccerDecisionMaker.IsLaneBlocked(ball, position, opponents, t.LaneBlockRadius))
            {
                continue;
            }
            if (best is not { } b || position.X > b.Position.X)
            {
                best = (position, mate.Id);
            }
        }
        return best;
    }

    /// <summary>
    /// ドリブルの行き先を選ぶ。相手ゴール方向から <see cref="DribbleAngleCandidatesDeg"/> の順に向きを試し、
    /// ボールから <see cref="TacticsParameters.DribbleLookAhead"/> 先までの進路が相手から空いていて、行き先がタッチライン・ゴールラインから
    /// <see cref="DribbleSidelineMargin"/> 内側に収まる（相手ゴールの口の前は除く）最初の向きを返す。正面（0°）なら相手ゴール中央、それ以外は運ぶ先の点。どれも塞がれていれば <c>null</c>。
    /// </summary>
    internal static Vector2? SelectDribbleTarget(Vector2 ball, IReadOnlyList<Vector2> opponents, TacticsParameters t)
    {
        var toGoal = GoalCenter - ball;
        if (toGoal.Length() < 1e-3f)
        {
            return null;
        }
        var baseYaw = PathPlanner.DirectionDeg(ball, GoalCenter);
        var maxY = (float)((FieldLandmarks.FieldWidth / 2.0) - DribbleSidelineMargin);
        var maxX = (float)((FieldLandmarks.FieldLength / 2.0) - DribbleSidelineMargin);
        var goalMouthY = (float)((FieldLandmarks.GoalWidth / 2.0) - ShotPostMargin);
        foreach (var angle in DribbleAngleCandidatesDeg)
        {
            var (sin, cos) = Math.SinCos(double.DegreesToRadians(baseYaw + angle));
            var end = ball + (new Vector2((float)cos, (float)sin) * (float)t.DribbleLookAhead);
            var outsideField = Math.Abs(end.Y) > maxY
                || end.X < -maxX
                || (end.X > maxX && Math.Abs(end.Y) >= goalMouthY); // 相手ゴールの口へは運んでよい
            if (outsideField || SoccerDecisionMaker.IsLaneBlocked(ball, end, opponents, t.LaneBlockRadius))
            {
                continue;
            }
            return angle == 0.0 ? GoalCenter : end;
        }
        return null;
    }

    /// <summary>
    /// 自機がボールへ斜めから近づいているとき、回り込まずに蹴れる横蹴りを返す。自機からボールへの向きに対して狙う方向が左へ
    /// [<see cref="SideKickMinAngleDeg"/>, <see cref="SideKickMaxAngleDeg"/>] ずれていれば <see cref="KickKind.SideLeft"/>、
    /// 右へずれていれば <see cref="KickKind.SideRight"/>（前サイクルと同じ横蹴りなら範囲を <see cref="SideKickHysteresisDeg"/> 広げる）。
    /// 自機の位置が不明・ボールから <see cref="SideKickSelectDistance"/> より遠い・範囲外なら <c>null</c>（前方キック）。
    /// ボールが <see cref="SideKickUseYawDistance"/> 以内で <paramref name="selfYawDeg"/> が分かれば、基準を胴体の向きにする
    /// （蹴り足の前のボールで基準がずれ、整った前方キックや横蹴りを取り消さないため）。
    /// </summary>
    /// <param name="self">自機の位置（m）。不明なら <c>null</c>。</param>
    /// <param name="ball">ボール位置（m）。</param>
    /// <param name="target">狙う地点（m）。</param>
    /// <param name="previousKick">前サイクルに選んだキック。</param>
    /// <param name="selfYawDeg">自機の胴体の向き（deg）。不明なら <c>null</c>（常に自機からボールへの向きを基準にする）。</param>
    public static KickKind? SelectSideKick(Vector2? self, Vector2 ball, Vector2 target, KickKind? previousKick = null, double? selfYawDeg = null)
    {
        if (self is not { } s)
        {
            return null;
        }
        var distance = Vector2.Distance(s, ball);
        var useYaw = selfYawDeg is not null && distance <= SideKickUseYawDistance;
        if ((!useYaw && distance < 1e-3f) || distance > SideKickSelectDistance || Vector2.Distance(ball, target) < 1e-3f)
        {
            return null;
        }
        var reference = useYaw ? selfYawDeg!.Value : PathPlanner.DirectionDeg(s, ball);
        var delta = Pose3D.NormalizeDeg(PathPlanner.DirectionDeg(ball, target) - reference);
        var candidate = delta > 0.0 ? KickKind.SideLeft : KickKind.SideRight;
        var margin = previousKick == candidate ? SideKickHysteresisDeg : 0.0;
        var magnitude = Math.Abs(delta);
        return magnitude >= SideKickMinAngleDeg - margin && magnitude <= SideKickMaxAngleDeg + margin ? candidate : null;
    }

    /// <summary>
    /// 線分 <paramref name="from"/>→<paramref name="to"/> の内側（両端を除く）にある障害物と線分との最短距離（m）。該当が無ければ無限大。
    /// </summary>
    internal static double LaneClearance(Vector2 from, Vector2 to, IEnumerable<Vector2> obstacles)
    {
        var lane = to - from;
        var length = lane.Length();
        if (length < 1e-4f)
        {
            return double.PositiveInfinity;
        }
        var direction = lane / length;
        var clearance = double.PositiveInfinity;
        foreach (var o in obstacles)
        {
            var along = Vector2.Dot(o - from, direction);
            if (along <= 0f || along >= length)
            {
                continue;
            }
            clearance = Math.Min(clearance, Vector2.Distance(from + (direction * along), o));
        }
        return clearance;
    }

    /// <summary>座標が有限か。</summary>
    private static bool IsFinite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);
}
