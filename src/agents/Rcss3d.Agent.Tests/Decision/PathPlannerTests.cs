using System.Numerics;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Tests.Decision;

/// <summary>経路計画・障害物回避（F-16）: 中間目標の算出、ボール後方への回り込み、歩行指令への変換。</summary>
public static class PathPlannerTests
{
    /// <summary>自チーム基準の位置と向きから推定済みの姿勢を作る。</summary>
    private static Pose3D Pose(double x, double y, double yawDeg) =>
        new(new Vector3((float)x, (float)y, 0.4f), yawDeg, true, 1.0);

    public class 障害物がなければ目標へまっすぐ向かう
    {
        [Fact]
        public void 遠い目標が正面にあれば中間目標は目標そのものとし全速で前進する()
        {
            var plan = new PathPlanner().Plan(Pose(0, 0, 0), new Vector2(3f, 0f), 0.0, []);

            plan.Waypoint.ShouldBe(new Vector2(3f, 0f));
            plan.IsAvoiding.ShouldBeFalse();
            plan.Command.Forward.ShouldBe(1.0, 1e-9);
            plan.Command.Sideways.ShouldBe(0.0);
            plan.Command.Turn.ShouldBe(0.0, 1e-9);
        }

        [Fact]
        public void 遠い目標が真横にあれば前進せずその方向へ旋回する()
        {
            var plan = new PathPlanner().Plan(Pose(0, 0, 0), new Vector2(0f, 3f), 0.0, []);

            plan.Command.Forward.ShouldBe(0.0);
            plan.Command.Turn.ShouldBe(1.0);
        }
    }

    public class 目標の近くでは位置と向きを合わせる全方位制御をする
    {
        [Fact]
        public void 胴体基準の前後左右のずれと目標向きとのずれに比例した指令を出す()
        {
            var plan = new PathPlanner().Plan(Pose(0, 0, 0), new Vector2(0.1f, -0.05f), 20.0, []);

            plan.Command.Forward.ShouldBe(0.1 / PathPlanner.NearForwardSaturation, 1e-5);
            plan.Command.Sideways.ShouldBe(-0.05 / PathPlanner.NearSidewaysSaturation, 1e-5);
            plan.Command.Turn.ShouldBe(20.0 / PathPlanner.NearTurnSaturationDeg, 1e-9);
        }

        [Fact]
        public void 胴体の向きに合わせてフィールド座標のずれを胴体基準へ回転する()
        {
            // 自機は +y を向いているので、フィールド +y 方向の目標は正面（前進）になる。
            var plan = new PathPlanner().Plan(Pose(0, 0, 90), new Vector2(0f, 0.1f), 90.0, []);

            plan.Command.Forward.ShouldBe(0.1 / PathPlanner.NearForwardSaturation, 1e-5);
            plan.Command.Sideways.ShouldBe(0.0, 1e-5);
            plan.Command.Turn.ShouldBe(0.0, 1e-9);
        }
    }

    public class 進行方向の障害物を避ける
    {
        [Fact]
        public void 進路が回避半径をかすめる障害物は反対側へ回避半径だけ離れた点を経由する()
        {
            var plan = new PathPlanner().Plan(Pose(0, 0, 0), new Vector2(4f, 0f), 0.0, [new Vector2(2f, 0.1f)]);

            plan.IsAvoiding.ShouldBeTrue();
            plan.Waypoint.X.ShouldBe(2f, 1e-5f);
            plan.Waypoint.Y.ShouldBe(0.1f - (float)PathPlanner.DefaultAvoidanceRadius, 1e-5f);
            plan.Command.Turn.ShouldBeLessThan(0.0); // 右へ回り込む
        }

        [Fact]
        public void 回避半径内の障害物は目標に近い側の接線方向へ回り込み衝突半径内ならさらに後退する()
        {
            var planner = new PathPlanner();
            var self = Vector2.Zero;
            var target = new Vector2(4f, 1f);

            planner.AvoidObstacles(self, target, [new Vector2(0.5f, 0f)]).ShouldBe(new Vector2(0f, 1f)); // 目標側（左）の接線方向
            planner.AvoidObstacles(self, target, [new Vector2(0.2f, 0f)]).ShouldBe(new Vector2(-1f, 1f)); // 接線方向 + 後退
        }

        [Fact]
        public void 後方の障害物や目標より遠い障害物や非有限な障害物は無視する()
        {
            var planner = new PathPlanner();
            var target = new Vector2(3f, 0f);

            planner.AvoidObstacles(Vector2.Zero, target, [new Vector2(-0.3f, 0f), new Vector2(4f, 0f), new Vector2(float.NaN, 0f)])
                .ShouldBe(target);
        }

