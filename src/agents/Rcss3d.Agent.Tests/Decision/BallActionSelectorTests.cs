using System.Globalization;
using System.Numerics;
using System.Text;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Decision;

/// <summary>
/// チェイサーの攻撃意図（Issue #28）: シュート・パス・ドリブル・クリアの選択と、キックの種類（強シュート・パス・横蹴り・基本）の選択。
/// </summary>
public static class BallActionSelectorTests
{
    /// <summary>テストで使うチーム名。</summary>
    private const string TeamName = "FC-neko3cs";

    /// <summary>カメラ（首 0° のとき胴体原点の真上 0.16 m）。</summary>
    private static readonly Vector3 CameraAboveTorso = new(0f, 0f, 0.16f);

    /// <summary>相手ゴール中央。</summary>
    private static Vector2 Goal => SoccerDecisionMaker.OpponentGoal;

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

    /// <summary>試合の状況（自分・ボール・味方・相手）。</summary>
    /// <param name="Self">自分の位置（m、自チーム基準）。</param>
    /// <param name="YawDeg">自分の向き（deg）。</param>
    /// <param name="Ball">ボール位置（m）。</param>
    private sealed record Situation(Vector2 Self, double YawDeg, Vector2 Ball)
    {
        /// <summary>自分の背番号。</summary>
        public int Unum { get; init; } = 2;

        /// <summary>味方（背番号・位置・転倒中か）。発話で共有する。</summary>
        public (int Unum, Vector2 Position, bool Fallen)[] Mates { get; init; } = [];

        /// <summary>相手選手の位置。視覚で観測する。</summary>
        public Vector2[] Opponents { get; init; } = [];
    }

    /// <summary>状況 <paramref name="s"/> を時刻 10.02 s に観測した世界モデルを作る。</summary>
    private static WorldModel Scene(BodyModel body, Situation s, string playMode = "PlayOn")
    {
        var world = new WorldModel(teamName: TeamName);
        world.Update(Parse(string.Create(CultureInfo.InvariantCulture, $"(time (now 10))(GS (unum {s.Unum}) (team left) (t 100) (pm {playMode}))")), body);
        world.ResetPose(s.Self.X, s.Self.Y, s.YawDeg, 0.4);
        var frame = new StringBuilder();
        frame.Append(CultureInfo.InvariantCulture, $"(time (now 10.02))(GS (t 100) (pm {playMode}))(See ");
        frame.Append(Pol("B", ToCamera(s.Ball, s, -0.36f)));
        var id = 1;
        foreach (var opponent in s.Opponents)
        {
            frame.Append(CultureInfo.InvariantCulture, $"(P (team Enemy) (id {id++}) {Pol("head", ToCamera(opponent, s, 0f))})");
        }
        frame.Append(')');
        foreach (var (unum, position, fallen) in s.Mates)
        {
            frame.Append(CultureInfo.InvariantCulture, $"(hear {TeamName} 10.02 0 {TeamComm.Encode(new TeamMessage(unum, position, fallen, null))})");
        }
        world.Update(Parse(frame.ToString()), body);
        return world;
    }

    /// <summary>フィールド位置を、状況の自機から見たカメラ基準の極座標にする（胴体基準の高さ <paramref name="torsoZ"/>）。</summary>
    private static PolarCoord ToCamera(Vector2 field, Situation s, float torsoZ)
    {
        var relative = field - s.Self;
        var (sin, cos) = MathF.SinCos(float.DegreesToRadians((float)s.YawDeg));
        var torso = new Vector3((cos * relative.X) + (sin * relative.Y), (-sin * relative.X) + (cos * relative.Y), torsoZ);
        return PolarCoord.FromCartesian(torso - CameraAboveTorso);
    }

