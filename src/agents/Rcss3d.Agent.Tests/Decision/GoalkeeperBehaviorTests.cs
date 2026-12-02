using System.Globalization;
using System.Numerics;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Decision;

/// <summary>GK（背番号 1）専用行動: ポジショニング・シュート予測によるブロック／ダイビング・ペナルティエリア内のクリア。</summary>
public static class GoalkeeperBehaviorTests
{
    /// <summary>カメラ（首 0° のとき胴体原点の真上 0.16 m）から見たボール位置を胴体基準の位置から作る。</summary>
    private static readonly Vector3 CameraAboveTorso = new(0f, 0f, 0.16f);

    /// <summary>テストで使うチーム名。</summary>
    private const string TeamName = "FC-neko3cs";

    /// <summary>首が 0° で直立が確定した身体モデル。</summary>
    private static BodyModel UprightBodyWithHead()
    {
        var body = new BodyModel(RobotType.Nao());
        var frame = Parse("(HJ (n hj1) (ax 0))(HJ (n hj2) (ax 0))(ACC (n torso) (a 0 0 9.81))");
        for (var i = 0; i < 20; i++)
        {
            body.Update(frame);
        }
        return body;
    }

    /// <summary>
    /// 背番号 <paramref name="unum"/> の自分が向き 0° で <paramref name="self"/> に立ち、味方 <paramref name="mate"/>（任意）の発話を聞き、
    /// ボールのフィールド位置の観測列 <paramref name="balls"/> を視覚周期 0.06 s で受け取った世界モデルを作る。
    /// </summary>
    private static WorldModel GameScene(BodyModel body, int unum, Vector2 self, (int Unum, Vector2 Position)? mate, params Vector2[] balls)
    {
        var world = new WorldModel(teamName: TeamName);
        world.Update(Parse(string.Create(CultureInfo.InvariantCulture, $"(time (now 10))(GS (unum {unum}) (team left) (t 100) (pm PlayOn))")), body);
        world.ResetPose(self.X, self.Y, 0.0, 0.4);
        for (var i = 0; i < balls.Length; i++)
        {
            var time = 10.0 + (i * 0.06);
            var torso = new Vector3(balls[i] - self, -0.36f);
            var frame = string.Create(CultureInfo.InvariantCulture, $"(time (now {time}))") + SeeFrame([], PolarCoord.FromCartesian(torso - CameraAboveTorso));
            if (i == 0 && mate is { } m)
            {
                frame += $"(hear {TeamName} 10 0 {TeamComm.Encode(new TeamMessage(m.Unum, m.Position, false, null))})";
            }
            world.Update(Parse(frame), body);
        }
        return world;
    }

    /// <summary>等速 <paramref name="velocity"/> で動くボールの位置を 0.06 s ごとに <paramref name="count"/> 個並べる。</summary>
    private static Vector2[] Moving(Vector2 start, Vector2 velocity, int count) =>
        [.. Enumerable.Range(0, count).Select(i => start + (velocity * (i * 0.06f)))];

    /// <summary>点 <paramref name="p"/> が自陣ゴール中央とボールを結ぶ直線から離れている距離（m）。</summary>
    private static float DistanceFromGoalBallLine(Vector2 p, Vector2 ball)
    {
        var axis = Vector2.Normalize(ball - GoalkeeperBehavior.OwnGoalCenter);
        var rel = p - GoalkeeperBehavior.OwnGoalCenter;
        return MathF.Abs((axis.X * rel.Y) - (axis.Y * rel.X));
    }

