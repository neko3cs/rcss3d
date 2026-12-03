using System.Numerics;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Tests.Decision;

/// <summary>反則回避（仕様 §1.11）の経路制約: 禁止円・自陣制限・チャージング回避と、目標補正の幾何ルール。</summary>
public static class PathPlannerConstraintsTests
{
    /// <summary>自チーム基準の位置と向きから推定済みの姿勢を作る。</summary>
    private static Pose3D Pose(Vector2 position, double yawDeg) =>
        new(new Vector3(position, 0.4f), yawDeg, true, 1.0);

    /// <summary>
    /// 自機を中間目標へ 1 サイクル <paramref name="step"/> m ずつ動かす単純な運動モデルで経路をたどり、
    /// 通過した点のボールからの最小距離・最終位置・x の最大値を返す。
    /// </summary>
    private static (float MinDistance, Vector2 Final, float MaxX) Simulate(PathPlanner planner, Vector2 start, Vector2 target, PathConstraints constraints, Vector2 ball, int cycles = 400, float step = 0.05f)
    {
        var position = start;
        var minDistance = float.PositiveInfinity;
        var maxX = start.X;
        for (var i = 0; i < cycles; i++)
        {
            var plan = planner.Plan(Pose(position, 0.0), target, 0.0, [], constraints);
            var toWaypoint = plan.Waypoint - position;
            var length = toWaypoint.Length();
            if (length < 1e-3f)
            {
                break;
            }
            position += toWaypoint / length * MathF.Min(step, length);
            minDistance = MathF.Min(minDistance, Vector2.Distance(position, ball));
            maxX = MathF.Max(maxX, position.X);
        }
        return (minDistance, position, maxX);
    }

    /// <summary>禁止円の外への目標の押し出し。</summary>
    public class 目標を禁止円の外へ押し出す
    {
        /// <summary>円の内側の目標は中心から目標の方向へ円周上に押し出す。</summary>
        [Fact]
        public void 内側の目標は中心から目標の方向の円周上へ押し出す()
        {
            var projected = SetPlayRules.ProjectOutsideCircle(new Vector2(-1f, 0f), Vector2.Zero, 2.3, new Vector2(-5f, 0f));

            projected.X.ShouldBe(-2.3f, 1e-4f);
            projected.Y.ShouldBe(0f, 1e-4f);
        }

        /// <summary>外側の目標はそのまま返す。</summary>
        [Fact]
        public void 外側の目標はそのまま返す() =>
            SetPlayRules.ProjectOutsideCircle(new Vector2(-3f, 1f), Vector2.Zero, 2.3, Vector2.Zero).ShouldBe(new Vector2(-3f, 1f));

        /// <summary>目標がボールと重なれば代替位置（自機）の方向へ押し出す。</summary>
        [Fact]
        public void 目標が中心と重なれば代替位置の方向へ押し出す()
        {
            var projected = SetPlayRules.ProjectOutsideCircle(new Vector2(2f, 2f), new Vector2(2f, 2f), 2.3, new Vector2(2f, 5f));

            projected.X.ShouldBe(2f, 1e-4f);
            projected.Y.ShouldBe(4.3f, 1e-4f);
        }

        /// <summary>コーナー付近で押し出した点がフィールド外に出ても、フィールド内かつ円の外に収める。</summary>
        [Theory]
        [InlineData(-14.8, 9.8, -15.5, 10.5)]
        [InlineData(14.8, -9.8, 15.2, -10.2)]
        [InlineData(-14.8, 0.5, -15.5, 0.5)]
        public void コーナーやライン際でもフィールド内かつ円の外に収める(double bx, double by, double tx, double ty)
        {
            var ball = new Vector2((float)bx, (float)by);

            var projected = SetPlayRules.ProjectOutsideCircle(new Vector2((float)tx, (float)ty), ball, SetPlayRules.OpponentRestartKeepOutRadius, ball);

            Vector2.Distance(projected, ball).ShouldBeGreaterThanOrEqualTo((float)SetPlayRules.OpponentRestartKeepOutRadius - 1e-3f);
            Math.Abs(projected.X).ShouldBeLessThanOrEqualTo(15f);
            Math.Abs(projected.Y).ShouldBeLessThanOrEqualTo(10f);
        }

        /// <summary>相手の再開時のマーク位置はボールから自陣ゴール方向の禁止円の外。</summary>
        [Theory]
        [InlineData(0.0, 0.0)]
        [InlineData(-10.0, 4.0)]
        [InlineData(-14.7, -9.7)]
        public void マーク位置はボールと自陣ゴールの間で禁止円の外(double x, double y)
        {
            var ball = new Vector2((float)x, (float)y);

            var mark = SetPlayRules.OpponentRestartMarkPosition(ball);

            Vector2.Distance(mark, ball).ShouldBeGreaterThanOrEqualTo((float)SetPlayRules.OpponentRestartKeepOutRadius - 1e-3f);
            Math.Abs(mark.X).ShouldBeLessThanOrEqualTo(15f);
            Math.Abs(mark.Y).ShouldBeLessThanOrEqualTo(10f);
        }

