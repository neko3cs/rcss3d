using System.Globalization;
using System.Numerics;
using System.Text;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Model;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Decision;

/// <summary>
/// セットプレー・反則回避（仕様 §1.11）の行動選択: 相手の再開での 2.3 m 退避、自チームの再開のキッカー／サポート分担、
/// 通常のプレーの密集回避、キックオフの自陣制限と二度蹴り防止。
/// </summary>
public static class SetPlayDecisionTests
{
    /// <summary>テストで使うチーム名。</summary>
    private const string TeamName = "FC-neko3cs";

    /// <summary>カメラ（首 0° のとき胴体原点の真上 0.16 m）。</summary>
    private static readonly Vector3 CameraAboveTorso = new(0f, 0f, 0.16f);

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

    /// <summary>試合の状況（自分・味方・相手・ボール）。</summary>
    /// <param name="Unum">自分の背番号。</param>
    /// <param name="Side">自チームのサイド（<c>left</c>/<c>right</c>）。</param>
    /// <param name="Self">自分の位置（m、自チーム基準）。</param>
    /// <param name="YawDeg">自分の向き（deg）。</param>
    private sealed record Situation(int Unum, string Side, Vector2 Self, double YawDeg = 0.0)
    {
        /// <summary>味方（背番号・位置）。発話で共有する。</summary>
        public (int Unum, Vector2 Position)[] Mates { get; init; } = [];

        /// <summary>相手選手の位置。視覚で観測する。</summary>
        public Vector2[] Opponents { get; init; } = [];
    }

    /// <summary>状況 <paramref name="s"/> をプレイモード <paramref name="playMode"/>・ボール <paramref name="ball"/> で観測した世界モデルを作る（時刻 10 s）。</summary>
    private static WorldModel Scene(BodyModel body, Situation s, string playMode, Vector2 ball)
    {
        var world = new WorldModel(teamName: TeamName);
        world.Update(Parse(string.Create(CultureInfo.InvariantCulture, $"(time (now 10))(GS (unum {s.Unum}) (team {s.Side}) (t 100) (pm {playMode}))")), body);
        world.ResetPose(s.Self.X, s.Self.Y, s.YawDeg, 0.4);
        Observe(world, body, s, 10.02, playMode, ball);
        return world;
    }