    public class ボールとゴール中央を結ぶ線上のペナルティエリア内に位置取る
    {
        [Theory]
        [InlineData(-10.0, 3.0)]
        [InlineData(-10.0, -3.0)]
        [InlineData(-7.0, 1.0)]
        [InlineData(-12.0, -0.5)]
        public void ボールの方向へ前に出て線上に立つ(double x, double y)
        {
            var ball = new Vector2((float)x, (float)y);

            var position = GoalkeeperBehavior.ComputePosition(ball);

            DistanceFromGoalBallLine(position, ball).ShouldBeLessThan(1e-3f);
            position.X.ShouldBeInRange((float)GoalkeeperBehavior.PositionMinX, (float)GoalkeeperBehavior.PositionMaxX);
            Math.Sign(position.Y).ShouldBe(Math.Sign(y));
            var advance = Vector2.Distance(position, GoalkeeperBehavior.OwnGoalCenter);
            advance.ShouldBeInRange((float)GoalkeeperBehavior.MinAdvance - 1e-4f, (float)GoalkeeperBehavior.MaxAdvance + 1e-4f);
        }

        [Fact]
        public void ボールが左右に動くとゴール幅内で同じ側へ追従する()
        {
            var left = GoalkeeperBehavior.ComputePosition(new Vector2(-9f, 4f));
            var right = GoalkeeperBehavior.ComputePosition(new Vector2(-9f, -4f));

            left.Y.ShouldBeGreaterThan(0f);
            right.Y.ShouldBe(-left.Y, 1e-5f);
            right.X.ShouldBe(left.X, 1e-5f);
        }

        [Fact]
        public void 前に出る距離はゴールからの距離に応じて決まり上下限でクランプされる()
        {
            var near = GoalkeeperBehavior.ComputePosition(new Vector2(-13f, 0f));
            var middle = GoalkeeperBehavior.ComputePosition(new Vector2(-9f, 0f));
            var far = GoalkeeperBehavior.ComputePosition(new Vector2(10f, 0f));

            near.X.ShouldBe((float)(-15.0 + GoalkeeperBehavior.MinAdvance), 1e-4f);
            middle.X.ShouldBe((float)(-15.0 + (6.0 * GoalkeeperBehavior.AdvanceRatio)), 1e-4f);
            far.X.ShouldBe((float)GoalkeeperBehavior.PositionMaxX, 1e-4f);
            near.Y.ShouldBe(0f);
        }

        [Theory]
        [InlineData(-13.0, 8.0)]
        [InlineData(-14.9, -9.0)]
        [InlineData(-16.0, 0.5)]
        [InlineData(15.0, 10.0)]
        public void 角度の大きいボールでもペナルティエリア内かつゴール幅内に収める(double x, double y)
        {
            var position = GoalkeeperBehavior.ComputePosition(new Vector2((float)x, (float)y));

            position.X.ShouldBeInRange((float)GoalkeeperBehavior.PositionMinX, (float)GoalkeeperBehavior.PositionMaxX);
            position.Y.ShouldBeInRange((float)-GoalkeeperBehavior.PositionHalfWidth, (float)GoalkeeperBehavior.PositionHalfWidth);
        }

        [Fact]
        public void 非有限のボール位置ではゴール正面の既定位置を返す()
        {
            var position = GoalkeeperBehavior.ComputePosition(new Vector2(float.NaN, 0f));

            position.X.ShouldBe((float)GoalkeeperBehavior.PositionMinX, 1e-4f);
            position.Y.ShouldBe(0f);
        }
    }

    public class ボール方向へ正対したまま横歩きで移動する
    {
        private static Pose3D At(double x, double y, double yaw) => new(new Vector3((float)x, (float)y, 0.4f), yaw, true, 1.0);

        [Fact]
        public void 横にずれた目標へは向きを保ったまま左右に歩く()
        {
            var command = GoalkeeperBehavior.ComputeStrafeWalk(At(-14.5, 0.0, 0.0), new Vector2(-14.5f, 0.6f), 0.0);

            command.Sideways.ShouldBe(1.0);
            command.Forward.ShouldBe(0.0, 1e-4);
            command.Turn.ShouldBe(0.0, 1e-9);

            var right = GoalkeeperBehavior.ComputeStrafeWalk(At(-14.5, 0.0, 0.0), new Vector2(-14.5f, -0.1f), 0.0);
            right.Sideways.ShouldBe(-0.5, 1e-4);
        }

