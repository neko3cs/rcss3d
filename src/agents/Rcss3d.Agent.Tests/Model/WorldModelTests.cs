using System.Globalization;
using System.Numerics;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Model;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Model;

/// <summary>世界モデル: 時刻・ゲーム状態・自己位置・ボール状態を保持し、beam 可能なプレイモードを判定する（仕様 §1.3.1・§1.5・F-06・F-07）。</summary>
public static class WorldModelTests
{
    /// <summary>S 式フレームをパースして世界モデルへ反映する。</summary>
    private static void Feed(WorldModel world, string frame) =>
        world.Update(Parse(frame), new BodyModel(RobotType.Nao()));

    public class 知覚フレームから試合状態と時刻を更新する
    {
        [Fact]
        public void 一部のフレームにしか含まれない背番号とサイドは届かないフレームでも前回の値を保つ()
        {
            var world = new WorldModel();

            Feed(world, "(time (now 0.02))(GS (unum 7) (team right) (t 0) (pm BeforeKickOff) (sl 1) (sr 2))");
            Feed(world, "(time (now 0.04))(GS (t 0.5) (pm PlayOn))");

            world.ServerTime.ShouldBe(0.04);
            world.GameTime.ShouldBe(0.5);
            world.PlayMode.ShouldBe("PlayOn");
            world.Side.ShouldBe(TeamSide.Right);
            world.Unum.ShouldBe(7);
            world.ScoreLeft.ShouldBe(1);
            world.ScoreRight.ShouldBe(2);
        }

        [Fact]
        public void teamに不正な値が届いても確定済みのサイドを失わない()
        {
            var world = new WorldModel();

            Feed(world, "(GS (team left) (t 0) (pm BeforeKickOff))");
            Feed(world, "(GS (team center) (t 0) (pm BeforeKickOff))");

            world.Side.ShouldBe(TeamSide.Left);
        }

        [Fact]
        public void サーバー時刻が届かないフレームでは前回のサーバー時刻を保つ()
        {
            var world = World(1.5);

            Feed(world, "(GS (t 3) (pm PlayOn))");

            world.ServerTime.ShouldBe(1.5);
        }

        [Fact]
        public void 視覚を受け取ったサーバー時刻を最終観測時刻として記録する()
        {
            var world = new WorldModel();
            world.LastVisionTime.ShouldBeNull();

            Feed(world, "(time (now 0.06))(See (B (pol 1 0 0)))");
            Feed(world, "(time (now 0.08))");

            world.LastVisionTime.ShouldBe(0.06);
        }
    }

    public class beam可能なプレイモードかを判定する
    {
        [Theory]
        [InlineData("BeforeKickOff", true)]
        [InlineData("Goal_Left", true)]
        [InlineData("Goal_Right", true)]
        [InlineData("PlayOn", false)]
        [InlineData("KickOff_Left", false)]
        [InlineData("GameOver", false)]
        public void キックオフ前と得点直後のモードだけをbeam可能とする(string playMode, bool expected) =>
            World(0.0, playMode).IsBeamable.ShouldBe(expected);
    }

    /// <summary>サーバー時刻だけを含むフレームを作る。</summary>
    private static string Time(double t) => string.Create(CultureInfo.InvariantCulture, $"(time (now {t}))");

    public class ボールの観測を各座標系へ変換して保持する
    {
        [Fact]
        public void 首が0度ならカメラ座標のボールを胴体の真上16cmのカメラ位置ぶん持ち上げた胴体座標に変換する()
        {
            var world = new WorldModel();
            var ball = new PolarCoord(2.0, 30.0, -20.0);

            world.Update(Parse(Time(1.0) + "(See (B (pol 2 30 -20)))"), BodyWithHead(0, 0));

            var expected = ball.ToCartesian() + new Vector3(0f, 0f, 0.16f);
            world.Ball.IsKnown.ShouldBeTrue();
            world.Ball.IsVisible.ShouldBeTrue();
            world.Ball.TorsoPosition.X.ShouldBe(expected.X, 1e-5f);
            world.Ball.TorsoPosition.Y.ShouldBe(expected.Y, 1e-5f);
            world.Ball.TorsoPosition.Z.ShouldBe(expected.Z, 1e-5f);
            world.Ball.LastSeenTime.ShouldBe(1.0);
            world.IsBallFresh.ShouldBeTrue();
        }

