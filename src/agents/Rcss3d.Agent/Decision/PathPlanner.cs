using System.Numerics;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Decision;

/// <summary>経路計画の結果。</summary>
/// <param name="Waypoint">今サイクルに向かう中間目標（m、自チーム基準）。回避不要なら <paramref name="Target"/> と同じ。</param>
/// <param name="Target">最終目標地点（m、自チーム基準）。</param>
/// <param name="TargetYawDeg">最終目標での向き（deg）。</param>
/// <param name="IsAvoiding">障害物を避けるため中間目標を最終目標からずらしたか。</param>
/// <param name="Command">中間目標へ向かう歩行指令。</param>
public readonly record struct PathPlan(Vector2 Waypoint, Vector2 Target, double TargetYawDeg, bool IsAvoiding, WalkCommand Command);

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

    /// <summary>
    /// 障害物を避けながら <paramref name="target"/> へ向かう中間目標と歩行指令を計算する。
    /// 回避中または最終目標が遠い間は中間目標の方向へ向きながら前進し、近ければ位置を合わせつつ <paramref name="targetYawDeg"/> へ向く。
    /// </summary>
    /// <param name="self">自機の姿勢（推定済みであること）。</param>
    /// <param name="target">最終目標地点（m）。</param>
    /// <param name="targetYawDeg">最終目標での向き（deg）。</param>
    /// <param name="obstacles">障害物の中心位置（m。他選手や回り込み時のボール）。非有限値は無視する。</param>
    public PathPlan Plan(Pose3D self, Vector2 target, double targetYawDeg, IReadOnlyList<Vector2> obstacles)
    {
        var position = self.Position2D;
        var waypoint = AvoidObstacles(position, target, obstacles);
        var avoiding = waypoint != target;
        var near = !avoiding && Vector2.Distance(position, target) <= NearDistance;
        return new PathPlan(waypoint, target, targetYawDeg, avoiding, ComputeWalkCommand(self, waypoint, targetYawDeg, near));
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
    public KickApproachPlan PlanKickApproach(
        Pose3D self,
        Vector2 ball,
        Vector2 goal,
        double kickYawDeg,
        Vector2 ballOffsetInTorso,
        IReadOnlyList<Vector2> obstacles,
        bool wasBehindBall = false)
    {
        var kickPosition = ComputeKickPosition(ball, kickYawDeg, ballOffsetInTorso);
        var behind = IsBehindBall(self.Position2D, ball, goal, wasBehindBall ? BehindBallExitMargin : BehindBallEnterMargin);
        var path = behind
            ? Plan(self, kickPosition, kickYawDeg, obstacles)
            : Plan(self, ComputeKickApproachTarget(ball, goal, CircleApproachDistance), kickYawDeg, [.. obstacles, ball]);
        return new KickApproachPlan(path, behind, kickPosition);
    }

    /// <summary>
    /// 進行方向（目標との角度が 90° 未満）にあり目標より近い障害物のうち最も近いものを避ける中間目標を返す。
    /// 避ける必要がなければ <paramref name="target"/> をそのまま返す。
    /// </summary>
    /// <param name="self">自機の位置（m）。</param>
    /// <param name="target">最終目標地点（m）。</param>
    /// <param name="obstacles">障害物の中心位置（m）。非有限値や自機と重なる点は無視する。</param>
    public Vector2 AvoidObstacles(Vector2 self, Vector2 target, IReadOnlyList<Vector2> obstacles)
    {
        var toTarget = target - self;
        var targetDistance = toTarget.Length();
        if (targetDistance < Epsilon)
        {
            return target;
        }

        Vector2? closest = null;
        var closestDistance = float.PositiveInfinity;
        foreach (var obstacle in obstacles)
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
            }
        }
        return closest is { } o ? Correct(self, target, o, closestDistance) : target;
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
    private Vector2 Correct(Vector2 self, Vector2 target, Vector2 obstacle, float obstacleDistance)
    {
        var radius = (float)AvoidanceRadius;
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