        [Fact]
        public void ボール方向とずれていれば旋回指令を出す()
        {
            var command = GoalkeeperBehavior.ComputeStrafeWalk(At(-14.5, 0.0, 0.0), new Vector2(-14.5f, 0.3f), 15.0);

            command.Turn.ShouldBe(0.5, 1e-9);
            command.Sideways.ShouldBeGreaterThan(0.0);
        }

        [Fact]
        public void 到着してボール方向を向いていれば止まり向きだけずれていれば旋回だけする()
        {
            GoalkeeperBehavior.ComputeStrafeWalk(At(-14.5, 0.0, 0.0), new Vector2(-14.48f, 0.03f), 5.0).IsStop.ShouldBeTrue();

            var turnOnly = GoalkeeperBehavior.ComputeStrafeWalk(At(-14.5, 0.0, 0.0), new Vector2(-14.48f, 0.03f), -45.0);
            turnOnly.Forward.ShouldBe(0.0);
            turnOnly.Sideways.ShouldBe(0.0);
            turnOnly.Turn.ShouldBe(-1.0);
        }

        [Fact]
        public void 目標が遠ければ横歩きではなく目標へ向かって前進する()
        {
            var command = GoalkeeperBehavior.ComputeStrafeWalk(At(-11.0, 0.0, 180.0), new Vector2(-14.0f, 0f), 0.0);

            command.Forward.ShouldBeGreaterThan(0.5);
            command.Sideways.ShouldBe(0.0);
        }
    }

    public class シュートを予測してブロックやダイビングを選ぶ
    {
        /// <summary>GK の位置（ゴール正面、向き 0°）。</summary>
        private static readonly Vector2 Keeper = new(-14.2f, 0f);

        [Fact]
        public void ゴール枠外へ向かうボールには反応しない()
        {
            GoalkeeperBehavior.EvaluateShot(new Vector2(-10f, 0f), new Vector2(-6f, 3f), Keeper, 0.0).ShouldBeNull();
        }

        [Fact]
        public void 逆方向へ転がるボールには反応しない()
        {
            GoalkeeperBehavior.EvaluateShot(new Vector2(-12f, 0f), new Vector2(6f, 0f), Keeper, 0.0).ShouldBeNull();
        }

        [Fact]
        public void ゴールに届いても低速のボールにはダイブしない()
        {
            GoalkeeperBehavior.EvaluateShot(new Vector2(-14.5f, 0f), new Vector2(-0.9f, 0f), Keeper, 0.0).ShouldBeNull();
        }

        [Fact]
        public void ゴールへ届かずに止まるボールや遠すぎる先のシュートには反応しない()
        {
            GoalkeeperBehavior.EvaluateShot(new Vector2(-5f, 0f), new Vector2(-5f, 0f), Keeper, 0.0).ShouldBeNull();
            // 14 m を 15 m/s で転がると到達まで約 2.7 s かかり、予測の上限 2.5 s を超える。
            GoalkeeperBehavior.EvaluateShot(new Vector2(-1f, 0f), new Vector2(-15f, 0f), Keeper, 0.0).ShouldBeNull();
        }

        [Fact]
        public void 時間の余裕があれば通過点へ横歩きで先回りする()
        {
            var plan = GoalkeeperBehavior.EvaluateShot(new Vector2(-5f, 0f), new Vector2(-12f, 1.2f), Keeper, 0.0).ShouldNotBeNull();

            plan.Kind.ShouldBe(GoalkeeperActionKind.Intercept);
            plan.Target.X.ShouldBe(Keeper.X, 1e-4f);
            plan.Target.Y.ShouldBe(0.92f, 1e-3f); // 9.2 m 進む間に 1.2 × 9.2 / 12 だけ左へずれる
            plan.WalkCommand.Sideways.ShouldBeGreaterThan(0.0);
            plan.FaceYawDeg.ShouldBe(0.0, 1e-6);
        }