        [Fact]
        public void 自己位置が推定済みならボールを自チーム基準のフィールド座標に変換し未推定ならフィールド座標を持たない()
        {
            var unlocated = new WorldModel();
            unlocated.Update(Parse(Time(1.0) + "(See (B (pol 2 0 0)))"), BodyWithHead(0, 0));
            unlocated.Ball.FieldPosition.ShouldBeNull();

            var world = new WorldModel();
            world.Update(Parse(Time(1.0)), BodyWithHead(0, 0));
            world.ResetPose(-2.0, 1.0, 90.0, 0.4);
            world.Update(Parse(Time(1.0) + "(See (B (pol 2 0 0)))"), BodyWithHead(0, 0));

            // 向き 90° なので正面 2 m は +y 方向。高さは胴体 0.4 m + カメラ 0.16 m。
            var field = world.Ball.FieldPosition.ShouldNotBeNull();
            field.X.ShouldBe(-2f, 1e-5f);
            field.Y.ShouldBe(3f, 1e-5f);
            field.Z.ShouldBe(0.56f, 1e-5f);
        }
    }

    public class 未観測のボールを減衰させ失効させる
    {
        [Fact]
        public void 見えなくなってからの経過時間に応じて信頼度を指数減衰させ新しさを失う()
        {
            var world = new WorldModel();
            var body = BodyWithHead(0, 0);
            world.Update(Parse(Time(1.0) + "(See (B (pol 2 0 0)))"), body);

            world.Update(Parse(Time(1.5)), body);

            world.Ball.IsKnown.ShouldBeTrue();
            world.BallAge.ShouldBe(0.5);
            world.Ball.Confidence.ShouldBe(Math.Exp(-0.5 / WorldModel.BallConfidenceTimeConstant), 1e-9);
            world.IsBallFresh.ShouldBeFalse();
        }

        [Fact]
        public void ボールの写っていない視覚を受け取ったら見えていない扱いにする()
        {
            var world = new WorldModel();
            var body = BodyWithHead(0, 0);
            world.Update(Parse(Time(1.0) + "(See (B (pol 2 0 0)))"), body);

            world.Update(Parse(Time(1.06) + "(See (F1L (pol 10 0 0)))"), body);

            world.Ball.IsVisible.ShouldBeFalse();
            world.Ball.IsKnown.ShouldBeTrue();
            world.IsBallFresh.ShouldBeTrue();
        }

        [Fact]
        public void 失効時間を超えて見えなければ推定を失効させ信頼度を0にする()
        {
            var world = new WorldModel();
            var body = BodyWithHead(0, 0);
            world.Update(Parse(Time(1.0) + "(See (B (pol 2 0 0)))"), body);

            world.Update(Parse(Time(1.0 + WorldModel.BallTimeoutSeconds + 0.02)), body);

            world.Ball.IsKnown.ShouldBeFalse();
            world.Ball.Confidence.ShouldBe(0.0);
            world.IsBallFresh.ShouldBeFalse();
        }
    }

    public class 視覚とジャイロで自己位置を更新する
    {
        [Fact]
        public void Seeフレームのランドマークから自己位置を推定する()
        {
            var body = BodyWithHead(30, -20);
            var truth = new Pose3D(new Vector3(-3f, 2f, 0.4f), 45.0, true, 1.0);
            var see = SeeFrame(SynthesizeLandmarks(truth, body, TeamSide.Left, "F1L", "G1L", "G2L", "F1R"));
            var world = new WorldModel();

            world.Update(Parse(Time(1.0) + "(GS (team left) (t 0) (pm PlayOn))" + see), body);

            world.SelfPose.HasEstimate.ShouldBeTrue();
            world.SelfPose.Position.X.ShouldBe(-3f, 1e-3f);
            world.SelfPose.Position.Y.ShouldBe(2f, 1e-3f);
            world.SelfPose.YawDeg.ShouldBe(45.0, 1e-2);
        }

