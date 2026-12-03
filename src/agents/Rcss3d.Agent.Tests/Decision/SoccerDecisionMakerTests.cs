using System.Globalization;
using System.Numerics;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Decision;

/// <summary>1 対 1 サッカーの行動選択（F-12）: 待機・起き上がり・ボール探索・回り込み（F-16）・キックを切り替える。</summary>
public static class SoccerDecisionMakerTests
{
    /// <summary>カメラ（首 0° のとき胴体原点の真上 0.16 m）から見たボール位置を胴体基準の位置から作る。</summary>
    private static readonly Vector3 CameraAboveTorso = new(0f, 0f, 0.16f);

    /// <summary>シュートの射程（<see cref="TacticsParameters.ShootMaxDistance"/>）内に入る自機の x（m）。</summary>
    private const double ShootX = 8.0;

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
    /// 試合中の世界モデルを作る。<paramref name="pose"/> があれば自己位置をそこへリセットし、
    /// <paramref name="ballInTorso"/> があれば胴体基準のその位置にボールを観測させる。
    /// </summary>
    private static WorldModel Scene(BodyModel body, (double X, double Y, double Yaw)? pose, Vector3? ballInTorso, string playMode = "PlayOn")
    {
        var world = new WorldModel();
        var time = string.Create(CultureInfo.InvariantCulture, $"(time (now 10))(GS (team left) (t 100) (pm {playMode}))");
        world.Update(Parse(time), body);
        if (pose is { } p)
        {
            world.ResetPose(p.X, p.Y, p.Yaw, 0.4);
        }
        if (ballInTorso is { } ball)
        {
            world.Update(Parse(time + SeeFrame([], PolarCoord.FromCartesian(ball - CameraAboveTorso))), body);
        }
        return world;
    }

    public class beam可能なプレイモードでは待機する
    {
        [Theory]
        [InlineData("BeforeKickOff")]
        [InlineData("Goal_Left")]
        [InlineData("GameOver")]
        public void ボールが見えていても手振りで待機し目標を持たない(string playMode)
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao());

