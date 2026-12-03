using System.Globalization;
using System.Numerics;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Drawing;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Runtime;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Tests.Runtime;

/// <summary>実行ループ（アーキテクチャ §4）: 1 フレーム受信ごとに 1 フレームの送信メッセージを作る。</summary>
public static class AgentRuntimeTests
{
    public class beam可能なプレイモードで配置と姿勢をリセットする
    {
        [Fact]
        public void モードに入った最初のサイクルだけbeamし関節指令とsynは毎サイクル送る()
        {
            var runtime = new AgentRuntime(new AgentOptions(), new WaveDecisionMaker(), TextWriter.Null);
            const string beforeKickOff = "(time (now 0.02))(GS (t 0) (pm BeforeKickOff))(HJ (n hj1) (ax 0))";

            var first = runtime.StepOnce(beforeKickOff);
            var second = runtime.StepOnce(beforeKickOff);

            first.ShouldStartWith("(beam -2 0 0)(he1 ", Case.Sensitive);
            second.ShouldNotContain("beam", Case.Sensitive);
            second.ShouldEndWith("(syn)", Case.Sensitive);
            runtime.Cycles.ShouldBe(2);
        }

        [Fact]
        public void 転倒していれば待機時間をおいて再びbeamしプレイモードが変わればすぐbeamする()
        {
            var runtime = new AgentRuntime(new AgentOptions(), new WaveDecisionMaker(), TextWriter.Null);
            const string beforeKickOffUpright = "(time (now 0.02))(GS (t 0) (pm BeforeKickOff))(ACC (n torso) (a 0 0 9.81))";
            const string beforeKickOffFallen = "(time (now 0.02))(GS (t 0) (pm BeforeKickOff))(ACC (n torso) (a 9.8 0 0.5))";
            const string goalLeft = "(time (now 0.02))(GS (t 10) (pm Goal_Left))(ACC (n torso) (a 0 0 9.81))";

            runtime.StepOnce(beforeKickOffUpright).ShouldStartWith("(beam ", Case.Sensitive);
            runtime.StepOnce(beforeKickOffFallen).ShouldNotContain("beam", Case.Sensitive); // 待機時間内

            for (var i = 0; i < 48; i++)
            {
                runtime.StepOnce(beforeKickOffFallen).ShouldNotContain("beam", Case.Sensitive);
            }
            runtime.StepOnce(beforeKickOffFallen).ShouldStartWith("(beam ", Case.Sensitive); // 50 サイクルの待機が明けた

            runtime.StepOnce(goalLeft).ShouldStartWith("(beam ", Case.Sensitive); // プレイモードが変わった
        }

        [Fact]
        public void 実行中の起き上がりを打ち切ってすぐ手振りに切り替える()
        {
            using var log = new StringWriter();
            var decision = new BasicDecisionMaker(RobotType.Nao());
            var runtime = new AgentRuntime(new AgentOptions { Draw = false }, decision, log);

            // PlayOn 中に仰向けが確定し GetUpBack が始まる。
            for (var i = 0; i < 10; i++)
            {
                runtime.StepOnce(string.Create(CultureInfo.InvariantCulture,
                    $"(time (now {1.0 + i * 0.02:F2}))(GS (t 1) (pm PlayOn))(ACC (n torso) (a 0 9.8 0.3))"));
            }
            log.ToString().ShouldContain("-> GetUpBack", Case.Sensitive);

            // Goal_Left へ遷移すると beam し、直ちに Wave へ切り替わらなければならない。
            var msg = runtime.StepOnce("(time (now 2.00))(GS (t 2) (pm Goal_Left))(ACC (n torso) (a 0 9.8 0.3))");
            msg.ShouldStartWith("(beam ", Case.Sensitive);
            log.ToString().ShouldContain("GetUpBack -> Wave", Case.Sensitive);
        }
    }

    public class チームサイド未確定時に警告を出力する
    {
        [Fact]
        public void 規定サイクルを過ぎてもサイドが不明なら警告をログに出す()
        {
            using var log = new StringWriter();
            var runtime = new AgentRuntime(new AgentOptions(), new WaveDecisionMaker(), log);
            const string frameWithoutSide = "(time (now 0.02))(GS (t 0) (pm BeforeKickOff))(HJ (n hj1) (ax 0))";

            for (var i = 0; i <= 10; i++)
            {
                runtime.StepOnce(frameWithoutSide);
            }

            log.ToString().ShouldContain("Warning: team side is still Unknown", Case.Sensitive);
        }
    }