        /// <summary>自陣制限は x だけを上限で切る。</summary>
        [Fact]
        public void 自陣制限はxだけを上限で切る() =>
            SetPlayRules.ClampToOwnHalf(new Vector2(3f, 2f)).ShouldBe(new Vector2((float)SetPlayRules.KickOffMaxX, 2f));
    }

    /// <summary>経路計画の禁止円（相手セットプレー中のボール周り）。</summary>
    public class 禁止円を避ける経路
    {
        /// <summary>自機が円の内側なら、中心から自機の方向の円周より外へ退避する。</summary>
        [Fact]
        public void 内側にいれば円の外へ退避する()
        {
            var ball = new Vector2(0f, 0f);
            var constraints = new PathConstraints { KeepOut = new KeepOutCircle(ball, 2.3) };

            var plan = new PathPlanner().Plan(Pose(new Vector2(-1f, 0.5f), 0.0), new Vector2(-1f, 0.5f), 0.0, [], constraints);

            Vector2.Distance(plan.Target, ball).ShouldBeGreaterThanOrEqualTo(2.3f - 1e-3f);
            Vector2.Distance(plan.Waypoint, ball).ShouldBeGreaterThan(2.3f);
            plan.IsAvoiding.ShouldBeTrue();
            plan.Command.IsStop.ShouldBeFalse();
            // 退避方向は中心から自機の方向（-x, +y 側）。
            plan.Waypoint.X.ShouldBeLessThan(0f);
            plan.Waypoint.Y.ShouldBeGreaterThan(0f);
        }

        /// <summary>経路が円を横切るなら、円に入らない接線方向の中間目標を経由し、たどると円に入らず目標に着く。</summary>
        [Fact]
        public void 円を横切る経路は回り込み円に入らず目標に着く()
        {
            var ball = new Vector2(0f, 0f);
            var constraints = new PathConstraints { KeepOut = new KeepOutCircle(ball, 2.3) };
            var planner = new PathPlanner();
            var start = new Vector2(-4f, 0.2f);
            var target = new Vector2(4f, 0f);

            var plan = planner.Plan(Pose(start, 0.0), target, 0.0, [], constraints);

            plan.IsAvoiding.ShouldBeTrue();
            PathPlanner.SegmentIntersectsCircle(start, plan.Waypoint, ball, 2.3f).ShouldBeFalse();
            var (minDistance, final, _) = Simulate(planner, start, target, constraints, ball);
            minDistance.ShouldBeGreaterThanOrEqualTo(2.3f - 0.05f);
            Vector2.Distance(final, target).ShouldBeLessThan(0.1f);
        }

        /// <summary>内側から始めても、退避してから円に入らず目標へ着く。</summary>
        [Fact]
        public void 内側から退避して反対側の目標へ回り込む()
        {
            var ball = new Vector2(-5f, 3f);
            var constraints = new PathConstraints { KeepOut = new KeepOutCircle(ball, 2.3) };
            var planner = new PathPlanner();

            var (_, final, _) = Simulate(planner, new Vector2(-4f, 3f), new Vector2(-8f, 3f), constraints, ball);
            var (minDistance, _, _) = Simulate(planner, new Vector2(-2.5f, 3f), new Vector2(-8f, 3f), constraints, ball);

            Vector2.Distance(final, new Vector2(-8f, 3f)).ShouldBeLessThan(0.1f);
            minDistance.ShouldBeGreaterThanOrEqualTo(2.3f - 0.05f);
        }

        /// <summary>円の内側の目標は円周上へ押し出して計画する。</summary>
        [Fact]
        public void 内側の目標は円周上へ押し出す()
        {
            var constraints = new PathConstraints { KeepOut = new KeepOutCircle(Vector2.Zero, 2.3) };

            var plan = new PathPlanner().Plan(Pose(new Vector2(-6f, 0f), 0.0), new Vector2(-0.5f, 0f), 0.0, [], constraints);

            plan.Target.X.ShouldBe(-2.3f, 1e-4f);
            plan.Waypoint.ShouldBe(plan.Target);
        }