        [Fact]
        public void 先回りの目標はゴール幅内にクランプする()
        {
            var plan = GoalkeeperBehavior.EvaluateShot(new Vector2(-4f, 0f), new Vector2(-12f, -1.3f), Keeper, 0.0).ShouldNotBeNull();

            plan.Kind.ShouldBe(GoalkeeperActionKind.Intercept);
            plan.Target.Y.ShouldBe((float)-GoalkeeperBehavior.GoalHalfWidth, 1e-5f);
        }

        [Fact]
        public void 直前の正面のシュートは腰を落としてブロックする()
        {
            var plan = GoalkeeperBehavior.EvaluateShot(new Vector2(-12.5f, 0.05f), new Vector2(-6f, 0f), Keeper, 0.0).ShouldNotBeNull();

            plan.Kind.ShouldBe(GoalkeeperActionKind.BlockCenter);
            plan.WalkCommand.IsStop.ShouldBeTrue();
        }

        [Fact]
        public void 直前の左へのシュートは左へダイブする()
        {
            var plan = GoalkeeperBehavior.EvaluateShot(new Vector2(-12.5f, 0.6f), new Vector2(-6f, 0f), Keeper, 0.0).ShouldNotBeNull();

            plan.Kind.ShouldBe(GoalkeeperActionKind.DiveLeft);
            plan.Target.Y.ShouldBe(0.6f, 1e-4f);
        }

        [Fact]
        public void 直前の右へのシュートは右へダイブする()
        {
            GoalkeeperBehavior.EvaluateShot(new Vector2(-12.5f, -0.6f), new Vector2(-6f, 0f), Keeper, 0.0)
                .ShouldNotBeNull().Kind.ShouldBe(GoalkeeperActionKind.DiveRight);
        }

        [Fact]
        public void 左右は胴体の向きを基準に判定する()
        {
            // 向き 180°（ゴールを向いている）の GK にとって、フィールドの +y 側は体の右になる。
            GoalkeeperBehavior.EvaluateShot(new Vector2(-12.5f, 0.6f), new Vector2(-6f, 0f), Keeper, 180.0)
                .ShouldNotBeNull().Kind.ShouldBe(GoalkeeperActionKind.DiveRight);
        }

        [Fact]
        public void ボールがGKより後ろにいればゴールラインでの通過点で判定する()
        {
            var plan = GoalkeeperBehavior.EvaluateShot(new Vector2(-14.5f, 0.5f), new Vector2(-3f, 0f), new Vector2(-14.0f, 0f), 0.0)
                .ShouldNotBeNull();

            plan.Target.X.ShouldBe(GoalkeeperBehavior.OwnGoalCenter.X, 1e-4f);
            plan.Kind.ShouldBe(GoalkeeperActionKind.DiveLeft);
        }
    }

    public class ペナルティエリア内のボールを安全な前方へクリアする
    {
        [Fact]
        public void 相手がいなければボールのいる側のサイド前方へ蹴る()
        {
            var left = GoalkeeperBehavior.SelectClearTarget(new Vector2(-14f, 0.5f), []);
            var right = GoalkeeperBehavior.SelectClearTarget(new Vector2(-14f, -0.5f), []);

            left.X.ShouldBe(-8f, 1e-4f);
            left.Y.ShouldBe(5.5f, 1e-4f);
            right.X.ShouldBe(-8f, 1e-4f);
            right.Y.ShouldBe(-5.5f, 1e-4f);
        }

        [Fact]
        public void 同じ側のサイドが塞がれていれば逆サイド前方へ蹴る()
        {
            var ball = new Vector2(-14f, 0.5f);

            var target = GoalkeeperBehavior.SelectClearTarget(ball, [new Vector2(-11f, 3f)]);

            target.X.ShouldBe(-8f, 1e-4f);
            target.Y.ShouldBe(-4.5f, 1e-4f);
        }

        [Fact]
        public void 両サイドとも塞がれていれば正面遠方へ蹴る()
        {
            var ball = new Vector2(-14f, 0f);

            var target = GoalkeeperBehavior.SelectClearTarget(ball, [new Vector2(-11f, 2.5f), new Vector2(-11f, -2.5f)]);

            target.X.ShouldBe(-6f, 1e-4f);
            target.Y.ShouldBe(0f, 1e-4f);
        }