    public class 定期ステータスログに自己位置とボール位置を出力する
    {
        /// <summary>状態ログが出る 250 サイクル目まで同じフレームを処理し、ログを返す。</summary>
        private static string RunUntilStatus(string frame)
        {
            using var log = new StringWriter();
            var runtime = new AgentRuntime(new AgentOptions { Draw = false }, new WaveDecisionMaker(), log);
            for (var i = 0; i <= 250; i++)
            {
                runtime.StepOnce(frame);
            }
            return log.ToString();
        }

        [Fact]
        public void 自己位置が推定済みならposをボールが新しければballを追記する()
        {
            // beam で自己位置が (-2, 0, 0) にリセットされ、毎サイクル正面 1 m にボールが見える。
            var log = RunUntilStatus("(time (now 1.00))(GS (team left) (t 0) (pm BeforeKickOff))(See (B (pol 1 0 0)))");

            log.ShouldContain("cycle=250 ", Case.Sensitive);
            log.ShouldContain(" pos=(-2.00,0.00,0)", Case.Sensitive);
            log.ShouldContain(" ball=(", Case.Sensitive);
        }

        [Fact]
        public void 自己位置もボールも無ければ追記しない()
        {
            var log = RunUntilStatus("(time (now 1.00))(GS (team left) (t 0) (pm PlayOn))");

            log.ShouldContain("cycle=250 ", Case.Sensitive);
            log.ShouldNotContain("pos=", Case.Sensitive);
            log.ShouldNotContain("ball=", Case.Sensitive);
        }
    }

    public class RoboVizへエージェント状態を描画する
    {
        [Fact]
        public void サイドが確定するまでは描かず確定後は毎サイクル状態を描いて自分のバッファを切り替える()
        {
            var drawer = new RecordingDrawer();
            var runtime = new AgentRuntime(new AgentOptions { Unum = 10 }, new WaveDecisionMaker(), TextWriter.Null, drawer);

            runtime.StepOnce("(time (now 0.02))(GS (t 0) (pm PlayOn))");
            drawer.Calls.ShouldBeEmpty(); // サイド不明

            runtime.StepOnce("(time (now 0.04))(GS (unum 10) (team right) (t 0) (pm PlayOn))(ACC (n torso) (a 0 0 9.81))");
            runtime.StepOnce("(time (now 0.06))(GS (t 0) (pm PlayOn))(ACC (n torso) (a 0 0 9.81))");

            // 右チームなので自チーム基準の beam 位置 (-2, 0) はフィールド絶対座標 (2, -0) に反転して描く。
            drawer.Calls.ShouldBe(
                [
                    "agent Right 10 Wave Unknown",
                    "circle r-10_status <2, -0>",
                    "annotation r-10_status",
                    "swap r-10_status",
                    "circle r-10_status <2, -0>",
                    "annotation r-10_status",
                    "swap r-10_status",
                ]);
        }
    }

    public class 攻撃意図をRoboVizへ描画する
    {
        [Fact]
        public void 意思決定器が攻撃意図を公開していれば自己位置の描画に線とラベルを加える()
        {
            const string beforeKickOff = "(time (now 0.02))(GS (unum 2) (team left) (t 0) (pm BeforeKickOff))(ACC (n torso) (a 0 0 9.81))";
            var plan = new BallActionPlan(BallActionKind.Pass, new Vector2(-1f, 0f), new Vector2(2f, 1f), KickKind.Pass, 9);
            var without = new RecordingDrawer();
            new AgentRuntime(new AgentOptions { Unum = 2 }, new StubBallActionDecisionMaker(null), TextWriter.Null, without).StepOnce(beforeKickOff);
            var with = new RecordingDrawer();
            new AgentRuntime(new AgentOptions { Unum = 2 }, new StubBallActionDecisionMaker(plan), TextWriter.Null, with).StepOnce(beforeKickOff);

            with.Calls.Count(c => c.StartsWith("line ", StringComparison.Ordinal)).ShouldBe(without.Calls.Count(c => c.StartsWith("line ", StringComparison.Ordinal)) + 1);
            with.Calls.ShouldContain("circle l_2_status <2, 1>");
            with.Calls.Count(c => c.StartsWith("annotation ", StringComparison.Ordinal)).ShouldBe(without.Calls.Count(c => c.StartsWith("annotation ", StringComparison.Ordinal)) + 1);
            with.Calls[^1].ShouldBe("swap l_2_status");
        }

