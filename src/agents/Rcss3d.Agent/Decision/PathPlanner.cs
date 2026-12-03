using System.Numerics;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Decision;

/// <summary>経路計画の結果。</summary>
/// <param name="Waypoint">今サイクルに向かう中間目標（m、自チーム基準）。回避不要なら <paramref name="Target"/> と同じ。</param>
/// <param name="Target">最終目標地点（m、自チーム基準）。</param>
/// <param name="TargetYawDeg">最終目標での向き（deg）。</param>
/// <param name="IsAvoiding">障害物を避けるため中間目標を最終目標からずらしたか。</param>
/// <param name="Command">中間目標へ向かう歩行指令（チャージング回避の減速 <paramref name="SpeedScale"/> を適用済み）。</param>
/// <param name="SpeedScale">正面の相手選手に近づいたため前後・左右の指令に掛けた減速率（[0, 1]、減速なしで 1）。</param>
public readonly record struct PathPlan(Vector2 Waypoint, Vector2 Target, double TargetYawDeg, bool IsAvoiding, WalkCommand Command, double SpeedScale = 1.0);

/// <summary>経路が入ってはいけない円（セットプレー中のボール周りなど）。</summary>
/// <param name="Center">中心（m、自チーム基準）。</param>
/// <param name="Radius">半径（m）。</param>
public readonly record struct KeepOutCircle(Vector2 Center, double Radius);

/// <summary>
/// 経路計画の追加制約（反則回避、仕様 §1.11）。既定値（制約なし）なら従来と同じ計画になる。
/// </summary>
public sealed record PathConstraints
{
    /// <summary>制約なし。</summary>
    public static PathConstraints None { get; } = new();

    /// <summary>入ってはいけない円。目標が内側なら円周へ押し出し、自機が内側なら外へ退避し、経路が横切るなら円の接線に沿って回り込む。</summary>
    public KeepOutCircle? KeepOut { get; init; }

    /// <summary>相手選手の位置（m）。<see cref="PathPlanner.OpponentAvoidanceRadius"/> で広めに避け、正面に近づくと減速する（チャージング回避）。</summary>
    public IReadOnlyList<Vector2> Opponents { get; init; } = [];

    /// <summary>目標と中間目標の x の上限（m、キックオフ時の自陣制限）。<c>null</c> なら制限なし。</summary>
    public double? MaxX { get; init; }
}

/// <summary>ボールへのキック位置合わせ計画の結果。</summary>
/// <param name="Path">経路計画の結果（<see cref="PathPlan.Target"/> は回り込み中なら回り込み目標、後方に回れていればキック位置）。</param>
/// <param name="IsBehindBall">ボールの後方（相手ゴールの反対側）に回り込めているか。</param>
/// <param name="KickPosition">ボールを蹴れる胴体の目標位置（m、自チーム基準）。</param>
public readonly record struct KickApproachPlan(PathPlan Path, bool IsBehindBall, Vector2 KickPosition);

/// <summary>
/// 経路計画・障害物回避（F-16）。UT <c>naobehavior.cc</c> の <c>collisionAvoidance</c> に倣い、目標までの進行方向にある
/// 最も近い障害物だけを避ける: 回避半径内なら障害物の左右のうち目標に近い側へ接線方向に回り込み、
/// 衝突半径内ならさらに後退し、回避半径の外でも進路が回避半径をかすめるなら障害物から回避半径だけ離れた点を経由する。
/// 算出した中間目標を全方位歩行の指令（<see cref="WalkCommand"/>）へ変換する。座標はすべて自チーム基準のフィールド座標。
/// 任意の <see cref="PathConstraints"/> で、ボール周りの禁止円・キックオフ時の自陣制限・相手選手へのチャージング回避（広めの回避半径と正面での減速）を加えられる。
/// </summary>
public sealed class PathPlanner
{
    /// <summary>既定の回避半径（m）。障害物中心からこの距離を保って回り込む。</summary>
    public const double DefaultAvoidanceRadius = 0.6;

    /// <summary>既定の衝突半径（m）。これより近い障害物からは回り込みに加えて後退する。</summary>
    public const double DefaultCollisionRadius = 0.3;