        [Fact]
        public void beam先へ自己位置をリセットし視覚の無いサイクルはジャイロでヨーを補間する()
        {
            var world = new WorldModel();
            world.Update(Parse(Time(0.5)), BodyWithHead(0, 0));
            world.ResetPose(-2.0, 0.0, 10.0, 0.4);
            world.SelfPose.Position.ShouldBe(new Vector3(-2f, 0f, 0.4f));
            world.SelfPose.YawDeg.ShouldBe(10.0);

            var body = new BodyModel(RobotType.Nao());
            body.Update(Parse("(GYR (n torso) (rt 0 0 -50))"));
            world.Update(Parse(Time(0.52)), body);
            world.Update(Parse(Time(0.54)), body);

            world.SelfPose.YawDeg.ShouldBe(10.0 - (50.0 * 0.04), 1e-6);
            world.SelfPose.Position.ShouldBe(new Vector3(-2f, 0f, 0.4f));
        }
    }

    public class サーバー時刻の巻き戻りに耐える
    {
        [Fact]
        public void 最終観測より前の時刻が届いてもボールの信頼度は1を超えない()
        {
            var world = new WorldModel();
            var body = BodyWithHead(0, 0);
            world.Update(Parse(Time(1.0) + "(See (B (pol 2 0 0)))"), body);

            world.Update(Parse(Time(0.9)), body);

            world.Ball.IsKnown.ShouldBeTrue();
            world.Ball.Confidence.ShouldBe(1.0);
        }
    }

    public class 他選手の観測をフィールド座標へ変換して保持する
    {
        /// <summary>自己位置を (-2, 1)・向き 90°・胴体高さ 0.4 m にリセットした世界モデル。</summary>
        private static WorldModel Located(BodyModel body, string? teamName = null)
        {
            var world = new WorldModel(teamName: teamName);
            world.Update(Parse(Time(1.0)), body);
            world.ResetPose(-2.0, 1.0, 90.0, 0.4);
            return world;
        }

        [Fact]
        public void 頭が見えていれば頭の位置を代表点として自チーム基準のフィールド座標に変換する()
        {
            var body = BodyWithHead(0, 0);
            var world = Located(body);

            world.Update(Parse(Time(1.0) + "(See (P (team Opp) (id 7) (head (pol 2 0 0)) (rfoot (pol 2.1 5 -15))))"), body);

            // 向き 90° なので正面 2 m は +y 方向。高さは胴体 0.4 m + カメラ 0.16 m。
            var player = world.OtherPlayers.ShouldHaveSingleItem();
            player.Team.ShouldBe("Opp");
            player.Id.ShouldBe(7);
            player.LastSeenTime.ShouldBe(1.0);
            player.FieldPosition.X.ShouldBe(-2f, 1e-5f);
            player.FieldPosition.Y.ShouldBe(3f, 1e-5f);
            player.FieldPosition.Z.ShouldBe(0.56f, 1e-5f);
            player.Position2D.ShouldBe(new Vector2(player.FieldPosition.X, player.FieldPosition.Y));
        }

        [Fact]
        public void 頭が見えなければ見えた部位の平均を代表点にする()
        {
            var body = BodyWithHead(0, 0);
            var world = Located(body);

            world.Update(Parse(Time(1.0) + "(See (P (team Opp) (id 7) (lfoot (pol 1 10 0)) (rfoot (pol 1 -10 0))))"), body);

            // 左右 ±10° の平均は正面 cos(10°) m。
            var player = world.OtherPlayers.ShouldHaveSingleItem();
            player.FieldPosition.X.ShouldBe(-2f, 1e-5f);
            player.FieldPosition.Y.ShouldBe(1f + (float)Math.Cos(double.DegreesToRadians(10.0)), 1e-5f);
        }