        [Fact]
        public void 描画器を渡さなくても攻撃意図の描画で例外を投げない()
        {
            var plan = new BallActionPlan(BallActionKind.Dribble, Vector2.Zero, new Vector2(15f, 0f), null);
            var runtime = new AgentRuntime(new AgentOptions { Unum = 2 }, new StubBallActionDecisionMaker(plan), TextWriter.Null);

            Should.NotThrow(() => runtime.StepOnce("(time (now 0.02))(GS (unum 2) (team left) (t 0) (pm BeforeKickOff))"));
        }

        /// <summary>手振りを返し、固定の攻撃意図を公開するスタブ意思決定器。</summary>
        private sealed class StubBallActionDecisionMaker(BallActionPlan? plan) : IDecisionMaker, IBallActionDebugInfo
        {
            /// <inheritdoc />
            public BallActionPlan? CurrentBallAction => plan;

            /// <inheritdoc />
            public ISkill SelectSkill(WorldModel world, BodyModel body) => new WaveSkill();
        }
    }

    public class チーム通信とFatProxyのエフェクタを送信する
    {
        [Fact]
        public void サッカーモードでは自分の時分割枠だけエンコード済みのsayを付与する()
        {
            var options = new AgentOptions { TeamName = "FC-neko3cs", Unum = 1, Soccer = true, Draw = false };
            var runtime = new AgentRuntime(options, new WaveDecisionMaker(), TextWriter.Null);

            // unum=1 の枠は cycles % 22 == 0。t=0.44s (cycle=22) は送信枠、t=0.46s (cycle=23) は非送信枠。
            // まず BeforeKickOff で beam し自己位置を確定させる。
            var beamOut = runtime.StepOnce("(time (now 0.44))(GS (unum 1) (team left) (t 0) (pm BeforeKickOff))");
            var nonSlotOut = runtime.StepOnce("(time (now 0.46))(GS (t 0) (pm PlayOn))");

            beamOut.ShouldContain("(say T", Case.Sensitive);
            nonSlotOut.ShouldNotContain("(say ", Case.Sensitive);
        }

        [Fact]
        public void FatProxyモードでは関節速度の代わりにproxyのdashまたはkick指令を送る()
        {
            var options = new AgentOptions { TeamName = "FC-neko3cs", Unum = 2, Soccer = true, FatProxy = true, Draw = false };
            var walk = new WalkSkill(RobotType.Nao()) { TargetCommand = new WalkCommand(0.5, -0.25, 0.5) };
            var decision = new StubProxyDecisionMaker(walk);
            var runtime = new AgentRuntime(options, decision, TextWriter.Null);

            var dashOut = runtime.StepOnce("(time (now 1.00))(GS (unum 2) (team left) (t 0) (pm BeforeKickOff))");
            dashOut.ShouldContain("(proxy dash 50 -25 30)", Case.Sensitive);
            dashOut.ShouldNotContain("(he1 ", Case.Sensitive);
            dashOut.ShouldEndWith("(syn)", Case.Sensitive);

            decision.KickDirectionDeg = 15.0; // 自己位置 yaw=0 なので相対 15°
            var kickOut = runtime.StepOnce("(time (now 1.02))(GS (t 0) (pm PlayOn))");
            kickOut.ShouldContain("(proxy kick 10 15 20)", Case.Sensitive);
            kickOut.ShouldNotContain("(proxy dash", Case.Sensitive);
        }