    /// <summary>回避半径内で回り込むときに置く中間目標までの距離（m、UT と同じ 1 m）。向きを決めるためだけに使う。</summary>
    public const double DetourDistance = 1.0;

    /// <summary>最終目標がこの距離（m）以内なら、位置合わせしつつ目標向きへ向く全方位制御に切り替える。</summary>
    public const double NearDistance = 0.4;

    /// <summary>遠距離時、目標方向とのずれがこの角度（deg）で旋回指令が最大になる。</summary>
    public const double TurnSaturationDeg = 40.0;

    /// <summary>遠距離時、目標方向とのずれがこの角度（deg）以上なら前進せずその場で向きを変える。</summary>
    public const double MaxHeadingErrorForForwardDeg = 60.0;

    /// <summary>遠距離時、残り距離がこの値（m）以下になると前進指令を比例して弱める。</summary>
    public const double ForwardSaturationDistance = 0.4;

    /// <summary>近距離時、前後のずれがこの値（m）で前後指令が最大になる。</summary>
    public const double NearForwardSaturation = 0.15;

    /// <summary>近距離時、左右のずれがこの値（m）で左右指令が最大になる。</summary>
    public const double NearSidewaysSaturation = 0.10;

    /// <summary>近距離時、向きのずれがこの角度（deg）で旋回指令が最大になる。</summary>
    public const double NearTurnSaturationDeg = 30.0;

    /// <summary>ボール回り込み時にボールの後方へ置く中間目標の距離（m）。</summary>
    public const double CircleApproachDistance = 0.5;

    /// <summary>ボール→相手ゴール軸上で自機がボールよりこの距離（m）以上後ろにいれば「後方に回れた」とみなす。</summary>
    public const double BehindBallEnterMargin = 0.10;

    /// <summary>一度後方に回れた後、ボール→相手ゴール軸上でこの距離（m）より前に出るまでは後方扱いを保つ（ヒステリシス）。</summary>
    public const double BehindBallExitMargin = 0.03;

    /// <summary>相手選手を避ける回避半径の既定の下限（m）。味方より広く取りチャージング（突進）反則を避ける。</summary>
    public const double DefaultOpponentAvoidanceRadius = 0.8;

    /// <summary>正面の相手選手がこの距離（m）以内に入ると前進を減速し始める（チャージング回避）。</summary>
    public const double ChargingSlowdownDistance = 1.2;

    /// <summary>正面の相手選手がこの距離（m）以内なら減速率が最小（<see cref="ChargingMinSpeedScale"/>）になる。</summary>
    public const double ChargingStopDistance = 0.4;

    /// <summary>チャージング回避で掛ける減速率の下限（完全には止まらず、ボールへの寄せは続ける）。</summary>
    public const double ChargingMinSpeedScale = 0.3;

    /// <summary>進行方向からこの角度（deg）以内にいる相手選手を「正面」とみなす。</summary>
    public const double ChargingHeadOnHalfAngleDeg = 35.0;

    /// <summary>禁止円の内側から退避するとき、円周からさらに離す距離（m）。</summary>
    public const double KeepOutEscapeMargin = 0.2;

    /// <summary>禁止円の円周付近で回り込むとき、1 サイクルの中間目標を円周に沿って進める最小角度（deg）。</summary>
    public const double KeepOutArcStepDeg = 25.0;

    /// <summary>ゼロ除算・方向不定を避けるための距離の下限（m）。</summary>
    private const float Epsilon = 1e-4f;