        [Fact]
        public void 自チーム名と一致する選手を味方としそれ以外を相手として分類する()
        {
            var body = BodyWithHead(0, 0);
            var world = Located(body, teamName: "Neko");

            world.Update(Parse(Time(1.0) + "(See (P (team Neko) (id 3) (head (pol 2 0 0))) (P (team Opp) (id 3) (head (pol 3 0 0))))"), body);

            world.OtherPlayers.Count.ShouldBe(2);
            world.Teammates.ShouldHaveSingleItem().Team.ShouldBe("Neko");
            world.Opponents.ShouldHaveSingleItem().Team.ShouldBe("Opp");
        }

        [Fact]
        public void 同じチームと背番号の選手は重複させず最新の観測で上書きする()
        {
            var body = BodyWithHead(0, 0);
            var world = Located(body);
            world.Update(Parse(Time(1.0) + "(See (P (team Opp) (id 7) (head (pol 2 0 0))))"), body);

            world.Update(Parse(Time(1.06) + "(See (P (team Opp) (id 7) (head (pol 3 0 0))))"), body);

            var player = world.OtherPlayers.ShouldHaveSingleItem();
            player.FieldPosition.Y.ShouldBe(4f, 1e-5f);
            player.LastSeenTime.ShouldBe(1.06);
        }

        [Fact]
        public void 自分自身の観測は他選手一覧に入れない()
        {
            // 下を向くとサーバーは自機の足を自チーム・自背番号の選手として送る。障害物とみなすと自分の足を避けて旋回し続ける。
            var body = BodyWithHead(0, -45);
            var world = new WorldModel(teamName: "Neko");
            world.Update(Parse(Time(1.0) + "(GS (unum 7) (team left) (t 0) (pm PlayOn))"), body);
            world.ResetPose(-2.0, 1.0, 90.0, 0.4);

            world.Update(Parse(Time(1.0)
                + "(See (P (team Neko) (id 7) (rfoot (pol 0.4 -10 -60)) (lfoot (pol 0.4 10 -60)))"
                + " (P (team Neko) (id 3) (head (pol 2 0 0))) (P (team Opp) (id 7) (head (pol 3 0 0))))"), body);

            world.OtherPlayers.Count.ShouldBe(2);
            world.OtherPlayers.ShouldNotContain(p => p.Team == "Neko" && p.Id == 7);
            world.Teammates.ShouldHaveSingleItem().Id.ShouldBe(3);
            world.Opponents.ShouldHaveSingleItem().Id.ShouldBe(7); // 相手チームの同じ背番号は除外しない
        }

        [Fact]
        public void 自己位置が未推定ならフィールド座標を算出できないため記録しない()
        {
            var world = new WorldModel();

            world.Update(Parse(Time(1.0) + "(See (P (team Opp) (id 7) (head (pol 2 0 0))))"), BodyWithHead(0, 0));

            world.OtherPlayers.ShouldBeEmpty();
        }
    }

    public class 未観測の他選手を失効させる
    {
        [Fact]
        public void 失効時間以内は保持し超えて見えなければ取り除く()
        {
            var body = BodyWithHead(0, 0);
            var world = new WorldModel();
            world.Update(Parse(Time(1.0)), body);
            world.ResetPose(0.0, 0.0, 0.0, 0.4);
            world.Update(Parse(Time(1.0) + "(See (P (team Opp) (id 7) (head (pol 2 0 0))))"), body);

            world.Update(Parse(Time(1.0 + WorldModel.PlayerTimeoutSeconds - 0.1)), body);
            world.OtherPlayers.Count.ShouldBe(1);

            world.Update(Parse(Time(1.0 + WorldModel.PlayerTimeoutSeconds + 0.02)), body);
            world.OtherPlayers.ShouldBeEmpty();
        }
    }