        /// <summary>経路が円を横切らなければ制約なしと同じ計画になる。</summary>
        [Fact]
        public void 円に関係しない経路は制約なしと同じ()
        {
            var planner = new PathPlanner();
            var constraints = new PathConstraints { KeepOut = new KeepOutCircle(new Vector2(0f, 5f), 2.3) };

            var with = planner.Plan(Pose(new Vector2(-3f, 0f), 0.0), new Vector2(3f, 0f), 0.0, [], constraints);
            var without = planner.Plan(Pose(new Vector2(-3f, 0f), 0.0), new Vector2(3f, 0f), 0.0, []);

            with.ShouldBe(without);
        }

        /// <summary>
        /// 相手のキックオフで自機が相手陣側の禁止円内にいても、目標・退避点は自陣（x ≤ −0.15）かつ禁止円の外に置き、
        /// x を切った結果円の内側へ押し戻されない。
        /// </summary>
        [Fact]
        public void キックオフの禁止円内から自陣かつ円の外へ退避する()
        {
            var ball = Vector2.Zero;
            var self = new Vector2(0.5f, 0.5f);
            var constraints = new PathConstraints { KeepOut = new KeepOutCircle(ball, 2.3), MaxX = SetPlayRules.KickOffMaxX };

            var plan = new PathPlanner().Plan(Pose(self, 0.0), self, 0.0, [], constraints);

            plan.Target.X.ShouldBeLessThanOrEqualTo((float)SetPlayRules.KickOffMaxX);
            plan.Waypoint.X.ShouldBeLessThanOrEqualTo((float)SetPlayRules.KickOffMaxX);
            Vector2.Distance(plan.Target, ball).ShouldBeGreaterThanOrEqualTo(2.3f - 1e-3f);
            Vector2.Distance(plan.Waypoint, ball).ShouldBeGreaterThanOrEqualTo(2.3f - 1e-3f);
        }

        /// <summary>キックオフ中にセンターサークルの向こう側へ回り込むときは自陣側を通り、相手陣にも禁止円にも入らず目標に着く。</summary>
        [Theory]
        [InlineData(-0.2, 2.4, -0.2, -2.4)]
        [InlineData(-0.2, -2.4, -0.2, 2.4)]
        [InlineData(-0.16, 2.31, -0.16, -2.31)]
        public void キックオフ中は自陣側を回り込む(double sx, double sy, double tx, double ty)
        {
            var ball = Vector2.Zero;
            var target = new Vector2((float)tx, (float)ty);
            var constraints = new PathConstraints { KeepOut = new KeepOutCircle(ball, 2.3), MaxX = SetPlayRules.KickOffMaxX };

            var (minDistance, final, maxX) = Simulate(new PathPlanner(), new Vector2((float)sx, (float)sy), target, constraints, ball);

            maxX.ShouldBeLessThanOrEqualTo((float)SetPlayRules.KickOffMaxX + 1e-4f);
            minDistance.ShouldBeGreaterThanOrEqualTo(2.3f - 0.05f);
            Vector2.Distance(final, target).ShouldBeLessThan(0.1f);
        }

        /// <summary>自陣制限付きの押し出しは、x の上限と禁止円の外の両方を満たす。</summary>
        [Theory]
        [InlineData(0.5, 0.5)]
        [InlineData(1.0, 0.0)]
        [InlineData(3.0, 1.0)]
        [InlineData(0.0, 0.0)]
        public void 自陣制限付きの押し出しは両方の制約を満たす(double x, double y)
        {
            var projected = SetPlayRules.ProjectOutsideCircle(new Vector2((float)x, (float)y), Vector2.Zero, 2.3, new Vector2(1f, 1f), SetPlayRules.KickOffMaxX);

            projected.X.ShouldBeLessThanOrEqualTo((float)SetPlayRules.KickOffMaxX);
            Vector2.Distance(projected, Vector2.Zero).ShouldBeGreaterThanOrEqualTo(2.3f - 1e-3f);
        }

        /// <summary>自陣制限があれば目標と中間目標の x を上限で切る。</summary>
        [Fact]
        public void 自陣制限で目標と中間目標のxを上限に収める()
        {
            var constraints = new PathConstraints { MaxX = SetPlayRules.KickOffMaxX };

            var plan = new PathPlanner().Plan(Pose(new Vector2(-3f, 0f), 0.0), new Vector2(3f, 1f), 0.0, [new Vector2(-1.5f, 0.05f)], constraints);

            plan.Target.X.ShouldBe((float)SetPlayRules.KickOffMaxX, 1e-5f);
            plan.Waypoint.X.ShouldBeLessThanOrEqualTo((float)SetPlayRules.KickOffMaxX);
        }
    }