    /// <summary><c>(tag (pol d h v))</c> を往復可能な精度で整形する。</summary>
    private static string Pol(string tag, PolarCoord p) =>
        string.Create(CultureInfo.InvariantCulture, $"({tag} (pol {p.Distance:R} {p.HorizontalDeg:R} {p.VerticalDeg:R}))");

    /// <summary>ボールの 3 m 後方（横蹴りを検討しない距離）から相手ゴールを向いて立つ状況。</summary>
    private static Situation FarBehind(Vector2 ball) => new(ball - new Vector2(3f, 0f), 0.0, ball);

    /// <summary><paramref name="ball"/> を <paramref name="target"/> へ <paramref name="kind"/> で蹴れる位置・向きに立つ状況。</summary>
    private static Situation AtKickPosition(Vector2 ball, Vector2 target, KickKind kind)
    {
        var faceYaw = PathPlanner.DirectionDeg(ball, target) - kind.DirectionOffsetDeg();
        var offset = kind.IsLeftFoot() ? SoccerDecisionMaker.LeftFootBallOffset : SoccerDecisionMaker.KickBallOffset;
        return new Situation(PathPlanner.ComputeKickPosition(ball, faceYaw, offset), faceYaw, ball);
    }

    /// <summary>状況から攻撃意図を選ぶ。</summary>
    private static BallActionPlan Select(Situation s, bool allowDribble = true, bool allowSideKick = true, KickKind? previous = null) =>
        BallActionSelector.Select(Scene(UprightBodyWithHead(), s), s.Ball, s.Unum, null, allowDribble, allowSideKick, previous);

    public class シュート
    {
        [Fact]
        public void 射程内で角度があり進路が空いていればゴール中央へ強シュートを選ぶ()
        {
            var plan = Select(FarBehind(new Vector2(9f, 0f)));

            plan.Kind.ShouldBe(BallActionKind.Shoot);
            plan.Target.ShouldBe(Goal);
            plan.Kick.ShouldBe(KickKind.PowerShot);
            plan.ReceiverUnum.ShouldBeNull();
        }

        [Fact]
        public void 中央への進路が塞がれていれば空いている隅を狙う()
        {
            // 相手 (12, -0.6) は中央と右隅への進路を塞ぐが、左隅 (15, 0.7) への進路からは 0.8 m 以上離れている。
            var plan = Select(FarBehind(new Vector2(10f, 0f)) with { Opponents = [new Vector2(12f, -0.6f)] });

            plan.Kind.ShouldBe(BallActionKind.Shoot);
            plan.Target.X.ShouldBe(Goal.X);
            plan.Target.Y.ShouldBe((float)((FieldLandmarks.GoalWidth / 2.0) - BallActionSelector.ShotPostMargin), 1e-4f);
        }

        [Fact]
        public void 射程外ならシュートしない()
        {
            var ball = new Vector2(15f - (float)TacticsParameters.Default.ShootMaxDistance - 0.5f, 0f);

            Select(FarBehind(ball)).Kind.ShouldNotBe(BallActionKind.Shoot);
        }

        [Fact]
        public void ゴールライン際で角度が無ければシュートしない()
        {
            Select(new Situation(new Vector2(14.5f, -6f), 90.0, new Vector2(14.8f, -4f))).Kind.ShouldNotBe(BallActionKind.Shoot);
        }
    }

    public class パス
    {
        [Fact]
        public void シュートコースが全て塞がれていれば前方の空いた味方へパスする()
        {
            var s = FarBehind(new Vector2(9f, 0f)) with
            {
                Opponents = [new Vector2(11f, 0f)],
                Mates = [(9, new Vector2(11f, 3f), false)],
            };

            var plan = Select(s);

            plan.Kind.ShouldBe(BallActionKind.Pass);
            plan.ReceiverUnum.ShouldBe(9);
            plan.Kick.ShouldBe(KickKind.Pass);
            plan.Target.X.ShouldBe(11f, 0.05f);
            plan.Target.Y.ShouldBe(3f, 0.05f);
        }