    public class ボールの速度を推定し視覚の無いサイクルは位置を補間する
    {
        /// <summary>自己位置を原点・向き 0° にリセットし、正面を +x へ 1 m/s で転がるボールを 3 回観測させた世界モデル。</summary>
        private static WorldModel RollingBall(BodyModel body)
        {
            var world = new WorldModel();
            world.Update(Parse(Time(1.0) + "(GS (team left) (t 0) (pm PlayOn))"), body);
            world.ResetPose(0.0, 0.0, 0.0, 0.4);
            world.Update(Parse(Time(1.00) + "(See (B (pol 2.00 0 0)))"), body);
            world.Update(Parse(Time(1.06) + "(See (B (pol 2.06 0 0)))"), body);
            world.Update(Parse(Time(1.12) + "(See (B (pol 2.12 0 0)))"), body);
            return world;
        }

        [Fact]
        public void 静止したボールは速度0で観測した位置を推定位置とする()
        {
            var body = BodyWithHead(0, 0);
            var world = new WorldModel();
            world.Update(Parse(Time(1.0)), body);
            world.ResetPose(0.0, 0.0, 0.0, 0.4);

            world.Update(Parse(Time(1.0) + "(See (B (pol 2 0 0)))"), body);

            world.Ball.Velocity.ShouldBe(Vector2.Zero);
            world.Ball.IsMoving.ShouldBeFalse();
            var estimated = world.Ball.EstimatedPosition.ShouldNotBeNull();
            estimated.X.ShouldBe(2f, 1e-4f);
            estimated.Y.ShouldBe(0f, 1e-4f);
            world.BallPositionEstimate.ShouldBe(estimated);
        }

        [Fact]
        public void 転がるボールの速度を推定し観測の間のサイクルは減衰モデルで位置を進める()
        {
            var body = BodyWithHead(0, 0);
            var world = RollingBall(body);
            world.Ball.Velocity.X.ShouldBe(1f, 0.1f);
            world.Ball.IsMoving.ShouldBeTrue();

            world.Update(Parse(Time(1.14)), body);

            var estimated = world.Ball.EstimatedPosition.ShouldNotBeNull();
            estimated.X.ShouldBeGreaterThan(2.12f);
            estimated.X.ShouldBe(2.12f + (0.02f * world.Ball.Velocity.X), 0.002f);
            estimated.Y.ShouldBe(0f, 1e-4f);
            world.Ball.FieldPosition.ShouldNotBeNull().X.ShouldBe(2.12f, 1e-4f); // 最終観測の位置は変えない
            world.Ball.PredictStopPosition().ShouldNotBeNull().X.ShouldBeGreaterThan(estimated.X);
            world.Ball.PredictPosition(0.5).ShouldNotBeNull().X.ShouldBeGreaterThan(estimated.X);
        }

        [Fact]
        public void プレイモードが変わるとボールが再配置されるため軌道を捨てる()
        {
            var body = BodyWithHead(0, 0);
            var world = RollingBall(body);

            world.Update(Parse(Time(1.14) + "(GS (t 1) (pm KickOff_Left))"), body);

            world.Ball.Velocity.ShouldBe(Vector2.Zero);
            world.Ball.EstimatedPosition.ShouldBeNull();
        }

        [Fact]
        public void 失効したボールは速度と推定位置を持たない()
        {
            var body = BodyWithHead(0, 0);
            var world = RollingBall(body);

            world.Update(Parse(Time(1.12 + WorldModel.BallTimeoutSeconds + 0.02)), body);

            world.Ball.IsKnown.ShouldBeFalse();
            world.Ball.Velocity.ShouldBe(Vector2.Zero);
            world.Ball.EstimatedPosition.ShouldBeNull();
            world.BallPositionEstimate.ShouldBeNull();
        }
    }