        [Fact]
        public void 複数の障害物のうち最も近いものを避ける()
        {
            var planner = new PathPlanner();

            var waypoint = planner.AvoidObstacles(Vector2.Zero, new Vector2(5f, 0f), [new Vector2(3f, -0.2f), new Vector2(1.5f, 0.2f)]);

            waypoint.X.ShouldBe(1.5f, 1e-5f);
            waypoint.Y.ShouldBe(0.2f - (float)PathPlanner.DefaultAvoidanceRadius, 1e-5f);
        }

        [Fact]
        public void 不正な半径では作成できない()
        {
            Should.Throw<ArgumentOutOfRangeException>(() => new PathPlanner(avoidanceRadius: 0.0));
            Should.Throw<ArgumentOutOfRangeException>(() => new PathPlanner(avoidanceRadius: 0.5, collisionRadius: 0.6));
            Should.Throw<ArgumentOutOfRangeException>(() => new PathPlanner(collisionRadius: double.NaN));
        }
    }

    public class ボールの後方へ回り込むキック準備位置を算出する
    {
        [Fact]
        public void 回り込み目標はボールから相手ゴールの反対側へ指定距離だけ離れた点にする()
        {
            PathPlanner.ComputeKickApproachTarget(Vector2.Zero, new Vector2(15f, 0f), 0.5).ShouldBe(new Vector2(-0.5f, 0f));

            var diagonal = PathPlanner.ComputeKickApproachTarget(new Vector2(14f, 1f), new Vector2(15f, 0f), 0.5);
            diagonal.X.ShouldBe(14f - (0.5f / MathF.Sqrt(2f)), 1e-5f);
            diagonal.Y.ShouldBe(1f + (0.5f / MathF.Sqrt(2f)), 1e-5f);
        }

        [Fact]
        public void キック位置はキック方向に向いた胴体から見てボールが指定オフセットに来る位置にする()
        {
            var kick = PathPlanner.ComputeKickPosition(new Vector2(1f, 1f), 90.0, new Vector2(0.2f, -0.1f));

            // 向き 90° では胴体の前 = +y、右 = +x。ボールが前 0.2 m・右 0.1 m に来る位置。
            kick.X.ShouldBe(0.9f, 1e-5f);
            kick.Y.ShouldBe(0.8f, 1e-5f);
        }

        [Fact]
        public void ボールより相手ゴール側にいればボールを障害物として避けながら後方へ回り込む()
        {
            var ball = Vector2.Zero;
            var goal = new Vector2(15f, 0f);

            var plan = new PathPlanner().PlanKickApproach(Pose(1, 0, 180), ball, goal, 0.0, new Vector2(0.17f, -0.08f), []);

            plan.IsBehindBall.ShouldBeFalse();
            plan.Path.Target.ShouldBe(PathPlanner.ComputeKickApproachTarget(ball, goal, PathPlanner.CircleApproachDistance));
            plan.Path.IsAvoiding.ShouldBeTrue();
            Vector2.Distance(plan.Path.Waypoint, ball).ShouldBeGreaterThanOrEqualTo((float)PathPlanner.DefaultAvoidanceRadius - 1e-4f);
        }

        [Fact]
        public void ボールの後方にいればボールを避けずにキック位置へ直接寄せる()
        {
            var offset = new Vector2(0.17f, -0.08f);

            var plan = new PathPlanner().PlanKickApproach(Pose(-1, 0, 0), Vector2.Zero, new Vector2(15f, 0f), 0.0, offset, []);

            plan.IsBehindBall.ShouldBeTrue();
            plan.KickPosition.ShouldBe(-offset);
            plan.Path.Target.ShouldBe(-offset);
            plan.Path.IsAvoiding.ShouldBeFalse();
            plan.Path.Command.Forward.ShouldBeGreaterThan(0.0);
        }

        [Fact]
        public void 後方判定は一度回り込めた後は浅い位置まで維持する()
        {
            var self = Pose(-0.05, 0.3, 0);
            var planner = new PathPlanner();
            var goal = new Vector2(15f, 0f);

            planner.PlanKickApproach(self, Vector2.Zero, goal, 0.0, Vector2.Zero, [], wasBehindBall: false).IsBehindBall.ShouldBeFalse();
            planner.PlanKickApproach(self, Vector2.Zero, goal, 0.0, Vector2.Zero, [], wasBehindBall: true).IsBehindBall.ShouldBeTrue();
        }
    }
}