    /// <summary>時刻 <paramref name="time"/> にプレイモード・ボール・相手を視覚で、味方を発話で受け取る。</summary>
    private static void Observe(WorldModel world, BodyModel body, Situation s, double time, string playMode, Vector2 ball, Vector2[]? opponents = null)
    {
        var frame = new StringBuilder();
        frame.Append(CultureInfo.InvariantCulture, $"(time (now {time}))(GS (t 100) (pm {playMode}))(See ");
        frame.Append(Pol("B", ToCamera(ball, s, -0.36f)));
        var id = 1;
        foreach (var opponent in opponents ?? s.Opponents)
        {
            frame.Append(CultureInfo.InvariantCulture, $"(P (team Enemy) (id {id++}) {Pol("head", ToCamera(opponent, s, 0f))})");
        }
        frame.Append(')');
        foreach (var (unum, position) in s.Mates)
        {
            frame.Append(CultureInfo.InvariantCulture, $"(hear {TeamName} {time} 0 {TeamComm.Encode(new TeamMessage(unum, position, false, null))})");
        }
        world.Update(Parse(frame.ToString()), body);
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

    /// <summary>ボール <paramref name="ball"/> を相手ゴールへ蹴れる位置・向きの状況（自機がキック位置に立つ）。</summary>
    private static Situation AtKickPosition(int unum, string side, Vector2 ball)
    {
        var yaw = PathPlanner.DirectionDeg(ball, SoccerDecisionMaker.OpponentGoal);
        return new Situation(unum, side, PathPlanner.ComputeKickPosition(ball, yaw, SoccerDecisionMaker.KickBallOffset), yaw);
    }

    /// <summary>相手のキックオフ・セットプレーでは 2.3 m の禁止円に入らない。</summary>
    public class 相手の再開ではボールから離れる
    {
        /// <summary>
        /// 自分がボールを蹴れる位置にいても蹴らず、禁止円の外へ目標を置いて真っ先に退避する（右チームでは左右を読み替える）。
        /// </summary>
        [Theory]
        [InlineData("free_kick_right", "left", -5.0, 3.0)]
        [InlineData("free_kick_left", "right", -5.0, 3.0)]
        [InlineData("direct_free_kick_right", "left", -8.0, -2.0)]
        [InlineData("KickIn_Right", "left", 2.0, -9.9)]
        [InlineData("KickIn_Left", "right", 2.0, 9.9)]
        [InlineData("corner_kick_right", "left", -14.9, 9.9)]
        [InlineData("corner_kick_left", "right", -14.9, -9.9)]
        [InlineData("goal_kick_right", "left", 13.5, 1.0)]
        [InlineData("offside_left", "left", 3.0, 0.0)]
        [InlineData("pass_right", "left", -1.0, 4.0)]
        [InlineData("KickOff_Right", "left", 0.0, 0.0)]
        [InlineData("KickOff_Left", "right", 0.0, 0.0)]
        public void 蹴らずに禁止円の外へ退避する(string playMode, string side, double bx, double by)
        {
            var body = UprightBodyWithHead();
            var ball = new Vector2((float)bx, (float)by);
            var situation = AtKickPosition(7, side, ball);
            var world = Scene(body, situation, playMode, ball);
            SoccerDecisionMaker.CanKick(world, situation.YawDeg).ShouldBeTrue(); // 通常なら蹴れる位置
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 7);

            decision.SelectSkill(world, body).ShouldBeSameAs(decision.Walk);

            decision.CurrentPlayMode.IsOpponentRestart.ShouldBeTrue();
            decision.State.ShouldBe(SoccerState.Positioning);
            var target = decision.CurrentTarget.ShouldNotBeNull();
            Vector2.Distance(target, ball).ShouldBeGreaterThanOrEqualTo((float)SetPlayRules.OpponentRestartKeepOutRadius - 1e-3f);
            Vector2.Distance(decision.CurrentWaypoint.ShouldNotBeNull(), ball).ShouldBeGreaterThan((float)SetPlayRules.OpponentRestartKeepOutRadius);
            decision.Walk.TargetCommand.IsStop.ShouldBeFalse();
            if (decision.CurrentPlayMode.IsKickOffPhase)
            {
                target.X.ShouldBeLessThanOrEqualTo((float)SetPlayRules.KickOffMaxX);
            }
        }

        /// <summary>チェイサー以外の味方も、フォーメーション目標を禁止円の外へ補正する。</summary>
        [Fact]
        public void チェイサー以外も禁止円の外で待つ()
        {
            var body = UprightBodyWithHead();
            var ball = new Vector2(-2f, 0f);
            // 味方 #9 がボールに最も近くチェイサー役（マーク）、自分 #6 はボールの 1 m 横に立つ。
            var situation = new Situation(6, "left", new Vector2(-2f, 1f)) { Mates = [(9, new Vector2(-2.3f, 0f))] };
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 6);

            decision.SelectSkill(Scene(body, situation, "free_kick_right", ball), body).ShouldBeSameAs(decision.Walk);

            decision.LastAssignment.ShouldNotBeNull().ChaserUnum.ShouldBe(9);
            decision.CurrentRole.ShouldNotBe(TeamRole.Chaser);
            Vector2.Distance(decision.CurrentTarget.ShouldNotBeNull(), ball).ShouldBeGreaterThanOrEqualTo(2.3f - 1e-3f);
            Vector2.Distance(decision.CurrentWaypoint.ShouldNotBeNull(), ball).ShouldBeGreaterThan(2.3f);
        }

        /// <summary>GK も相手の再開では禁止円を守り、ダイブ・キックせず円の外へ退避する。</summary>
        [Theory]
        [InlineData("free_kick_right", -12.8, 0.3)]
        [InlineData("direct_free_kick_right", -13.6, -0.5)]
        public void GKも禁止円の外へ退避する(string playMode, double bx, double by)
        {
            var body = UprightBodyWithHead();
            var ball = new Vector2((float)bx, (float)by);
            var situation = new Situation(1, "left", new Vector2(-14.2f, 0f)) { Mates = [(2, new Vector2(-5f, 0f))] };
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 1);