    /// <summary>チーム内通信のメッセージを <c>hear</c> 知覚の S 式に整形する。</summary>
    private static string Hear(string team, string direction, TeamMessage message) =>
        $"(hear {team} 0 {direction} {TeamComm.Encode(message)})";

    /// <summary>自チーム名 Neko・背番号 2・左チームで試合中の世界モデル（自己位置は原点・向き 0° にリセット済み）。</summary>
    private static WorldModel TeamWorld(BodyModel body, string? teamName = "Neko")
    {
        var world = new WorldModel(teamName: teamName);
        world.Update(Parse(Time(1.0) + "(GS (unum 2) (team left) (t 0) (pm PlayOn))"), body);
        world.ResetPose(0.0, 0.0, 0.0, 0.4);
        return world;
    }

    public class 味方の発話で味方の位置と転倒状態を更新する
    {
        [Fact]
        public void 自チームの他者の発話をデコードして味方の位置と転倒状態と受信時刻を記録する()
        {
            var body = BodyWithHead(0, 0);
            var world = TeamWorld(body);

            world.Update(Parse(Time(1.5) + Hear("Neko", "30", new TeamMessage(7, new Vector2(3f, 4f), true, null))), body);

            var mate = world.Teammates.ShouldHaveSingleItem();
            mate.Team.ShouldBe("Neko");
            mate.Id.ShouldBe(7);
            mate.IsTeammate.ShouldBeTrue();
            mate.Position2D.X.ShouldBe(3f, 0.005f);
            mate.Position2D.Y.ShouldBe(4f, 0.005f);
            mate.IsFallen.ShouldBeTrue();
            mate.LastHeardTime.ShouldBe(1.5);
            mate.LastSeenTime.ShouldBe(1.5);
        }

        [Fact]
        public void 相手チームの発話と自分の発話と自分の背番号を名乗る発話とデコードできない発話は無視する()
        {
            var body = BodyWithHead(0, 0);
            var world = TeamWorld(body);
            var withBall = new TeamMessage(7, new Vector2(3f, 4f), false, new Vector2(1f, 1f));

            world.Update(Parse(Time(1.5)
                + Hear("Opp", "30", withBall)
                + Hear("Neko", "self", withBall)
                + Hear("Neko", "30", withBall with { Unum = 2 })
                + "(hear Neko 0 30 hello)"), body);

            world.OtherPlayers.ShouldBeEmpty();
            world.TeamBallPosition.ShouldBeNull();
        }

        [Fact]
        public void 自チーム名が未設定なら発話を反映しない()
        {
            var body = BodyWithHead(0, 0);
            var world = TeamWorld(body, teamName: null);

            world.Update(Parse(Time(1.5) + Hear("Neko", "30", new TeamMessage(7, Vector2.Zero, false, Vector2.One))), body);

            world.OtherPlayers.ShouldBeEmpty();
            world.TeamBallPosition.ShouldBeNull();
        }

        [Fact]
        public void 同じサイクルに視覚で見えた味方は視覚の位置を優先し見えなければ発話の位置で更新する()
        {
            var body = BodyWithHead(0, 0);
            var world = TeamWorld(body);
            var heard = new TeamMessage(7, new Vector2(5f, 5f), true, null);

            world.Update(Parse(Time(1.5) + "(See (P (team Neko) (id 7) (head (pol 2 0 0))))" + Hear("Neko", "0", heard)), body);

            var seen = world.Teammates.ShouldHaveSingleItem();
            seen.Position2D.X.ShouldBe(2f, 1e-4f);
            seen.Position2D.Y.ShouldBe(0f, 1e-4f);
            seen.IsFallen.ShouldBeTrue();
            seen.LastHeardTime.ShouldBe(1.5);

            world.Update(Parse(Time(1.94) + Hear("Neko", "0", heard)), body);

            var mate = world.Teammates.ShouldHaveSingleItem();
            mate.Position2D.X.ShouldBe(5f, 0.005f);
            mate.Position2D.Y.ShouldBe(5f, 0.005f);
        }