        [Fact]
        public void 射程外なら前方の空いた味方へパスする()
        {
            var plan = Select(FarBehind(Vector2.Zero) with { Mates = [(9, new Vector2(3f, 2f), false)] });

            plan.Kind.ShouldBe(BallActionKind.Pass);
            plan.ReceiverUnum.ShouldBe(9);
        }

        [Fact]
        public void 候補のうちボールより後ろ転倒中進路が塞がれた味方を除き最も前の味方を選ぶ()
        {
            var s = FarBehind(Vector2.Zero) with
            {
                Opponents = [new Vector2(3f, 0f)],
                Mates =
                [
                    (6, new Vector2(-1f, 1f), false), // ボールより後ろ
                    (7, new Vector2(2f, -2f), false),
                    (8, new Vector2(4f, -3f), false),
                    (10, new Vector2(6f, 0f), false), // 最も前だが相手 (3, 0) に進路を塞がれる
                    (11, new Vector2(5f, 3f), true), // 転倒中
                ],
            };

            var plan = Select(s);

            plan.Kind.ShouldBe(BallActionKind.Pass);
            plan.ReceiverUnum.ShouldBe(8);
        }

        [Fact]
        public void 自分自身と古い情報の味方は受け手にしない()
        {
            var body = UprightBodyWithHead();
            var s = FarBehind(Vector2.Zero) with { Mates = [(9, new Vector2(3f, 2f), false)] };
            var world = Scene(body, s);

            // サーバーの背番号が未受信で自分の発話が味方として残っていても、意思決定器の背番号と一致すれば除く。
            BallActionSelector.Select(world, s.Ball, 9).Kind.ShouldNotBe(BallActionKind.Pass);
            BallActionSelector.Select(world, s.Ball, 2).Kind.ShouldBe(BallActionKind.Pass);

            // 発話から TeammateFreshSeconds を過ぎた味方（まだ失効していない）は使わない。
            world.Update(Parse(string.Create(CultureInfo.InvariantCulture, $"(time (now {10.02 + BallActionSelector.TeammateFreshSeconds + 0.2}))")), body);
            world.Teammates.ShouldNotBeEmpty();
            BallActionSelector.Select(world, s.Ball, 2).Kind.ShouldNotBe(BallActionKind.Pass);
        }
    }

    public class ドリブルとクリア
    {
        [Fact]
        public void シュートもパスもできず前方が空いていればゴールへ向けてドリブルする()
        {
            var plan = Select(FarBehind(Vector2.Zero));

            plan.Kind.ShouldBe(BallActionKind.Dribble);
            plan.Target.ShouldBe(Goal);
            plan.Kick.ShouldBeNull();
            plan.IsKick.ShouldBeFalse();
        }

        [Fact]
        public void 正面が塞がれていれば空いた斜め前へドリブルする()
        {
            var plan = Select(FarBehind(Vector2.Zero) with { Opponents = [new Vector2(1.5f, 0f)] });

            plan.Kind.ShouldBe(BallActionKind.Dribble);
            plan.Target.ShouldNotBe(Goal);
            Vector2.Distance(plan.Target, Vector2.Zero).ShouldBe((float)TacticsParameters.Default.DribbleLookAhead, 1e-3f);
            SoccerDecisionMaker.IsLaneBlocked(Vector2.Zero, plan.Target, [new Vector2(1.5f, 0f)]).ShouldBeFalse();
        }

        [Fact]
        public void 相手に寄せられてドリブルの進路が無ければ前方へクリアする()
        {
            var plan = Select(FarBehind(Vector2.Zero) with { Opponents = [new Vector2(0.9f, 0f)] });

            plan.Kind.ShouldBe(BallActionKind.Clear);
            plan.Kick.ShouldBe(KickKind.Basic);
            plan.Target.ShouldBe(Goal);
        }