        [Theory]
        [InlineData(-14.8, 1.9)]
        [InlineData(-14.8, -1.9)]
        [InlineData(-13.3, 0.0)]
        [InlineData(-14.0, -0.01)]
        public void どの位置からでも自陣ゴール方向へは蹴らない(double x, double y)
        {
            var ball = new Vector2((float)x, (float)y);
            List<Vector2>[] scenarios =
            [
                [],
                [ball + new Vector2(3f, 2.5f)],
                [ball + new Vector2(3f, 2.5f), ball + new Vector2(3f, -2.5f)],
                [ball + new Vector2(1f, 0f), ball + new Vector2(3f, 2.5f), ball + new Vector2(3f, -2.5f)],
            ];

            foreach (var opponents in scenarios)
            {
                GoalkeeperBehavior.SelectClearTarget(ball, opponents).X.ShouldBeGreaterThan(ball.X);
            }
        }

        [Fact]
        public void 進路を塞いでいるとみなす距離を引数で変えられる()
        {
            var ball = new Vector2(-14f, 0.5f);
            // 左サイド前方 (-8, 5.5) への進路の中点 (-11, 3) から、進路に垂直に 1.0 m 離れた相手選手。
            var perpendicular = Vector2.Normalize(new Vector2(-5f, 6f));
            List<Vector2> opponents = [new Vector2(-11f, 3f) + perpendicular];

            var byDefault = GoalkeeperBehavior.SelectClearTarget(ball, opponents);
            var wide = GoalkeeperBehavior.SelectClearTarget(ball, opponents, laneBlockRadius: 1.2);

            byDefault.ShouldBe(ball + new Vector2(6f, 5f)); // 既定 0.8 m では塞がれていない
            wide.ShouldBe(ball + new Vector2(6f, -5f)); // 1.2 m では塞がれているので逆サイドへ
        }

        [Fact]
        public void 世界モデル版は見えている相手選手を使う()
        {
            var ball = new Vector2(-14f, 0.5f);

            GoalkeeperBehavior.SelectClearTarget(World(10.0), ball).ShouldBe(GoalkeeperBehavior.SelectClearTarget(ball, []));
        }
    }

    public class ダイビングとブロックのモーションを提供する
    {
        private static IEnumerable<IReadOnlyList<KeyframeSlot>> AllMotions() =>
            [GoalkeeperMotions.DiveLeft(), GoalkeeperMotions.DiveRight(), GoalkeeperMotions.BlockCenter()];

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void すべての関節角が実在する関節の可動域内にある(int type)
        {
            var robot = RobotType.Nao(type);

            foreach (var slot in AllMotions().SelectMany(m => m))
            {
                foreach (var (joint, angle) in slot.Targets)
                {
                    var info = robot.FindJoint(joint).ShouldNotBeNull(joint);
                    double.IsFinite(angle).ShouldBeTrue(joint);
                    angle.ShouldBeInRange(info.Min, info.Max, joint);
                }
            }
        }

        [Fact]
        public void 右ダイブは左ダイブの関節名を左右入れ替えた鏡像になる()
        {
            var left = GoalkeeperMotions.DiveLeft();
            var right = GoalkeeperMotions.DiveRight();

            right.Count.ShouldBe(left.Count);
            for (var i = 0; i < left.Count; i++)
            {
                right[i].Duration.ShouldBe(left[i].Duration);
                right[i].Targets.Count.ShouldBe(left[i].Targets.Count);
                foreach (var (joint, angle) in left[i].Targets)
                {
                    right[i].Targets[GoalkeeperMotions.MirrorJointName(joint)].ShouldBe(angle, joint);
                }
            }
        }