        [Fact]
        public void 視覚で位置を更新しても発話で得た転倒状態と受信時刻を引き継ぐ()
        {
            var body = BodyWithHead(0, 0);
            var world = TeamWorld(body);
            world.Update(Parse(Time(1.5) + Hear("Neko", "0", new TeamMessage(7, new Vector2(2f, 0f), true, null))), body);

            world.Update(Parse(Time(1.56) + "(See (P (team Neko) (id 7) (head (pol 2.5 0 0))))"), body);

            var mate = world.Teammates.ShouldHaveSingleItem();
            mate.Position2D.X.ShouldBe(2.5f, 1e-4f);
            mate.IsFallen.ShouldBeTrue();
            mate.LastHeardTime.ShouldBe(1.5);
            mate.LastSeenTime.ShouldBe(1.56);
        }

        [Fact]
        public void 発話が途絶えた味方は失効時間を超えると取り除く()
        {
            var body = BodyWithHead(0, 0);
            var world = TeamWorld(body);
            world.Update(Parse(Time(1.5) + Hear("Neko", "0", new TeamMessage(7, Vector2.Zero, false, null))), body);

            world.Update(Parse(Time(1.5 + WorldModel.PlayerTimeoutSeconds + 0.02)), body);

            world.Teammates.ShouldBeEmpty();
        }
    }

    public class 自分のボール観測が古ければ味方から聞いたボール位置を使う
    {
        [Fact]
        public void ボールを見ていなければ味方から聞いた新しいボール位置を推定に使い古くなれば使わない()
        {
            var body = BodyWithHead(0, 0);
            var world = TeamWorld(body);

            world.Update(Parse(Time(1.5) + Hear("Neko", "0", new TeamMessage(7, Vector2.Zero, false, new Vector2(6f, -2f)))), body);

            world.TeamBallSender.ShouldBe(7);
            world.TeamBallTime.ShouldBe(1.5);
            world.IsBallFromTeam.ShouldBeTrue();
            var estimate = world.BallPositionEstimate.ShouldNotBeNull();
            estimate.X.ShouldBe(6f, 0.005f);
            estimate.Y.ShouldBe(-2f, 0.005f);

            world.Update(Parse(Time(1.5 + WorldModel.TeamBallFreshSeconds + 0.02)), body);

            world.IsTeamBallFresh.ShouldBeFalse();
            world.IsBallFromTeam.ShouldBeFalse();
            world.BallPositionEstimate.ShouldBeNull();
        }

        [Fact]
        public void 自分の視覚が新しければ味方から聞いた位置より自分の観測を優先する()
        {
            var body = BodyWithHead(0, 0);
            var world = TeamWorld(body);

            world.Update(Parse(Time(1.5) + "(See (B (pol 2 0 0)))" + Hear("Neko", "0", new TeamMessage(7, Vector2.Zero, false, new Vector2(6f, -2f)))), body);

            world.IsBallFromTeam.ShouldBeFalse();
            world.BallPositionEstimate.ShouldNotBeNull().X.ShouldBe(2f, 1e-4f);
        }

        [Fact]
        public void 自分の視覚が古くなれば味方から聞いた新しい位置へ切り替える()
        {
            var body = BodyWithHead(0, 0);
            var world = TeamWorld(body);
            world.Update(Parse(Time(1.0) + "(See (B (pol 2 0 0)))"), body);

            world.Update(Parse(Time(1.5) + Hear("Neko", "0", new TeamMessage(7, Vector2.Zero, false, new Vector2(6f, -2f)))), body);

            world.IsBallFresh.ShouldBeFalse();
            world.IsBallFromTeam.ShouldBeTrue();
            world.BallPositionEstimate.ShouldNotBeNull().X.ShouldBe(6f, 0.005f);
        }
    }
}