        [Fact]
        public void ドリブルを許さなければクリアする()
        {
            Select(FarBehind(Vector2.Zero), allowDribble: false).Kind.ShouldBe(BallActionKind.Clear);
        }

        [Fact]
        public void タッチライン際では外へ出る向きにドリブルしない()
        {
            var ball = new Vector2(0f, 9.4f);
            var plan = Select(new Situation(ball - new Vector2(3f, 0f), 0.0, ball) with { Opponents = [new Vector2(1.5f, 8.8f)] });

            if (plan.Kind == BallActionKind.Dribble)
            {
                Math.Abs(plan.Target.Y).ShouldBeLessThanOrEqualTo((float)((FieldLandmarks.FieldWidth / 2.0) - BallActionSelector.DribbleSidelineMargin));
            }
        }
    }

    public class 横蹴りの選択
    {
        [Theory]
        [InlineData(-0.7, 0.7, KickKind.SideLeft)] // ボールへ右前方向きに近づき、狙いは左
        [InlineData(-0.7, -0.7, KickKind.SideRight)] // ボールへ左前方向きに近づき、狙いは右
        public void ボールへ斜めに近づいていれば狙いの側へ蹴り出す横蹴りを選ぶ(double sx, double sy, KickKind expected)
        {
            var self = new Vector2((float)sx, (float)sy);

            BallActionSelector.SelectSideKick(self, Vector2.Zero, Goal).ShouldBe(expected);
        }

        [Theory]
        [InlineData(-1.0, 0.0)] // 正面から近づいている
        [InlineData(0.0, -1.0)] // 真横（90°）は回り込む
        [InlineData(-3.0, 3.0)] // 遠い
        public void 正面や真横や遠くからは横蹴りを選ばない(double sx, double sy)
        {
            BallActionSelector.SelectSideKick(new Vector2((float)sx, (float)sy), Vector2.Zero, Goal).ShouldBeNull();
            BallActionSelector.SelectSideKick(null, Vector2.Zero, Goal).ShouldBeNull();
        }

        [Fact]
        public void 同じ横蹴りを続けるときは角度の範囲を広げてちらつきを防ぐ()
        {
            // 狙いとのずれ 30°（下限 35° 未満、ヒステリシス込みの 25° 以上）。
            var (sin, cos) = MathF.SinCos(float.DegreesToRadians(-30f));
            var self = -new Vector2(cos, sin);

            BallActionSelector.SelectSideKick(self, Vector2.Zero, Goal).ShouldBeNull();
            BallActionSelector.SelectSideKick(self, Vector2.Zero, Goal, KickKind.SideLeft).ShouldBe(KickKind.SideLeft);
            BallActionSelector.SelectSideKick(self, Vector2.Zero, Goal, KickKind.SideRight).ShouldBeNull();
        }

        [Fact]
        public void シュートやパスで斜めから近づけば横蹴りを使い許さなければ前方キックにする()
        {
            var s = new Situation(new Vector2(8.3f, -0.7f), 45.0, new Vector2(9f, 0f));

            Select(s).Kick.ShouldBe(KickKind.SideRight);
            Select(s, allowSideKick: false).Kick.ShouldBe(KickKind.PowerShot);
        }
    }

    public class ラベル
    {
        [Fact]
        public void 種類と受け手とキックをラベルに含める()
        {
            new BallActionPlan(BallActionKind.Shoot, Vector2.Zero, Goal, KickKind.PowerShot).Label.ShouldBe("SHOOT PowerShot");
            new BallActionPlan(BallActionKind.Pass, Vector2.Zero, Vector2.One, KickKind.Pass, 9).Label.ShouldBe("PASS #9 Pass");
            new BallActionPlan(BallActionKind.Pass, Vector2.Zero, Vector2.One, KickKind.SideLeft).Label.ShouldBe("PASS SideLeft");
            new BallActionPlan(BallActionKind.Dribble, Vector2.Zero, Goal, null).Label.ShouldBe("DRIBBLE");
            new BallActionPlan(BallActionKind.Clear, Vector2.Zero, Goal, KickKind.Basic).Label.ShouldBe("CLEAR Basic");
        }
    }