            decision.SelectSkill(Scene(body, (-2, 0, 0), new Vector3(1f, 0f, -0.36f), playMode), body).ShouldBeSameAs(decision.Wave);
            decision.State.ShouldBe(SoccerState.Waiting);
            decision.CurrentTarget.ShouldBeNull();
        }
    }

    public class 転倒したら起き上がる
    {
        [Theory]
        [InlineData(0.0, -9.8, 0.3, "GetUpFront")]
        [InlineData(0.0, 9.8, 0.3, "GetUpBack")]
        [InlineData(9.8, 0.0, 0.3, "GetUpSide")]
        [InlineData(-9.8, 0.0, 0.3, "GetUpSide")]
        public void 転倒方向に応じた起き上がりを選ぶ(double x, double y, double z, string expected)
        {
            var decision = new SoccerDecisionMaker(RobotType.Nao());

            decision.SelectSkill(World(10.0), BodyAfter(20, x, y, z)).Name.ShouldBe(expected);
            decision.State.ShouldBe(SoccerState.GettingUp);
        }
    }

    public class ボールを見失っていれば旋回して探す
    {
        [Fact]
        public void ボールを一度も見ていなければ歩行スキルでその場を左回りに旋回する()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao());

            decision.SelectSkill(Scene(body, (-2, 0, 0), null), body).ShouldBeSameAs(decision.Walk);

            decision.State.ShouldBe(SoccerState.Searching);
            decision.Walk.TargetCommand.ShouldBe(new WalkCommand(0.0, 0.0, SoccerDecisionMaker.SearchTurn));
        }

        [Fact]
        public void 最後にボールが右に見えていたら右回りに探す()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao());
            var world = Scene(body, (-2, 0, 0), new Vector3(1f, -0.5f, -0.36f));
            world.Update(Parse("(time (now 11))"), body); // 1 s 経過でボールは新しくない

            decision.SelectSkill(world, body).ShouldBeSameAs(decision.Walk);

            decision.State.ShouldBe(SoccerState.Searching);
            decision.Walk.TargetCommand.Turn.ShouldBe(-SoccerDecisionMaker.SearchTurn);
        }

        [Fact]
        public void ボールが見えていても自己位置が未推定なら探索を続ける()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao());

            decision.SelectSkill(Scene(body, null, new Vector3(1f, 0f, -0.36f)), body).ShouldBeSameAs(decision.Walk);

            decision.State.ShouldBe(SoccerState.Searching);
        }
    }

    public class ボールが遠ければ後方のキック位置へ歩いて向かう
    {
        [Fact]
        public void ボールの後方にいればキック位置を目標にして前進する()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao());

            // 自機 (-2, 0) が +x を向き、2 m 先にボール。ボールはフィールド (0, 0)。
            decision.SelectSkill(Scene(body, (-2, 0, 0), new Vector3(2f, 0f, -0.36f)), body).ShouldBeSameAs(decision.Walk);

            decision.State.ShouldBe(SoccerState.Approaching);
            var target = decision.CurrentTarget.ShouldNotBeNull();
            target.X.ShouldBe(-SoccerDecisionMaker.KickBallOffset.X, 1e-4f);
            target.Y.ShouldBe(-SoccerDecisionMaker.KickBallOffset.Y, 1e-4f);
            decision.CurrentWaypoint.ShouldBe(target);
            decision.Walk.TargetCommand.Forward.ShouldBeGreaterThan(0.5);
        }

        [Fact]
        public void ボールより相手ゴール側にいればボールを避けて後方へ回り込む()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao());

            // 自機 (1, 0) が自陣（-x）を向き、1 m 先のボールはフィールド (0, 0)。
            decision.SelectSkill(Scene(body, (1, 0, 180), new Vector3(1f, 0f, -0.36f)), body).ShouldBeSameAs(decision.Walk);

            decision.State.ShouldBe(SoccerState.Approaching);
            var target = decision.CurrentTarget.ShouldNotBeNull();
            target.X.ShouldBe(-(float)PathPlanner.CircleApproachDistance, 1e-4f);
            target.Y.ShouldBe(0f, 1e-4f);
            var waypoint = decision.CurrentWaypoint.ShouldNotBeNull();
            waypoint.ShouldNotBe(target);
            waypoint.Length().ShouldBeGreaterThanOrEqualTo((float)PathPlanner.DefaultAvoidanceRadius - 1e-3f);
        }
    }

    public class キック位置と向きが揃えばキックする
    {
        [Fact]
        public void ボールが右足の前にあり相手ゴールを向いていればキックを発動する()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao());
            var offset = SoccerDecisionMaker.KickBallOffset;

            // シュートの射程内（ゴールまで約 7 m）で進路が空いているので強シュートを蹴る。
            decision.SelectSkill(Scene(body, (ShootX, 0, 0), new Vector3(offset.X, offset.Y, -0.36f)), body).ShouldBeSameAs(decision.PowerShot);

            decision.State.ShouldBe(SoccerState.Kicking);
            decision.PowerShot.Interruptible.ShouldBeFalse();
            decision.CurrentTarget.ShouldBeNull();
        }

        [Fact]
        public void 向きが相手ゴールから許容角を超えてずれていればキックせず位置合わせを続ける()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao());
            var offset = SoccerDecisionMaker.KickBallOffset;

            decision.SelectSkill(Scene(body, (ShootX, 0, 60), new Vector3(offset.X, offset.Y, -0.36f)), body).ShouldBeSameAs(decision.Walk);

            decision.State.ShouldBe(SoccerState.Approaching);
        }

        [Theory]
        [InlineData(0.27, -0.14, 0.0)]
        [InlineData(0.12, -0.01, 0.0)]
        [InlineData(0.17, -0.08, 28.0)]
        public void 位置合わせの誤差を吸収できるようキック領域の端や向きが少しずれていてもキックを発動する(double x, double y, double yaw)
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao());

            decision.SelectSkill(Scene(body, (ShootX, 0, yaw), new Vector3((float)x, (float)y, -0.36f)), body).ShouldBeSameAs(decision.PowerShot);
        }

        [Fact]
        public void 自己位置が未推定なら向きを判定できないためキックできないとみなす()
        {
            var body = UprightBodyWithHead();
            var offset = SoccerDecisionMaker.KickBallOffset;

            SoccerDecisionMaker.CanKick(Scene(body, null, new Vector3(offset.X, offset.Y, -0.36f)), 0.0).ShouldBeFalse();
            SoccerDecisionMaker.CanKick(Scene(body, (-2, 0, 0), new Vector3(offset.X, offset.Y, -0.36f)), 0.0).ShouldBeTrue();
        }

        [Theory]
        [InlineData(0.30, -0.08)]
        [InlineData(0.17, 0.05)]
        [InlineData(0.17, -0.18)]
        public void ボールがキック領域の外なら位置合わせを続ける(double x, double y)
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao());

            decision.SelectSkill(Scene(body, (ShootX, 0, 0), new Vector3((float)x, (float)y, -0.36f)), body).ShouldBeSameAs(decision.Walk);

            decision.State.ShouldBe(SoccerState.Approaching);
        }
    }

    public class チーム戦術とロール分担で行動を切り替える
    {
        [Fact]
        public void ボールにより近い味方がいれば自分はPositioningになりフォーメーション目標へ移動する()
        {
            var body = UprightBodyWithHead();
            var world = new WorldModel(teamName: "FC-neko3cs");
            world.Update(Parse("(time (now 10))(GS (unum 2) (team left) (t 100) (pm PlayOn))"), body);
            world.ResetPose(-6.0, 2.0, 0.0, 0.4);
            // 味方 #3 が (-1, 0) でボール (0, 0) を共有。自分は (-6, 2) なのでチェイサーは #3 になる。
            var encoded = TeamComm.Encode(new TeamMessage(3, new Vector2(-1f, 0f), false, Vector2.Zero));
            world.Update(Parse($"(time (now 10.02))(hear FC-neko3cs 10.02 0 {encoded})"), body);

            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 2);
            decision.SelectSkill(world, body).ShouldBeSameAs(decision.Walk);

            decision.State.ShouldBe(SoccerState.Positioning);
            decision.CurrentRole.ShouldNotBeNull();
            decision.CurrentRole.ShouldNotBe(TeamRole.Chaser);
            decision.FormationTarget.ShouldNotBeNull();
            decision.CurrentTarget.ShouldBe(decision.FormationTarget);
        }

        [Fact]
        public void シュート進路が相手に塞がれていて前方にフリーな味方がいればパス先を選ぶ()
        {
            var body = UprightBodyWithHead();
            var world = new WorldModel(teamName: "FC-neko3cs");
            world.Update(Parse("(time (now 10))(GS (unum 2) (team left) (t 100) (pm PlayOn))"), body);
            world.ResetPose(-2.0, 0.0, 0.0, 0.4);
            // ボール (0, 0) の正面 2 m に相手 (2, 0) が立ち、前方 (3, 3) に直立中の味方 #9 がいる。
            var oppInCamera = new Vector3(4f, 0f, -0.16f); // 自機 (-2, 0) から (2, 0) は前方 4 m
            var pol = PolarCoord.FromCartesian(oppInCamera);
            var see = string.Create(CultureInfo.InvariantCulture, $"(See (P (team Enemy) (id 5) (head (pol {pol.Distance} {pol.HorizontalDeg} {pol.VerticalDeg}))))");
            var mateMsg = TeamComm.Encode(new TeamMessage(9, new Vector2(3f, 3f), false, Vector2.Zero));
            world.Update(Parse($"(time (now 10.02)){see}(hear FC-neko3cs 10.02 45 {mateMsg})"), body);

            var (target, isPass) = SoccerDecisionMaker.SelectKickTarget(world, Vector2.Zero, 2);

            isPass.ShouldBeTrue();
            target.X.ShouldBe(3f, 0.02f);
            target.Y.ShouldBe(3f, 0.02f);
        }

        [Fact]
        public void 転がるボールに対して移動先を予測した迎撃点を返す()
        {
            var ball = new BallState
            {
                IsKnown = true,
                EstimatedPosition = Vector2.Zero,
                Velocity = new Vector2(2f, 0f),
            };

            var intercept = SoccerDecisionMaker.InterceptPoint(new Vector2(-2f, 0f), ball, Vector2.Zero);

            intercept.X.ShouldBeGreaterThan(0.5f);
            intercept.Y.ShouldBe(0f, 1e-4f);
        }

        [Fact]
        public void キック選択時にIKickIntentでキック方向を公開する()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao());
            var offset = SoccerDecisionMaker.KickBallOffset;

            decision.SelectSkill(Scene(body, (ShootX, 0, 0), new Vector3(offset.X, offset.Y, -0.36f)), body).ShouldBeSameAs(decision.PowerShot);

            decision.KickDirectionDeg.ShouldNotBeNull().ShouldBe(0.0, 1.0);
            decision.CurrentKickKind.ShouldBe(KickKind.PowerShot);
        }
    }
}