            decision.SelectSkill(Scene(body, situation, playMode, ball), body).ShouldBeSameAs(decision.Walk);

            decision.State.ShouldBe(SoccerState.Positioning);
            decision.CurrentRole.ShouldBe(TeamRole.Goalkeeper);
            Vector2.Distance(decision.CurrentTarget.ShouldNotBeNull(), ball).ShouldBeGreaterThanOrEqualTo(2.3f - 1e-3f);
            Vector2.Distance(decision.CurrentWaypoint.ShouldNotBeNull(), ball).ShouldBeGreaterThan(2.3f);
        }

        /// <summary>
        /// 禁止円の内側（ボールから 2.15 m）では、押し出した目標（2.3 m）まで到着許容範囲内でボールを向いていても止まらず、
        /// 半径の外へ出るまで退避を続ける。
        /// </summary>
        [Fact]
        public void 禁止円の内側では到着許容範囲内でも止まらない()
        {
            var body = UprightBodyWithHead();
            var ball = new Vector2(-10f, 0f);
            // 自分 #6 の中央 MF 枠はボールの 2.0 m 後方（円の内側）なので、目標はボールから 2.3 m 後方の (-12.3, 0) に押し出される。
            var situation = new Situation(6, "left", new Vector2(-12.15f, 0f)) { Mates = [(9, new Vector2(-9.5f, 1f))] };
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 6);

            decision.SelectSkill(Scene(body, situation, "free_kick_right", ball), body).ShouldBeSameAs(decision.Walk);

            decision.LastAssignment.ShouldNotBeNull().ChaserUnum.ShouldBe(9);
            var target = decision.CurrentTarget.ShouldNotBeNull();
            Vector2.Distance(target, ball).ShouldBe(2.3f, 1e-3f);
            Vector2.Distance(situation.Self, target).ShouldBeLessThanOrEqualTo((float)SoccerDecisionMaker.ArrivalTolerance);
            decision.Walk.TargetCommand.IsStop.ShouldBeFalse();
        }

        /// <summary>背番号不明（ロール割り当てなし）でも相手の再開では蹴らずに退避する。</summary>
        [Fact]
        public void 背番号不明でも退避する()
        {
            var body = UprightBodyWithHead();
            var ball = new Vector2(-3f, 2f);
            var situation = AtKickPosition(7, "left", ball);
            var world = new WorldModel(teamName: TeamName);
            world.Update(Parse("(time (now 10))(GS (team left) (t 100) (pm KickIn_Right))"), body);
            world.ResetPose(situation.Self.X, situation.Self.Y, situation.YawDeg, 0.4);
            Observe(world, body, situation with { Mates = [] }, 10.02, "KickIn_Right", ball);
            var decision = new SoccerDecisionMaker(RobotType.Nao());

            decision.SelectSkill(world, body).ShouldBeSameAs(decision.Walk);

            Vector2.Distance(decision.CurrentTarget.ShouldNotBeNull(), ball).ShouldBeGreaterThanOrEqualTo(2.3f - 1e-3f);
        }
    }

    /// <summary>自チームのセットプレーではキッカー 1 人だけがボールへ行き、他は離れてパスを待つ。</summary>
    public class 自チームの再開はキッカーとサポートに分かれる
    {
        /// <summary>ボールに最も近い自分がキッカーになり、蹴れる位置ならキックする。</summary>
        [Theory]
        [InlineData("KickIn_Left", "left")]
        [InlineData("KickIn_Right", "right")]
        [InlineData("free_kick_left", "left")]
        [InlineData("corner_kick_left", "left")]
        [InlineData("offside_right", "left")]
        [InlineData("pass_left", "left")]
        public void 最も近い自分がキッカーとして蹴る(string playMode, string side)
        {
            var body = UprightBodyWithHead();
            var ball = new Vector2(-2f, -1f);
            var situation = AtKickPosition(7, side, ball) with { Mates = [(8, new Vector2(-4f, 3f))] };
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 7);

            decision.SelectSkill(Scene(body, situation, playMode, ball), body).ShouldBeSameAs(decision.Kick);

            decision.CurrentPlayMode.IsOwnRestart.ShouldBeTrue();
            decision.LastAssignment.ShouldNotBeNull().ChaserUnum.ShouldBe(7);
        }

        /// <summary>キッカー以外はボールから 2.5 m 以上離れた位置を目標にし、内側にいれば外へ出る。</summary>
        [Fact]
        public void キッカー以外はボールから離れる()
        {
            var body = UprightBodyWithHead();
            var ball = new Vector2(-2f, -9.5f);
            var kicker = AtKickPosition(7, "left", ball).Self;
            var situation = new Situation(8, "left", new Vector2(-1.2f, -8.4f)) { Mates = [(7, kicker)] };
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 8);

            decision.SelectSkill(Scene(body, situation, "KickIn_Left", ball), body).ShouldBeSameAs(decision.Walk);

            decision.LastAssignment.ShouldNotBeNull().ChaserUnum.ShouldBe(7);
            decision.State.ShouldBe(SoccerState.Positioning);
            Vector2.Distance(decision.CurrentTarget.ShouldNotBeNull(), ball).ShouldBeGreaterThanOrEqualTo((float)SetPlayRules.OwnRestartSupportDistance - 1e-3f);
            Vector2.Distance(decision.CurrentWaypoint.ShouldNotBeNull(), ball).ShouldBeGreaterThan((float)SetPlayRules.OwnRestartSupportDistance);
        }

        /// <summary>ロール割り当ては何人いてもチェイサー（キッカー）をちょうど 1 人にする。</summary>
        [Fact]
        public void キッカーはちょうど1人()
        {
            TeamPlayer[] team =
            [
                new(1, new Vector2(-14f, 0f), false),
                new(2, new Vector2(-2.5f, -8f), false),
                new(3, new Vector2(-1.5f, -8.5f), false),
                new(4, new Vector2(-2.6f, -9f), false),
                new(5, new Vector2(-6f, 0f), false),
            ];

            var result = RoleAssignment.Assign(team, new Vector2(-2f, -9.5f));

            result.Roles.Values.Count(r => r.Role == TeamRole.Chaser).ShouldBe(1);
            result.ChaserUnum.ShouldBe(4);
        }

        /// <summary>
        /// 自チームのゴールキックでは、ボールがペナルティエリア外でも GK をキッカー候補にし、GK が最も近ければ GK がクリアに行く
        /// （待機位置に留まって誰も蹴らない状態にならない）。通常のプレーでは同じ配置でもフィールドプレーヤーが追う。
        /// </summary>
        [Theory]
        [InlineData("goal_kick_left", "left")]
        [InlineData("goal_kick_right", "right")]
        public void ゴールキックはGKが蹴りに行く(string playMode, string side)
        {
            var body = UprightBodyWithHead();
            var ball = new Vector2(-13f, 2.5f);
            RoleAssignment.IsInOwnPenaltyArea(ball).ShouldBeFalse();
            var situation = new Situation(1, side, new Vector2(-14f, 0f)) { Mates = [(4, new Vector2(-10f, 5f))] };
            var goalKick = new SoccerDecisionMaker(RobotType.Nao(), unum: 1);
            var playOn = new SoccerDecisionMaker(RobotType.Nao(), unum: 1);

            goalKick.SelectSkill(Scene(body, situation, playMode, ball), body);
            playOn.SelectSkill(Scene(body, situation, "PlayOn", ball), body);

            goalKick.LastAssignment.ShouldNotBeNull().ChaserUnum.ShouldBe(1);
            goalKick.CurrentRole.ShouldBe(TeamRole.Chaser);
            goalKick.State.ShouldBeOneOf(SoccerState.Approaching, SoccerState.Kicking);
            playOn.LastAssignment.ShouldNotBeNull().ChaserUnum.ShouldBe(4);
            playOn.CurrentRole.ShouldBe(TeamRole.Goalkeeper);
        }

        /// <summary>ペナルティエリア内のゴールキックで蹴れる位置にいる GK はダイブ待ちせずに蹴る。</summary>
        [Fact]
        public void エリア内のゴールキックでGKは蹴る()
        {
            var body = UprightBodyWithHead();
            var ball = new Vector2(-14f, 0f);
            var situation = AtKickPosition(1, "left", ball) with { Mates = [(4, new Vector2(-8f, 5f))] };
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 1);

            var skill = decision.SelectSkill(Scene(body, situation, "goal_kick_left", ball), body);

            decision.CurrentRole.ShouldBe(TeamRole.Chaser);
            decision.State.ShouldNotBe(SoccerState.Diving);
            decision.State.ShouldBeOneOf(SoccerState.Approaching, SoccerState.Kicking);
            skill.ShouldBeOneOf(decision.Kick, decision.Walk);
        }

        /// <summary>自チームの再開でキッカーでない GK も、待機位置をボールから 2.5 m 以上に補正する。</summary>
        [Fact]
        public void キッカーでないGKもボールから離れる()
        {
            var body = UprightBodyWithHead();
            var ball = new Vector2(-12.5f, 0f);
            var situation = new Situation(1, "left", new Vector2(-14.2f, 0f)) { Mates = [(4, new Vector2(-12.3f, 0.1f))] };
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 1);

            decision.SelectSkill(Scene(body, situation, "free_kick_left", ball), body);

            decision.LastAssignment.ShouldNotBeNull().ChaserUnum.ShouldBe(4);
            decision.CurrentRole.ShouldBe(TeamRole.Goalkeeper);
            Vector2.Distance(decision.CurrentTarget.ShouldNotBeNull(), ball).ShouldBeGreaterThanOrEqualTo((float)SetPlayRules.OwnRestartSupportDistance - 1e-3f);
        }
    }

    /// <summary>通常のプレーではチェイサーとサポーター 1 人以外はボールの 2.5 m 以内に入らない（MaxTouchGroupSize = 2）。</summary>
    public class 通常のプレーの密集回避
    {
        /// <summary>3 人目以降は 2.5 m の外へ目標を置き、内側にいれば外へ出る。</summary>
        [Fact]
        public void 三人目は密集の外へ出る()
        {
            var body = UprightBodyWithHead();
            var ball = Vector2.Zero;
            var situation = new Situation(4, "left", new Vector2(-1.2f, -1.0f))
            {
                Mates = [(2, new Vector2(-0.4f, 0f)), (3, new Vector2(-1.0f, 0.6f))],
            };
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 4);

            decision.SelectSkill(Scene(body, situation, "PlayOn", ball), body).ShouldBeSameAs(decision.Walk);

            var assignment = decision.LastAssignment.ShouldNotBeNull();
            assignment.ChaserUnum.ShouldBe(2);
            assignment.SupporterUnum.ShouldBe(3);
            decision.State.ShouldBe(SoccerState.Positioning);
            Vector2.Distance(decision.CurrentTarget.ShouldNotBeNull(), ball).ShouldBeGreaterThanOrEqualTo((float)SetPlayRules.CrowdingKeepOutRadius - 1e-3f);
            Vector2.Distance(decision.CurrentWaypoint.ShouldNotBeNull(), ball).ShouldBeGreaterThan((float)SetPlayRules.CrowdingKeepOutRadius);
        }

        /// <summary>サポーター（チェイサー以外で最もボールに近い選手）は制限されず、フォーメーション目標へそのまま向かう。</summary>
        [Fact]
        public void サポーターは制限されない()
        {
            var body = UprightBodyWithHead();
            var situation = new Situation(3, "left", new Vector2(-1.0f, 0.6f))
            {
                Mates = [(2, new Vector2(-0.4f, 0f)), (4, new Vector2(-1.2f, -1.0f))],
            };
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 3);

            decision.SelectSkill(Scene(body, situation, "PlayOn", Vector2.Zero), body);

            var assignment = decision.LastAssignment.ShouldNotBeNull();
            assignment.SupporterUnum.ShouldBe(3);
            decision.FormationTarget.ShouldBe(assignment.For(3)!.Value.Target);
        }

        /// <summary>サポーターはチェイサーと GK を除いてボールに最も近い選手で、いなければ <c>null</c>。</summary>
        [Fact]
        public void サポーターの選び方()
        {
            TeamPlayer[] team =
            [
                new(1, new Vector2(-14f, 0f), false),
                new(2, new Vector2(-0.5f, 0f), false),
                new(3, new Vector2(-1f, 0f), true),
                new(4, new Vector2(-2f, 0f), false),
            ];

            RoleAssignment.Assign(team, Vector2.Zero).SupporterUnum.ShouldBe(4); // #3 は転倒ペナルティで後回し
            RoleAssignment.Assign([new TeamPlayer(2, Vector2.Zero, false)], Vector2.Zero).SupporterUnum.ShouldBeNull();
            RoleAssignment.Assign([new TeamPlayer(1, new Vector2(-14f, 0f), false), new TeamPlayer(2, Vector2.Zero, false)], Vector2.Zero)
                .SupporterUnum.ShouldBeNull();
            RoleAssignment.Assign(team, null).SupporterUnum.ShouldBeNull();
        }
    }

    /// <summary>キックオフでは相手陣に入らず、キッカーは他の選手が触れるまで二度蹴りしない。</summary>
    public class キックオフの制約
    {
        /// <summary>フォワード枠が相手陣にある戦術でも、キックオフ中は自陣（x ≤ −0.15）に留まり、通常のプレーなら相手陣へ出る。</summary>
        [Theory]
        [InlineData("KickOff_Left", "left")]
        [InlineData("KickOff_Right", "right")]
        [InlineData("KickOff_Right", "left")]
        [InlineData("KickOff_Left", "right")]
        public void キックオフ中は相手陣に入らない(string playMode, string side)
        {
            var body = UprightBodyWithHead();
            var tactics = TacticsParameters.Default with { ForwardBaseXOffset = 3.0 };
            var kicker = AtKickPosition(10, side, Vector2.Zero).Self;
            var situation = new Situation(9, side, new Vector2(-1f, 3f)) { Mates = [(10, kicker), (8, new Vector2(-6f, 0f))] };
            var kickOff = new SoccerDecisionMaker(RobotType.Nao(), unum: 9, tactics: tactics);
            var playOn = new SoccerDecisionMaker(RobotType.Nao(), unum: 9, tactics: tactics);

            kickOff.SelectSkill(Scene(body, situation, playMode, Vector2.Zero), body);
            playOn.SelectSkill(Scene(body, situation, "PlayOn", Vector2.Zero), body);

            kickOff.CurrentPlayMode.IsKickOffPhase.ShouldBeTrue();
            kickOff.State.ShouldBe(SoccerState.Positioning);
            kickOff.CurrentTarget.ShouldNotBeNull().X.ShouldBeLessThanOrEqualTo((float)SetPlayRules.KickOffMaxX);
            kickOff.CurrentWaypoint.ShouldNotBeNull().X.ShouldBeLessThanOrEqualTo((float)SetPlayRules.KickOffMaxX);
            Vector2.Distance(kickOff.CurrentTarget.Value, Vector2.Zero).ShouldBeGreaterThanOrEqualTo(2.3f - 1e-3f);
            playOn.CurrentTarget.ShouldNotBeNull().X.ShouldBeGreaterThan(0f);
        }

        /// <summary>自チームのキックオフのキッカーは自陣側からボールへ寄る。</summary>
        [Fact]
        public void キッカーは自陣側から寄る()
        {
            var body = UprightBodyWithHead();
            var situation = new Situation(10, "left", new Vector2(-2f, 1.5f));
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 10);

            decision.SelectSkill(Scene(body, situation, "KickOff_Left", Vector2.Zero), body).ShouldBeSameAs(decision.Walk);

            decision.State.ShouldBe(SoccerState.Approaching);
            decision.CurrentTarget.ShouldNotBeNull().X.ShouldBeLessThanOrEqualTo((float)SoccerDecisionMaker.KickOffKickerMaxX);
            decision.CurrentWaypoint.ShouldNotBeNull().X.ShouldBeLessThanOrEqualTo((float)SoccerDecisionMaker.KickOffKickerMaxX);
        }

        /// <summary>BeforeKickOff は両サイドとも beam 待ちで移動目標を持たない。</summary>
        [Theory]
        [InlineData("left")]
        [InlineData("right")]
        public void キックオフ前は待機する(string side)
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 10);

            decision.SelectSkill(Scene(body, new Situation(10, side, new Vector2(-1f, 0f)), "BeforeKickOff", Vector2.Zero), body).ShouldBeSameAs(decision.Wave);

            decision.CurrentTarget.ShouldBeNull();
        }

        /// <summary>キックオフで蹴った直後は二度蹴り防止が有効になり、PlayOn でもボールを追わずに離れる。</summary>
        [Fact]
        public void キックオフで蹴った後はボールを追わない()
        {
            var body = UprightBodyWithHead();
            var situation = AtKickPosition(10, "left", Vector2.Zero);
            var world = Scene(body, situation, "KickOff_Left", Vector2.Zero);
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 10);

            decision.SelectSkill(world, body).ShouldBeSameAs(decision.Kick);
            decision.IsKickOffGuardActive.ShouldBeTrue();

            var ball = new Vector2(0.5f, 0f);
            Observe(world, body, situation, 10.5, "PlayOn", ball);
            decision.SelectSkill(world, body).ShouldBeSameAs(decision.Walk);

            decision.IsKickOffGuardActive.ShouldBeTrue();
            decision.State.ShouldBe(SoccerState.Positioning);
            decision.CurrentRole.ShouldNotBe(TeamRole.Chaser);
            decision.LastAssignment.ShouldNotBeNull().ChaserUnum.ShouldBeNull();
            Vector2.Distance(decision.CurrentTarget.ShouldNotBeNull(), ball).ShouldBeGreaterThanOrEqualTo((float)SetPlayRules.CrowdingKeepOutRadius - 1e-3f);
        }

        /// <summary>二度蹴り防止中は味方がチェイサーを引き継ぐ。</summary>
        [Fact]
        public void 二度蹴り防止中は味方がチェイサーになる()
        {
            var body = UprightBodyWithHead();
            var situation = AtKickPosition(10, "left", Vector2.Zero) with { Mates = [(9, new Vector2(-1.5f, 3f))] };
            var world = Scene(body, situation, "KickOff_Left", Vector2.Zero);
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 10);
            decision.SelectSkill(world, body).ShouldBeSameAs(decision.Kick);

            Observe(world, body, situation, 10.5, "PlayOn", new Vector2(0.6f, 0f));
            decision.SelectSkill(world, body);

            decision.LastAssignment.ShouldNotBeNull().ChaserUnum.ShouldBe(9);
            decision.CurrentRole.ShouldNotBe(TeamRole.Chaser);
        }

        /// <summary>
        /// 解除条件: 他の選手がボールに触れた（0.35 m 以内）、タイムアウト、キックオフのまま（空振り）、プレイモードの変化。
        /// 1 対 1 で味方がいなくてもいずれかで必ず解除され、再びボールを追う。
        /// </summary>
        [Theory]
        [InlineData("touch")]
        [InlineData("timeout")]
        [InlineData("miss")]
        [InlineData("modeChange")]
        public void 解除条件を満たせば再びボールを追う(string condition)
        {
            var body = UprightBodyWithHead();
            var situation = AtKickPosition(10, "left", Vector2.Zero);
            var world = Scene(body, situation, "KickOff_Left", Vector2.Zero);
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 10);
            decision.SelectSkill(world, body).ShouldBeSameAs(decision.Kick);
            var ball = new Vector2(1f, 0f);

            switch (condition)
            {
                case "touch":
                    Observe(world, body, situation, 10.5, "PlayOn", ball, [new Vector2(1.2f, 0f)]);
                    break;
                case "timeout":
                    Observe(world, body, situation, 10.02 + SoccerDecisionMaker.KickOffDoubleTouchTimeoutSeconds + 0.1, "PlayOn", ball);
                    break;
                case "miss":
                    ball = Vector2.Zero;
                    Observe(world, body, situation, 10.02 + SoccerDecisionMaker.KickOffMissRetrySeconds + 0.1, "KickOff_Left", ball);
                    break;
                default:
                    Observe(world, body, situation, 10.5, "KickIn_Left", ball);
                    break;
            }
            var skill = decision.SelectSkill(world, body);

            decision.CurrentRole.ShouldBe(TeamRole.Chaser);
            if (condition == "miss")
            {
                // 空振りなら蹴り直し、その新しいキックで二度蹴り防止がまた有効になる。
                skill.ShouldBeSameAs(decision.Kick);
            }
            else
            {
                decision.IsKickOffGuardActive.ShouldBeFalse();
            }
        }

        /// <summary>解除条件を満たさない間（他者が遠く、時間内）は二度蹴り防止を保つ。</summary>
        [Fact]
        public void 解除条件を満たさなければ保つ()
        {
            var body = UprightBodyWithHead();
            var situation = AtKickPosition(10, "left", Vector2.Zero);
            var world = Scene(body, situation, "KickOff_Left", Vector2.Zero);
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 10);
            decision.SelectSkill(world, body).ShouldBeSameAs(decision.Kick);

            Observe(world, body, situation, 12.0, "PlayOn", new Vector2(1f, 0f), [new Vector2(2.5f, 0f)]);
            decision.SelectSkill(world, body);

            decision.IsKickOffGuardActive.ShouldBeTrue();
        }

        /// <summary>通常のプレーや相手のキックオフ後に蹴っても二度蹴り防止は有効にならない。</summary>
        [Fact]
        public void 通常のプレーのキックでは有効にならない()
        {
            var body = UprightBodyWithHead();
            // 正面に相手が迫りドリブルの進路が無いので、通常のプレーでも前方へ蹴り出す。
            var situation = AtKickPosition(10, "left", Vector2.Zero) with { Opponents = [new Vector2(0.9f, 0f)] };
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 10);

            decision.SelectSkill(Scene(body, situation, "PlayOn", Vector2.Zero), body).ShouldBeSameAs(decision.Kick);

            decision.IsKickOffGuardActive.ShouldBeFalse();
        }
    }

    /// <summary>既存の GK・通常のプレーの行動を壊していないこと。</summary>
    public class 既存行動の回帰
    {
        /// <summary>通常のプレーでは GK はシュートにダイブし、相手の再開中はダイブせず禁止円を守る。</summary>
        [Fact]
        public void 通常のプレーのGKはダイブする()
        {
            var body = UprightBodyWithHead();
            var situation = new Situation(1, "left", new Vector2(-14.2f, 0f)) { Mates = [(2, new Vector2(-5f, 0f))] };

            WorldModel ShotScene(string playMode)
            {
                var world = Scene(body, situation, playMode, new Vector2(-12f, 0.6f));
                for (var i = 1; i < 4; i++)
                {
                    Observe(world, body, situation, 10.02 + (i * 0.06), playMode, new Vector2(-12f - (6f * 0.06f * i), 0.6f));
                }
                return world;
            }

            var playOn = new SoccerDecisionMaker(RobotType.Nao(), unum: 1);
            var freeKick = new SoccerDecisionMaker(RobotType.Nao(), unum: 1);

            playOn.SelectSkill(ShotScene("PlayOn"), body).ShouldBeSameAs(playOn.DiveLeft);
            freeKick.SelectSkill(ShotScene("free_kick_right"), body).ShouldBeSameAs(freeKick.Walk);

            playOn.State.ShouldBe(SoccerState.Diving);
            freeKick.State.ShouldBe(SoccerState.Positioning);
        }

        /// <summary>通常のプレーでボールの後方にいるチェイサーは従来どおりキック位置へ向かう。</summary>
        [Fact]
        public void 通常のプレーのチェイサーはキック位置へ向かう()
        {
            var body = UprightBodyWithHead();
            var decision = new SoccerDecisionMaker(RobotType.Nao(), unum: 10);

            decision.SelectSkill(Scene(body, new Situation(10, "left", new Vector2(-2f, 0f)), "PlayOn", Vector2.Zero), body).ShouldBeSameAs(decision.Walk);

            decision.State.ShouldBe(SoccerState.Approaching);
            decision.CurrentRole.ShouldBe(TeamRole.Chaser);
            decision.CurrentTarget.ShouldNotBeNull().X.ShouldBe(-SoccerDecisionMaker.KickBallOffset.X, 1e-3f);
        }
    }
}