    /// <summary>意思決定器（<see cref="SoccerDecisionMaker"/>）での実行。</summary>
    public class 意思決定器での実行
    {
        [Fact]
        public void 射程内で蹴れる位置なら強シュートを蹴り攻撃意図とキックの種類を公開する()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 2);
            var s = AtKickPosition(new Vector2(9f, 0f), Goal, KickKind.PowerShot);

            decision.SelectSkill(Scene(body, s), body).ShouldBeSameAs(decision.PowerShot);

            decision.State.ShouldBe(SoccerState.Kicking);
            decision.CurrentKickKind.ShouldBe(KickKind.PowerShot);
            var action = decision.CurrentBallAction.ShouldNotBeNull();
            action.Kind.ShouldBe(BallActionKind.Shoot);
            decision.KickTarget.ShouldBe(Goal);
        }

        [Fact]
        public void パスの受け手へ向いて蹴れる位置ならパスキックを蹴る()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 2);
            var mate = new Vector2(3f, 2f);
            var s = AtKickPosition(Vector2.Zero, mate, KickKind.Pass) with { Mates = [(9, mate, false)] };

            decision.SelectSkill(Scene(body, s), body).ShouldBeSameAs(decision.PassKick);

            decision.IsPassing.ShouldBeTrue();
            decision.CurrentKickKind.ShouldBe(KickKind.Pass);
            decision.CurrentBallAction.ShouldNotBeNull().ReceiverUnum.ShouldBe(9);
        }

        [Theory]
        [InlineData(KickKind.SideLeft)]
        [InlineData(KickKind.SideRight)]
        public void 斜めに立ち蹴り足の前にボールがあれば横蹴りで狙いへ蹴り出す(KickKind kind)
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 2);
            var s = AtKickPosition(new Vector2(9f, 0f), Goal, kind);

            var skill = decision.SelectSkill(Scene(body, s), body);

            skill.ShouldBeSameAs(decision.KickSkillFor(kind));
            skill.Interruptible.ShouldBeFalse();
            decision.CurrentKickKind.ShouldBe(kind);
            decision.KickDirectionDeg.ShouldNotBeNull().ShouldBe(PathPlanner.DirectionDeg(s.Ball, Goal), 1.0); // ボールが飛ぶ向きは狙いへ
        }

        [Fact]
        public void ドリブルではボールを右足の前に保って前進する()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 2);
            var s = AtKickPosition(Vector2.Zero, Goal, KickKind.Basic);

            decision.SelectSkill(Scene(body, s), body).ShouldBeSameAs(decision.Walk);

            decision.State.ShouldBe(SoccerState.Dribbling);
            decision.CurrentRole.ShouldBe(TeamRole.Chaser);
            decision.CurrentBallAction.ShouldNotBeNull().Kind.ShouldBe(BallActionKind.Dribble);
            decision.KickDirectionDeg.ShouldBeNull();
            decision.CurrentKickKind.ShouldBeNull();
            var cmd = decision.Walk.TargetCommand;
            cmd.Forward.ShouldBe(SoccerDecisionMaker.DribbleForward);
            Math.Abs(cmd.Sideways).ShouldBeLessThan(0.05);
            Math.Abs(cmd.Turn).ShouldBeLessThan(0.05);
        }

        [Fact]
        public void ドリブルでもボールが遠ければ後方へ回り込む()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 2);

            decision.SelectSkill(Scene(body, FarBehind(Vector2.Zero)), body).ShouldBeSameAs(decision.Walk);

            decision.State.ShouldBe(SoccerState.Approaching);
            decision.CurrentBallAction.ShouldNotBeNull().Kind.ShouldBe(BallActionKind.Dribble);
        }

        [Theory]
        [InlineData("free_kick_left")]
        [InlineData("KickIn_Left")]
        [InlineData("goal_kick_left")]
        [InlineData("KickOff_Left")]
        public void 自チームの再開ではキッカーはドリブルせず基本キックで蹴る(string playMode)
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 2);
            var ball = playMode == "goal_kick_left" ? new Vector2(-13f, 0f) : Vector2.Zero;
            var s = AtKickPosition(ball, Goal, KickKind.Basic);

            decision.SelectSkill(Scene(body, s, playMode), body).ShouldBeSameAs(decision.Kick);

            decision.CurrentBallAction.ShouldNotBeNull().Kind.ShouldBe(BallActionKind.Clear);
            decision.IsKickOffGuardActive.ShouldBe(playMode == "KickOff_Left");
        }

        [Fact]
        public void 自チームの再開では斜めに立っていても横蹴りを使わない()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 2);
            var s = AtKickPosition(new Vector2(9f, 0f), Goal, KickKind.SideLeft);

            var skill = decision.SelectSkill(Scene(body, s, "direct_free_kick_left"), body);

            skill.ShouldNotBeSameAs(decision.SideKickLeft);
            decision.CurrentBallAction.ShouldNotBeNull().Kick.ShouldBe(KickKind.PowerShot);
        }

        [Fact]
        public void GKのクリアは基本キックのままで攻撃意図をクリアとする()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 1);
            var s = new Situation(new Vector2(-14.5f, 0f), 0.0, new Vector2(-13.8f, 0.5f)) { Unum = 1, Mates = [(2, new Vector2(-5f, 0f), false)] };

            var skill = decision.SelectSkill(Scene(body, s), body);

            skill.ShouldBeOneOf(decision.Kick, decision.Walk);
            var action = decision.CurrentBallAction.ShouldNotBeNull();
            action.Kind.ShouldBe(BallActionKind.Clear);
            action.Kick.ShouldBe(KickKind.Basic);
        }

        [Fact]
        public void チェイサーでなくなれば攻撃意図を消す()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 2);
            decision.SelectSkill(Scene(body, FarBehind(Vector2.Zero)), body);
            decision.CurrentBallAction.ShouldNotBeNull();

            decision.SelectSkill(Scene(body, FarBehind(Vector2.Zero), "BeforeKickOff"), body).ShouldBeSameAs(decision.Wave);

            decision.CurrentBallAction.ShouldBeNull();
        }
    }
    /// <summary>レビュー指摘の修正: キック方向のバイアス・横蹴りのヒステリシスのリセット・ドリブルのゴールライン判定。</summary>
    public class レビュー指摘の回帰
    {
        /// <summary>ボール <paramref name="ball"/> を胴体の向き <paramref name="faceYaw"/> で蹴り足の前に置いて立つ状況。</summary>
        private static Situation Facing(Vector2 ball, double faceYaw, bool leftFoot = false)
        {
            var offset = leftFoot ? SoccerDecisionMaker.LeftFootBallOffset : SoccerDecisionMaker.KickBallOffset;
            return new Situation(PathPlanner.ComputeKickPosition(ball, faceYaw, offset), faceYaw, ball);
        }

        [Fact]
        public void ドリブルにはキック方向のバイアスを加えずゴールへ真っすぐ運ぶ()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), kickDirectionBiasDeg: 20.0, unum: 2);

            decision.SelectSkill(Scene(body, Facing(Vector2.Zero, 0.0)), body).ShouldBeSameAs(decision.Walk);

            decision.State.ShouldBe(SoccerState.Dribbling);
            Math.Abs(decision.Walk.TargetCommand.Turn).ShouldBeLessThan(0.05); // バイアス込みなら 20°/45° ≈ 0.44 旋回する
        }

        [Theory]
        [InlineData(KickKind.SideLeft, 10.0)] // 右足: バイアスをそのまま加える
        [InlineData(KickKind.SideRight, -10.0)] // 左足（右足の鏡像）: バイアスの符号を反転する
        public void 横蹴りのバイアスは蹴り足に応じて符号を変える(KickKind kind, double expectedKickYaw)
        {
            const double bias = 10.0;
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), kickDirectionBiasDeg: bias, unum: 2);
            var faceYaw = expectedKickYaw - kind.DirectionOffsetDeg();
            var s = Facing(new Vector2(9f, 0f), faceYaw, kind.IsLeftFoot());

            decision.SelectSkill(Scene(body, s), body).ShouldBeSameAs(decision.KickSkillFor(kind));

            decision.KickDirectionDeg.ShouldNotBeNull().ShouldBe(expectedKickYaw, 1.0);
        }

        [Fact]
        public void 右足の前方キックのバイアスは従来どおり加える()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), kickDirectionBiasDeg: 10.0, unum: 2);

            decision.SelectSkill(Scene(body, Facing(new Vector2(9f, 0f), 10.0)), body).ShouldBeSameAs(decision.PowerShot);

            decision.KickDirectionDeg.ShouldNotBeNull().ShouldBe(10.0, 1.0);
        }

        /// <summary>ボール (9, 0) へ 1 m 手前から狙い（相手ゴール）と 30° ずれた向きで近づく状況（横蹴りの下限 35° 未満、ヒステリシス込みなら範囲内）。</summary>
        private static Situation ThirtyDegreesOff()
        {
            var ball = new Vector2(9f, 0f);
            var (sin, cos) = MathF.SinCos(float.DegreesToRadians(-30f));
            return new Situation(ball - new Vector2(cos, sin), -30.0, ball);
        }

        [Fact]
        public void 横蹴りを続けている間はヒステリシスで横蹴りを保つ()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 2);
            decision.SelectSkill(Scene(body, AtKickPosition(new Vector2(9f, 0f), Goal, KickKind.SideLeft)), body).ShouldBeSameAs(decision.SideKickLeft);

            decision.SelectSkill(Scene(body, ThirtyDegreesOff()), body);

            decision.CurrentBallAction.ShouldNotBeNull().Kick.ShouldBe(KickKind.SideLeft);
        }

        [Theory]
        [InlineData("BeforeKickOff")] // Waiting
        [InlineData("free_kick_right")] // 相手の再開で Positioning
        public void チェイサーでない状態を挟むと横蹴りのヒステリシスを引き継がない(string interlude)
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 2);
            decision.SelectSkill(Scene(body, AtKickPosition(new Vector2(9f, 0f), Goal, KickKind.SideLeft)), body).ShouldBeSameAs(decision.SideKickLeft);

            decision.SelectSkill(Scene(body, ThirtyDegreesOff(), interlude), body);
            decision.State.ShouldNotBeOneOf(SoccerState.Approaching, SoccerState.Kicking, SoccerState.Dribbling);
            decision.SelectSkill(Scene(body, ThirtyDegreesOff()), body);

            decision.CurrentBallAction.ShouldNotBeNull().Kick.ShouldBe(KickKind.PowerShot);
        }

        [Fact]
        public void 相手ゴールの口の外ではゴールラインを越える向きにドリブルしない()
        {
            // ボール (14, 3) から正面（相手ゴール中央）へ 2 m 運ぶと (14.6, 1.1) でゴールラインの余裕を越え、ゴールの口の外。
            var ball = new Vector2(14f, 3f);
            var maxX = (float)((FieldLandmarks.FieldLength / 2.0) - BallActionSelector.DribbleSidelineMargin);

            var target = BallActionSelector.SelectDribbleTarget(ball, [], TacticsParameters.Default).ShouldNotBeNull();

            target.ShouldNotBe(Goal);
            target.X.ShouldBeLessThanOrEqualTo(maxX);
        }

        [Fact]
        public void 相手ゴールの口へはゴールラインを越えてもドリブルできる()
        {
            BallActionSelector.SelectDribbleTarget(new Vector2(14f, 0f), [], TacticsParameters.Default).ShouldBe(Goal);
        }

        [Fact]
        public void 自陣のゴールライン際では外へ出る向きにドリブルしない()
        {
            // x = -17 から 2 m 運んでも全候補の行き先が x < -14.5（ゴールラインの余裕の外）なので運ばない。
            // x = -16 からの正面は x = -14 で内側に入るので運ぶ。
            BallActionSelector.SelectDribbleTarget(new Vector2(-17f, 0f), [], TacticsParameters.Default).ShouldBeNull();
            BallActionSelector.SelectDribbleTarget(new Vector2(-16f, 0f), [], TacticsParameters.Default).ShouldBe(Goal);
        }
    }
    /// <summary>キック領域のボールで横蹴りの判定基準がずれ、整ったキックを取り消さないこと（判定基準を胴体の向きにする）。</summary>
    public class キック領域では胴体の向きで横蹴りを判定する
    {
        /// <summary>自機 <paramref name="self"/> が向き <paramref name="yaw"/> で立ち、ボールが胴体基準 (<paramref name="tx"/>, <paramref name="ty"/>) にある状況。</summary>
        private static Situation BallAtTorso(Vector2 self, double yaw, double tx, double ty)
        {
            var (sin, cos) = Math.SinCos(double.DegreesToRadians(yaw));
            var ball = self + new Vector2((float)((cos * tx) - (sin * ty)), (float)((sin * tx) + (cos * ty)));
            return new Situation(self, yaw, ball);
        }

        [Fact]
        public void ゴールを向き右足の内寄りにボールがあれば横蹴りへ切り替えず強シュートを蹴る()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 2);
            var s = BallAtTorso(new Vector2(9f, 0.12f), 0.0, 0.10, -0.12); // 自機→ボールの向きは −50°（旧判定では SideLeft）

            decision.SelectSkill(Scene(body, s), body).ShouldBeSameAs(decision.PowerShot);

            decision.CurrentKickKind.ShouldBe(KickKind.PowerShot);
        }

        [Theory]
        [InlineData(KickKind.SideLeft, -45.0, -0.14)]
        [InlineData(KickKind.SideRight, 45.0, 0.14)]
        public void 横蹴りの向きに整い蹴り足の前にボールがあれば取り消さずに横蹴りを蹴る(KickKind kind, double yaw, double ty)
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 2);
            var ballTarget = new Vector2(9f, 0f);
            var (sin, cos) = Math.SinCos(double.DegreesToRadians(yaw));
            var self = ballTarget - new Vector2((float)((cos * 0.10) - (sin * ty)), (float)((sin * 0.10) + (cos * ty)));
            var s = BallAtTorso(self, yaw, 0.10, ty); // 自機→ボールの向きは狙いから約 100° ずれる（旧判定では前方キックへ戻る）

            decision.SelectSkill(Scene(body, s), body).ShouldBeSameAs(decision.KickSkillFor(kind));

            decision.CurrentKickKind.ShouldBe(kind);
        }

        [Fact]
        public void 胴体の向きを渡さなければ従来どおり自機からボールへの向きで判定する()
        {
            var self = new Vector2(-0.10f, 0.12f); // ボール (0, 0) は胴体基準 (0.10, -0.12)

            BallActionSelector.SelectSideKick(self, Vector2.Zero, Goal).ShouldBe(KickKind.SideLeft);
            BallActionSelector.SelectSideKick(self, Vector2.Zero, Goal, selfYawDeg: 0.0).ShouldBeNull();
            BallActionSelector.SelectSideKick(self, Vector2.Zero, Goal, selfYawDeg: -45.0).ShouldBe(KickKind.SideLeft);
        }
    }
}