    /// <summary>回避半径・衝突半径を指定して作成する。</summary>
    /// <param name="avoidanceRadius">回避半径（m、正の有限値）。</param>
    /// <param name="collisionRadius">衝突半径（m、正の有限値かつ回避半径以下）。</param>
    /// <exception cref="ArgumentOutOfRangeException">半径が正の有限値でない、または衝突半径が回避半径を超える。</exception>
    public PathPlanner(double avoidanceRadius = DefaultAvoidanceRadius, double collisionRadius = DefaultCollisionRadius)
    {
        if (!double.IsFinite(avoidanceRadius) || avoidanceRadius <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(avoidanceRadius), avoidanceRadius, "Avoidance radius must be positive and finite.");
        }
        if (!double.IsFinite(collisionRadius) || collisionRadius <= 0.0 || collisionRadius > avoidanceRadius)
        {
            throw new ArgumentOutOfRangeException(nameof(collisionRadius), collisionRadius, "Collision radius must be positive, finite and not larger than the avoidance radius.");
        }
        AvoidanceRadius = avoidanceRadius;
        CollisionRadius = collisionRadius;
    }

    /// <summary>回避半径（m）。</summary>
    public double AvoidanceRadius { get; }

    /// <summary>衝突半径（m）。</summary>
    public double CollisionRadius { get; }

    /// <summary>相手選手の回避半径（m）。<see cref="AvoidanceRadius"/> と <see cref="DefaultOpponentAvoidanceRadius"/> の大きい方。</summary>
    public double OpponentAvoidanceRadius => Math.Max(AvoidanceRadius, DefaultOpponentAvoidanceRadius);

    /// <summary>
    /// 障害物を避けながら <paramref name="target"/> へ向かう中間目標と歩行指令を計算する。
    /// 回避中または最終目標が遠い間は中間目標の方向へ向きながら前進し、近ければ位置を合わせつつ <paramref name="targetYawDeg"/> へ向く。
    /// <paramref name="constraints"/> があれば、x の上限・禁止円（目標の押し出し・退避・回り込み）・相手選手の広めの回避と正面での減速を加える。
    /// </summary>
    /// <param name="self">自機の姿勢（推定済みであること）。</param>
    /// <param name="target">最終目標地点（m）。</param>
    /// <param name="targetYawDeg">最終目標での向き（deg）。</param>
    /// <param name="obstacles">障害物の中心位置（m。他選手や回り込み時のボール）。非有限値は無視する。</param>
    /// <param name="constraints">反則回避の追加制約。<c>null</c> なら制約なし（従来どおり）。</param>
    public PathPlan Plan(Pose3D self, Vector2 target, double targetYawDeg, IReadOnlyList<Vector2> obstacles, PathConstraints? constraints = null)
    {
        var c = constraints ?? PathConstraints.None;
        var position = self.Position2D;
        if (c.MaxX is { } maxX)
        {
            target = SetPlayRules.ClampToOwnHalf(target, maxX);
        }
        Vector2? keepOutWaypoint = null;
        var escaping = false;
        if (c.KeepOut is { } keepOut)
        {
            target = SetPlayRules.ProjectOutsideCircle(target, keepOut.Center, keepOut.Radius, position, c.MaxX);
            (keepOutWaypoint, escaping) = KeepOutWaypoint(position, target, keepOut, c.MaxX);
        }

        var goal = keepOutWaypoint ?? target;
        // 禁止円からの退避中は、他選手の回避で円の内側へ戻されないよう退避点へまっすぐ向かう。
        var waypoint = escaping ? goal : AvoidObstacles(position, goal, obstacles, c.Opponents);
        if (c.MaxX is { } limit)
        {
            waypoint = SetPlayRules.ClampToOwnHalf(waypoint, limit);
        }
        var avoiding = waypoint != target;
        var near = !avoiding && Vector2.Distance(position, target) <= NearDistance;
        var command = ComputeWalkCommand(self, waypoint, targetYawDeg, near);
        var scale = near ? 1.0 : ChargingSpeedScale(position, waypoint, c.Opponents);
        if (scale < 1.0)
        {
            command = command with { Forward = command.Forward * scale, Sideways = command.Sideways * scale };
        }
        return new PathPlan(waypoint, target, targetYawDeg, avoiding, command, scale);
    }

    /// <summary>
    /// チャージング回避の減速率: 進行方向（自機→<paramref name="waypoint"/>）から ±<see cref="ChargingHeadOnHalfAngleDeg"/> 以内で
    /// <see cref="ChargingSlowdownDistance"/> 以内にいる相手選手のうち最も近いものとの距離に応じ、
    /// <see cref="ChargingStopDistance"/> で <see cref="ChargingMinSpeedScale"/>、<see cref="ChargingSlowdownDistance"/> で 1 となるよう線形に減速する。
    /// 該当者がいなければ 1。
    /// </summary>
    /// <param name="self">自機の位置（m）。</param>
    /// <param name="waypoint">向かう中間目標（m）。</param>
    /// <param name="opponents">相手選手の位置（m）。非有限値は無視する。</param>
    public static double ChargingSpeedScale(Vector2 self, Vector2 waypoint, IReadOnlyList<Vector2> opponents)
    {
        var heading = waypoint - self;
        var headingLength = heading.Length();
        if (headingLength < Epsilon || opponents.Count == 0)
        {
            return 1.0;
        }
        heading /= headingLength;
        var cosLimit = Math.Cos(double.DegreesToRadians(ChargingHeadOnHalfAngleDeg));
        var scale = 1.0;
        foreach (var opponent in opponents)
        {
            if (!float.IsFinite(opponent.X) || !float.IsFinite(opponent.Y))
            {
                continue;
            }
            var toOpponent = opponent - self;
            var distance = toOpponent.Length();
            if (distance < Epsilon || distance > ChargingSlowdownDistance || Vector2.Dot(toOpponent, heading) / distance < cosLimit)
            {
                continue;
            }
            var ratio = Math.Clamp((distance - ChargingStopDistance) / (ChargingSlowdownDistance - ChargingStopDistance), 0.0, 1.0);
            scale = Math.Min(scale, ChargingMinSpeedScale + ((1.0 - ChargingMinSpeedScale) * ratio));
        }
        return scale;
    }

    /// <summary>
    /// 禁止円に対する中間目標。自機が円の内側なら中心から自機の方向（重なれば目標の方向）へ円周 + <see cref="KeepOutEscapeMargin"/> の点へ退避する。
    /// 外側で自機→目標の線分が円を横切るなら、目標に近い側の接線点（円周付近では円周に沿って <see cref="KeepOutArcStepDeg"/> 先の点）を経由する。
    /// 横切らなければ <c>null</c>。
    /// <paramref name="maxX"/> があれば退避点を x ≤ <paramref name="maxX"/> に収め、目標側の接線点が上限を超えるなら反対側（自陣側）の接線点で回り込む
    /// （後から x を切って中間目標が円の内側へ押し戻されないように）。
    /// </summary>
    /// <param name="self">自機の位置（m）。</param>
    /// <param name="target">最終目標（m、円の外であること）。</param>
    /// <param name="keepOut">禁止円。</param>
    /// <param name="maxX">x の上限（m、キックオフ時の自陣制限）。<c>null</c> なら制限なし。</param>
    internal static (Vector2? Waypoint, bool Escaping) KeepOutWaypoint(Vector2 self, Vector2 target, KeepOutCircle keepOut, double? maxX = null)
    {
        var center = keepOut.Center;
        var radius = (float)keepOut.Radius;
        var fromCenter = self - center;
        var distance = fromCenter.Length();
        if (distance < radius)
        {
            // 中心→自機の方向へ出るのが最短。ライン際でフィールド外になるなら、円周上で自機に近いフィールド内の点へ出る。
            return (SetPlayRules.ProjectOutsideCircle(self, center, radius + KeepOutEscapeMargin, target, maxX), true);
        }
        if (!SegmentIntersectsCircle(self, target, center, radius))
        {
            return (null, false);
        }

        var u = fromCenter / distance;
        var targetDirection = target - center;
        var cross = (u.X * targetDirection.Y) - (u.Y * targetDirection.X);
        var sign = cross >= 0f ? 1.0 : -1.0;
        var tangentAngle = Math.Acos(Math.Clamp(radius / distance, -1.0, 1.0));
        var stepAngle = double.DegreesToRadians(KeepOutArcStepDeg);
        var targetAngle = Math.Atan2(targetDirection.Y, targetDirection.X);
        var selfAngle = Math.Atan2(u.Y, u.X);
        var waypoint = TangentPoint(sign);
        if (maxX is { } limit && waypoint.X > limit)
        {
            // 目標側の接線点が相手陣側なら、自陣側の接線点で回り込む（両方とも超えるなら x の小さい方）。
            var opposite = TangentPoint(-sign);
            if (opposite.X < waypoint.X)
            {
                waypoint = opposite;
            }
        }
        return (waypoint, false);

        Vector2 TangentPoint(double side)
        {
            // 円周付近では円周に沿って一歩進めるが、目標の角度を追い越して往復しないよう、一歩は目標までの角度差で頭打ちにする。
            var gap = side * (targetAngle - selfAngle);
            gap -= 2.0 * Math.PI * Math.Floor(gap / (2.0 * Math.PI));
            var angle = Math.Max(tangentAngle, Math.Min(stepAngle, gap));
            // 一歩進めるときは、中間目標を自機位置での接線上（半径 r / cos θ）に置き、経路が円の内側を通らないようにする。
            var waypointRadius = angle > tangentAngle ? radius / Math.Cos(angle) : radius;
            var (s, c) = Math.SinCos(side * angle);
            var rotated = new Vector2((float)((c * u.X) - (s * u.Y)), (float)((s * u.X) + (c * u.Y)));
            return center + (rotated * (float)waypointRadius);
        }
    }

    /// <summary>線分 <paramref name="from"/>→<paramref name="to"/> が中心 <paramref name="center"/>・半径 <paramref name="radius"/> の円の内側を通るか。</summary>
    internal static bool SegmentIntersectsCircle(Vector2 from, Vector2 to, Vector2 center, float radius)
    {
        var segment = to - from;
        var lengthSquared = segment.LengthSquared();
        var t = lengthSquared < Epsilon * Epsilon ? 0f : Math.Clamp(Vector2.Dot(center - from, segment) / lengthSquared, 0f, 1f);
        return Vector2.Distance(from + (segment * t), center) < radius - 1e-3f;
    }

    /// <summary>
    /// ボールを相手ゴールへ蹴れる位置へ向かう計画を立てる。自機がボールの後方にいなければ（ボールより相手ゴール側や真横の手前）、
    /// ボールを障害物に加えて避けながらボール後方 <see cref="CircleApproachDistance"/> の点へ回り込み、
    /// 後方に回れたらキック位置（ボールが胴体基準で <paramref name="ballOffsetInTorso"/> に来る位置）へ直接寄せる。
    /// </summary>
    /// <param name="self">自機の姿勢（推定済みであること）。</param>
    /// <param name="ball">ボール位置（m）。</param>
    /// <param name="goal">狙うゴール中央（m）。</param>
    /// <param name="kickYawDeg">キック時の胴体の向き（deg）。</param>
    /// <param name="ballOffsetInTorso">キック時のボールの胴体基準位置（m、x = 前, y = 左）。</param>
    /// <param name="obstacles">ボール以外の障害物（m）。</param>
    /// <param name="wasBehindBall">前サイクルで後方に回れていたか（判定のヒステリシスに使う）。</param>
    /// <param name="constraints">反則回避の追加制約（相手選手のチャージング回避など）。<c>null</c> なら制約なし。</param>
    public KickApproachPlan PlanKickApproach(
        Pose3D self,
        Vector2 ball,
        Vector2 goal,
        double kickYawDeg,
        Vector2 ballOffsetInTorso,
        IReadOnlyList<Vector2> obstacles,
        bool wasBehindBall = false,
        PathConstraints? constraints = null)
    {
        var kickPosition = ComputeKickPosition(ball, kickYawDeg, ballOffsetInTorso);
        var behind = IsBehindBall(self.Position2D, ball, goal, wasBehindBall ? BehindBallExitMargin : BehindBallEnterMargin);
        var path = behind
            ? Plan(self, kickPosition, kickYawDeg, obstacles, constraints)
            : Plan(self, ComputeKickApproachTarget(ball, goal, CircleApproachDistance), kickYawDeg, [.. obstacles, ball], constraints);
        return new KickApproachPlan(path, behind, kickPosition);
    }

    /// <summary>
    /// 進行方向（目標との角度が 90° 未満）にあり目標より近い障害物のうち最も近いものを避ける中間目標を返す。
    /// 避ける必要がなければ <paramref name="target"/> をそのまま返す。
    /// </summary>
    /// <param name="self">自機の位置（m）。</param>
    /// <param name="target">最終目標地点（m）。</param>
    /// <param name="obstacles">障害物の中心位置（m）。非有限値や自機と重なる点は無視する。</param>
    public Vector2 AvoidObstacles(Vector2 self, Vector2 target, IReadOnlyList<Vector2> obstacles) =>
        AvoidObstacles(self, target, obstacles, []);

    /// <summary>
    /// <see cref="AvoidObstacles(Vector2, Vector2, IReadOnlyList{Vector2})"/> に加え、相手選手 <paramref name="opponents"/> を
    /// 広めの回避半径 <see cref="OpponentAvoidanceRadius"/> で避ける。同じ位置が両方にあれば相手選手として扱う。
    /// </summary>
    /// <param name="self">自機の位置（m）。</param>
    /// <param name="target">最終目標地点（m）。</param>
    /// <param name="obstacles">障害物の中心位置（m）。非有限値や自機と重なる点は無視する。</param>
    /// <param name="opponents">相手選手の位置（m）。</param>
    public Vector2 AvoidObstacles(Vector2 self, Vector2 target, IReadOnlyList<Vector2> obstacles, IReadOnlyList<Vector2> opponents)
    {
        var toTarget = target - self;
        var targetDistance = toTarget.Length();
        if (targetDistance < Epsilon)
        {
            return target;
        }

        Vector2? closest = null;
        var closestDistance = float.PositiveInfinity;
        var closestRadius = AvoidanceRadius;
        Consider(opponents, OpponentAvoidanceRadius);
        Consider(obstacles, AvoidanceRadius);
        return closest is { } o ? Correct(self, target, o, closestDistance, closestRadius) : target;

        void Consider(IReadOnlyList<Vector2> points, double radius)
        {
            foreach (var obstacle in points)
            {
                if (!float.IsFinite(obstacle.X) || !float.IsFinite(obstacle.Y))
                {
                    continue;
                }
                var toObstacle = obstacle - self;
                var distance = toObstacle.Length();
                if (distance < Epsilon || distance > targetDistance || Vector2.Dot(toObstacle, toTarget) <= 0f)
                {
                    continue;
                }
                if (distance < closestDistance)
                {
                    closest = obstacle;
                    closestDistance = distance;
                    closestRadius = radius;
                }
            }
        }
    }

    /// <summary>
    /// 中間目標と目標向きから歩行指令を計算する。
    /// 遠距離モードは中間目標の方向へ旋回し、ずれが小さいほど強く前進する（ずれが <see cref="MaxHeadingErrorForForwardDeg"/> 以上なら旋回のみ）。
    /// 近距離モードは胴体基準の前後・左右のずれと目標向きとのずれに比例した全方位指令を出す。
    /// </summary>
    /// <param name="self">自機の姿勢。</param>
    /// <param name="waypoint">中間目標（m）。</param>
    /// <param name="targetYawDeg">近距離モードで合わせる向き（deg）。</param>
    /// <param name="near">近距離（位置合わせ）モードか。</param>
    public static WalkCommand ComputeWalkCommand(Pose3D self, Vector2 waypoint, double targetYawDeg, bool near)
    {
        var relative = self.FieldToLevel(new Vector3(waypoint, self.Position.Z));
        double x = relative.X;
        double y = relative.Y;
        if (near)
        {
            var yawError = Pose3D.NormalizeDeg(targetYawDeg - self.YawDeg);
            return new WalkCommand(
                Saturate(x, NearForwardSaturation),
                Saturate(y, NearSidewaysSaturation),
                Saturate(yawError, NearTurnSaturationDeg)).Normalize();
        }

        var heading = double.RadiansToDegrees(Math.Atan2(y, x));
        var distance = Math.Sqrt((x * x) + (y * y));
        var forward = Math.Abs(heading) >= MaxHeadingErrorForForwardDeg
            ? 0.0
            : (1.0 - (Math.Abs(heading) / MaxHeadingErrorForForwardDeg)) * Math.Min(1.0, distance / ForwardSaturationDistance);
        return new WalkCommand(forward, 0.0, Saturate(heading, TurnSaturationDeg)).Normalize();
    }

    /// <summary>ボールの後方（相手ゴールの反対側）、ボール→ゴール軸上で距離 <paramref name="distance"/> の点を返す。</summary>
    /// <param name="ball">ボール位置（m）。</param>
    /// <param name="goal">狙うゴール中央（m）。ボールと重なる場合は +x 方向を狙うとみなす。</param>
    /// <param name="distance">ボールからの距離（m）。</param>
    public static Vector2 ComputeKickApproachTarget(Vector2 ball, Vector2 goal, double distance = CircleApproachDistance) =>
        ball - (GoalDirection(ball, goal) * (float)distance);

    /// <summary>向き <paramref name="kickYawDeg"/> の胴体から見てボールが <paramref name="ballOffsetInTorso"/> に来る胴体位置を返す。</summary>
    /// <param name="ball">ボール位置（m）。</param>
    /// <param name="kickYawDeg">キック時の胴体の向き（deg）。</param>
    /// <param name="ballOffsetInTorso">ボールの胴体基準位置（m、x = 前, y = 左）。</param>
    public static Vector2 ComputeKickPosition(Vector2 ball, double kickYawDeg, Vector2 ballOffsetInTorso)
    {
        var (s, c) = Math.SinCos(double.DegreesToRadians(kickYawDeg));
        var rotated = new Vector2(
            (float)((c * ballOffsetInTorso.X) - (s * ballOffsetInTorso.Y)),
            (float)((s * ballOffsetInTorso.X) + (c * ballOffsetInTorso.Y)));
        return ball - rotated;
    }

    /// <summary>自機がボール→ゴール軸上でボールより <paramref name="margin"/> 以上後ろにいるか。</summary>
    /// <param name="self">自機の位置（m）。</param>
    /// <param name="ball">ボール位置（m）。</param>
    /// <param name="goal">狙うゴール中央（m）。</param>
    /// <param name="margin">必要な後方距離（m）。</param>
    public static bool IsBehindBall(Vector2 self, Vector2 ball, Vector2 goal, double margin = BehindBallEnterMargin) =>
        Vector2.Dot(self - ball, GoalDirection(ball, goal)) <= -margin;

    /// <summary><paramref name="from"/> から <paramref name="to"/> への方向（deg、+x から反時計回り）。</summary>
    public static double DirectionDeg(Vector2 from, Vector2 to) =>
        double.RadiansToDegrees(Math.Atan2(to.Y - from.Y, to.X - from.X));

    /// <summary>ボール→ゴールの単位ベクトル。両者が重なる場合は +x。</summary>
    private static Vector2 GoalDirection(Vector2 ball, Vector2 goal)
    {
        var direction = goal - ball;
        var length = direction.Length();
        return length < Epsilon ? Vector2.UnitX : direction / length;
    }

    /// <summary><paramref name="value"/> / <paramref name="saturation"/> を [-1, 1] に収める。</summary>
    private static double Saturate(double value, double saturation) => Math.Clamp(value / saturation, -1.0, 1.0);

    /// <summary>
    /// 障害物 1 つに対する回避補正（UT <c>collisionAvoidanceCorrection</c> / <c>collisionAvoidanceApproach</c>）。
    /// 回避半径内なら左右のうち目標に近い側の接線方向へ、衝突半径内ならさらに障害物から離れる向きへ中間目標を置く。
    /// 回避半径外なら、進路上で障害物に最も近い点が回避半径内に入るときだけ障害物から回避半径だけ離れた点を経由する
    /// （障害物が進路のちょうど真上なら左側へ回る）。
    /// </summary>
    private Vector2 Correct(Vector2 self, Vector2 target, Vector2 obstacle, float obstacleDistance, double avoidanceRadius)
    {
        var radius = (float)avoidanceRadius;
        if (obstacleDistance <= radius)
        {
            var direction = (obstacle - self) / obstacleDistance;
            var left = new Vector2(-direction.Y, direction.X) * (float)DetourDistance;
            var waypoint = Vector2.Distance(target, self + left) <= Vector2.Distance(target, self - left) ? self + left : self - left;
            if (obstacleDistance <= CollisionRadius)
            {
                waypoint -= direction * (float)DetourDistance;
            }
            return waypoint;
        }

        var pathDirection = Vector2.Normalize(target - self);
        var closestOnPath = self + (pathDirection * Vector2.Dot(obstacle - self, pathDirection));
        var offset = closestOnPath - obstacle;
        var pathDistance = offset.Length();
        if (pathDistance >= radius)
        {
            return target;
        }
        var side = pathDistance < Epsilon ? new Vector2(-pathDirection.Y, pathDirection.X) : offset / pathDistance;
        return obstacle + (side * radius);
    }
}