        [Fact]
        public void 左ダイブは左腕と左脚を右より大きく外へ開く()
        {
            var final = GoalkeeperMotions.DiveLeft()[^1].Targets;

            final["laj2"].ShouldBeGreaterThan(final["raj2"]);
            final["llj2"].ShouldBeGreaterThan(final["rlj2"]);
        }

        [Fact]
        public void 正面ブロックは左右対称に腰を落として両腕を広げる()
        {
            var motion = GoalkeeperMotions.BlockCenter();

            foreach (var slot in motion)
            {
                foreach (var (joint, angle) in slot.Targets.Where(kv => kv.Key.StartsWith('l')))
                {
                    slot.Targets[GoalkeeperMotions.MirrorJointName(joint)].ShouldBe(angle, joint);
                }
            }
            motion[^1].Targets["llj4"].ShouldBeLessThan(-90.0);
            motion[^1].Targets["laj2"].ShouldBeGreaterThan(60.0);
        }

        [Fact]
        public void モーションは素早く終わる()
        {
            GoalkeeperMotions.DiveLeft().Sum(s => s.Duration).ShouldBeInRange(0.4, 0.5);
            GoalkeeperMotions.DiveRight().Sum(s => s.Duration).ShouldBeInRange(0.4, 0.5);
            GoalkeeperMotions.BlockCenter().Sum(s => s.Duration).ShouldBe(0.4, 1e-9);
        }

        [Fact]
        public void 関節名の左右入れ替えは首をそのまま残す()
        {
            GoalkeeperMotions.MirrorJointName("laj2").ShouldBe("raj2");
            GoalkeeperMotions.MirrorJointName("rlj6").ShouldBe("llj6");
            GoalkeeperMotions.MirrorJointName("hj1").ShouldBe("hj1");
        }
    }

    public class SoccerDecisionMakerでGKとして振る舞う
    {
        [Fact]
        public void シュートが無ければボールとゴールを結ぶ線上の待機位置へ向かう()
        {
            var body = UprightBodyWithHead();
            var world = GameScene(body, 1, new Vector2(-14.2f, 0f), (2, new Vector2(-5f, 0f)), new Vector2(-6f, 2f));
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 1);

            decision.SelectSkill(world, body).ShouldBeSameAs(decision.Walk);

            decision.State.ShouldBe(SoccerState.Positioning);
            decision.CurrentRole.ShouldBe(TeamRole.Goalkeeper);
            var expected = GoalkeeperBehavior.ComputePosition(world.BallPositionEstimate!.Value);
            decision.FormationTarget.ShouldBe(expected);
            decision.CurrentTarget.ShouldBe(expected);
            expected.Y.ShouldBeGreaterThan(0f);
            decision.Walk.TargetCommand.Sideways.ShouldBeGreaterThan(0.0);
        }

        [Fact]
        public void 直前の左へのシュートで左ダイブを発動する()
        {
            var body = UprightBodyWithHead();
            var world = GameScene(
                body, 1, new Vector2(-14.2f, 0f), (2, new Vector2(-5f, 0f)),
                Moving(new Vector2(-12f, 0.6f), new Vector2(-6f, 0f), 4));
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 1);

            decision.SelectSkill(world, body).ShouldBeSameAs(decision.DiveLeft);