        [Fact]
        public void FatProxyモードでは加速度が未安定や転倒相当でも直立として意思決定器へ渡す()
        {
            var options = new AgentOptions { TeamName = "FC-neko3cs", Unum = 2, Soccer = true, FatProxy = true, Draw = false };
            var decision = new FallStateRecordingDecisionMaker();
            var runtime = new AgentRuntime(options, decision, TextWriter.Null);

            // 加速度が無い（未安定）フレームでも、仰向け相当の加速度が規定サイクル続いても Upright のまま。
            runtime.StepOnce("(time (now 1.00))(GS (unum 2) (team left) (t 0) (pm BeforeKickOff))");
            for (var i = 0; i < 20; i++)
            {
                runtime.StepOnce(string.Create(CultureInfo.InvariantCulture,
                    $"(time (now {1.02 + i * 0.02:F2}))(GS (t 1) (pm PlayOn))(ACC (n torso) (a 0 9.8 0.3))"));
            }

            decision.Observed.ShouldNotBeEmpty();
            decision.Observed.ShouldAllBe(state => state == FallState.Upright);
        }

        [Theory]
        [InlineData(KickKind.Pass, "(proxy kick 6 15 20)")]
        [InlineData(KickKind.SideLeft, "(proxy kick 7.5 15 20)")]
        [InlineData(KickKind.PowerShot, "(proxy kick 10 15 20)")]
        public void FatProxyモードではキックの種類に応じた強さで蹴る(KickKind kind, string expected)
        {
            var options = new AgentOptions { TeamName = "FC-neko3cs", Unum = 2, Soccer = true, FatProxy = true, Draw = false };
            var decision = new StubProxyDecisionMaker(new WaveSkill()) { KickDirectionDeg = 15.0, KickKind = kind };
            var runtime = new AgentRuntime(options, decision, TextWriter.Null);

            runtime.StepOnce("(time (now 1.00))(GS (unum 2) (team left) (t 0) (pm BeforeKickOff))");
            runtime.StepOnce("(time (now 1.02))(GS (t 0) (pm PlayOn))").ShouldContain(expected, Case.Sensitive);
        }

        /// <summary>意思決定器へ渡された転倒状態を記録するスタブ。</summary>
        private sealed class FallStateRecordingDecisionMaker : IDecisionMaker
        {
            /// <summary>呼び出しごとに渡された <see cref="BodyModel.FallState"/> の履歴。</summary>
            public List<FallState> Observed { get; } = [];

            /// <inheritdoc />
            public ISkill SelectSkill(WorldModel world, BodyModel body)
            {
                Observed.Add(body.FallState);
                return new WaveSkill();
            }
        }

        /// <summary>FatProxy テスト用に歩行スキルとキック意図を返すスタブ意思決定器。</summary>
        private sealed class StubProxyDecisionMaker(ISkill skill) : IDecisionMaker, IKickIntent
        {
            /// <inheritdoc />
            public double? KickDirectionDeg { get; set; }

            /// <summary>公開するキックの種類（<c>null</c> なら <see cref="IKickIntent"/> の既定実装を使う）。</summary>
            public KickKind? KickKind { get; set; }

            /// <inheritdoc />
            KickKind? IKickIntent.CurrentKickKind => KickKind;

            /// <inheritdoc />
            public ISkill SelectSkill(WorldModel world, BodyModel body) => skill;
        }
    }

    /// <summary>呼び出された描画コマンドを文字列履歴として記録するテスト用ドロワー。</summary>
    private sealed class RecordingDrawer : IRoboVizDrawer
    {
        /// <summary>記録された描画呼び出しの履歴。</summary>
        public List<string> Calls { get; } = [];

        /// <inheritdoc />
        public void DrawPoint(string set, Vector3 position, float size, RgbColor color) => Calls.Add($"point {set}");

        /// <inheritdoc />
        public void DrawLine(string set, Vector3 from, Vector3 to, float thickness, RgbColor color) => Calls.Add($"line {set}");

        /// <inheritdoc />
        public void DrawCircle(string set, Vector2 center, float radius, float thickness, RgbColor color) =>
            Calls.Add($"circle {set} {center.ToString("0", CultureInfo.InvariantCulture)}");

        /// <inheritdoc />
        public void DrawAnnotation(string set, Vector3 position, string text, RgbColor color) => Calls.Add($"annotation {set}");

        /// <inheritdoc />
        public void DrawAgentAnnotation(TeamSide side, int unum, string? text, RgbColor color) => Calls.Add($"agent {side} {unum} {text}");

        /// <inheritdoc />
        public void SwapBuffers(string set) => Calls.Add($"swap {set}");

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }
}