    /// <summary>チャージング（相手選手への突進）の回避。</summary>
    public class チャージングを避ける
    {
        /// <summary>正面の近い相手選手に向かうときは前進を減速する。</summary>
        [Fact]
        public void 正面の近い相手に向かうときは減速する()
        {
            var headOn = PathPlanner.ChargingSpeedScale(Vector2.Zero, new Vector2(3f, 0f), [new Vector2(0.7f, 0.05f)]);

            headOn.ShouldBeLessThan(1.0);
            headOn.ShouldBeGreaterThanOrEqualTo(PathPlanner.ChargingMinSpeedScale);
            new PathPlanner().Plan(Pose(Vector2.Zero, 0.0), new Vector2(3f, 0f), 0.0, []).SpeedScale.ShouldBe(1.0);
        }

        /// <summary>相手との距離が近いほど強く減速し、停止距離以内で下限になる。</summary>
        [Fact]
        public void 近いほど強く減速し下限で止まらない()
        {
            var far = PathPlanner.ChargingSpeedScale(Vector2.Zero, new Vector2(5f, 0f), [new Vector2(1.1f, 0f)]);
            var mid = PathPlanner.ChargingSpeedScale(Vector2.Zero, new Vector2(5f, 0f), [new Vector2(0.8f, 0f)]);
            var close = PathPlanner.ChargingSpeedScale(Vector2.Zero, new Vector2(5f, 0f), [new Vector2(0.2f, 0f)]);

            far.ShouldBeGreaterThan(mid);
            mid.ShouldBeGreaterThan(close);
            close.ShouldBe(PathPlanner.ChargingMinSpeedScale, 1e-9);
        }

        /// <summary>後方・真横・遠い相手、非有限値では減速しない。</summary>
        [Theory]
        [InlineData(-0.5, 0.0)]
        [InlineData(0.0, 0.6)]
        [InlineData(2.0, 0.0)]
        [InlineData(double.NaN, 0.0)]
        public void 進路外や遠い相手では減速しない(double x, double y) =>
            PathPlanner.ChargingSpeedScale(Vector2.Zero, new Vector2(5f, 0f), [new Vector2((float)x, (float)y)]).ShouldBe(1.0);

        /// <summary>計画は正面の相手で前進指令を減速率だけ弱める。</summary>
        [Fact]
        public void 計画の前進指令に減速率を掛ける()
        {
            var planner = new PathPlanner();
            var self = Pose(Vector2.Zero, 0.0);
            // ボール（目標）のすぐ奥に相手が立つ: 目標より遠いので回避対象外だが、正面 1.2 m 以内に入る。
            var target = new Vector2(0.9f, 0f);
            var opponent = new Vector2(1.1f, 0f);

            var free = planner.Plan(self, target, 0.0, []);
            var plan = planner.Plan(self, target, 0.0, [opponent], new PathConstraints { Opponents = [opponent] });

            plan.SpeedScale.ShouldBeLessThan(1.0);
            plan.Command.Forward.ShouldBeLessThan(free.Command.Forward);
        }

        /// <summary>位置合わせ（近距離モード）では減速せず、ボールへの寄せ・キックの位置合わせを妨げない。</summary>
        [Fact]
        public void 近距離の位置合わせでは減速しない()
        {
            var plan = new PathPlanner().Plan(Pose(Vector2.Zero, 0.0), new Vector2(0.2f, 0f), 0.0, [], new PathConstraints { Opponents = [new Vector2(0.5f, 0f)] });

            plan.SpeedScale.ShouldBe(1.0);
        }

        /// <summary>相手選手は味方より広い回避半径で避ける。</summary>
        [Fact]
        public void 相手は味方より広く避ける()
        {
            var planner = new PathPlanner();
            var obstacle = new Vector2(2f, 0.7f);

            planner.AvoidObstacles(Vector2.Zero, new Vector2(4f, 0f), [obstacle]).ShouldBe(new Vector2(4f, 0f));
            var waypoint = planner.AvoidObstacles(Vector2.Zero, new Vector2(4f, 0f), [obstacle], [obstacle]);

            waypoint.ShouldNotBe(new Vector2(4f, 0f));
            Vector2.Distance(waypoint, obstacle).ShouldBe((float)planner.OpponentAvoidanceRadius, 1e-4f);
        }

        /// <summary>制約を渡さなければ従来の計画と同じ（後方互換）。</summary>
        [Fact]
        public void 制約なしは従来と同じ()
        {
            var planner = new PathPlanner();
            var self = Pose(new Vector2(-1f, 0f), 0.0);

            planner.Plan(self, new Vector2(3f, 0f), 0.0, [new Vector2(1f, 0.1f)], PathConstraints.None)
                .ShouldBe(planner.Plan(self, new Vector2(3f, 0f), 0.0, [new Vector2(1f, 0.1f)]));
        }
    }
}