            decision.State.ShouldBe(SoccerState.Diving);
            decision.CurrentRole.ShouldBe(TeamRole.Goalkeeper);
            decision.DiveLeft.Interruptible.ShouldBeFalse();
        }

        [Fact]
        public void 直前の右と正面へのシュートでは右ダイブと正面ブロックを発動する()
        {
            var body = UprightBodyWithHead();
            var right = GameScene(
                body, 1, new Vector2(-14.2f, 0f), (2, new Vector2(-5f, 0f)),
                Moving(new Vector2(-12f, -0.6f), new Vector2(-6f, 0f), 4));
            var center = GameScene(
                body, 1, new Vector2(-14.2f, 0f), (2, new Vector2(-5f, 0f)),
                Moving(new Vector2(-12f, 0.05f), new Vector2(-6f, 0f), 4));
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 1);

            decision.SelectSkill(right, body).ShouldBeSameAs(decision.DiveRight);
            decision.SelectSkill(center, body).ShouldBeSameAs(decision.BlockCenter);
            decision.State.ShouldBe(SoccerState.Diving);
        }

        [Fact]
        public void エリア内へ高速シュートが来てGKがチェイサーになってもクリアではなくダイブが発動する()
        {
            var body = UprightBodyWithHead();
            // 最後の観測でボールは (-13.68, 0.6) とペナルティエリア内にあり、GK が最も近いのでチェイサーになる。
            var world = GameScene(
                body, 1, new Vector2(-14.5f, 0f), (2, new Vector2(-5f, 0f)),
                Moving(new Vector2(-12.6f, 0.6f), new Vector2(-6f, 0f), 4));
            RoleAssignment.IsInOwnPenaltyArea(world.BallPositionEstimate!.Value).ShouldBeTrue();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 1);

            decision.SelectSkill(world, body).ShouldBeSameAs(decision.DiveLeft);

            decision.LastAssignment.ShouldNotBeNull().ChaserUnum.ShouldBe(1);
            decision.State.ShouldBe(SoccerState.Diving);
            decision.CurrentRole.ShouldBe(TeamRole.Goalkeeper);
            decision.KickTarget.ShouldBeNull();
        }

        [Fact]
        public void ペナルティエリア内のボールは前方のサイドへクリアする()
        {
            var body = UprightBodyWithHead();
            var world = GameScene(body, 1, new Vector2(-14.5f, 0f), (2, new Vector2(-5f, 0f)), new Vector2(-13.8f, 0.5f));
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 1);

            decision.SelectSkill(world, body);

            decision.CurrentRole.ShouldBe(TeamRole.Chaser);
            decision.State.ShouldBeOneOf(SoccerState.Approaching, SoccerState.Kicking);
            decision.IsPassing.ShouldBeFalse();
            var ball = world.BallPositionEstimate!.Value;
            var kickTarget = decision.KickTarget.ShouldNotBeNull();
            kickTarget.ShouldBe(GoalkeeperBehavior.SelectClearTarget(world, ball));
            kickTarget.X.ShouldBeGreaterThan(ball.X);
            kickTarget.Y.ShouldBeGreaterThan(ball.Y);
        }

        [Fact]
        public void GK以外はペナルティエリア内でも通常どおり相手ゴールを狙う()
        {
            var body = UprightBodyWithHead();
            var world = GameScene(body, 2, new Vector2(-14.5f, 0f), (1, new Vector2(-5f, 0f)), new Vector2(-13.8f, 0.5f));
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 2);

            decision.SelectSkill(world, body);

            decision.CurrentRole.ShouldBe(TeamRole.Chaser);
            decision.KickTarget.ShouldBe(SoccerDecisionMaker.OpponentGoal);
        }

        [Fact]
        public void GK以外はシュートが来てもダイブしない()
        {
            var body = UprightBodyWithHead();
            var world = GameScene(
                body, 2, new Vector2(-14.2f, 0f), (1, new Vector2(-5f, 0f)),
                Moving(new Vector2(-12f, 0.6f), new Vector2(-6f, 0f), 4));
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 2);

            var skill = decision.SelectSkill(world, body);

            skill.ShouldNotBeSameAs(decision.DiveLeft);
            decision.State.ShouldNotBe(SoccerState.Diving);
        }

        [Fact]
        public void 味方のいないGKはペナルティエリア外でも単独チェイサーとして相手ゴールを狙う()
        {
            var body = UprightBodyWithHead();
            var world = GameScene(body, 1, new Vector2(-2f, 0f), null, new Vector2(-1f, 0f));
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 1);

            decision.SelectSkill(world, body).ShouldBeSameAs(decision.Walk);

            decision.State.ShouldBe(SoccerState.Approaching);
            decision.CurrentRole.ShouldBe(TeamRole.Chaser);
            decision.KickTarget.ShouldBe(SoccerDecisionMaker.OpponentGoal);
        }
    }
}
