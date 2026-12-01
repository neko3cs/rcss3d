using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Tests.Communication;

/// <summary>S 式パーサ（F-02）: 受信フレームを <see cref="Perception"/> に変換する。</summary>
public static class SExpParserTests
{
    /// <summary>全主要パーセプタ（time / GS / GYR / ACC / HJ / See / FRP / hear / 未知タグ）を含む検証用フレーム。</summary>
    private const string Frame =
        "(time (now 12.34))(GS (unum 2) (team left) (t 0.00) (pm BeforeKickOff))"
        + "(GYR (n torso) (rt 0.01 -0.02 0.03))(ACC (n torso) (a 0.00 0.10 9.81))"
        + "(HJ (n hj1) (ax -1.5))(HJ (n raj2) (ax -45.00))(HJ (n laj1) (ax nan))"
        + "(See (B (pol 3.1 -10.2 -5.0)) (L (pol nan 1 2) (pol 3 4 5)))"
        + "(FRP (n lf) (c 0.01 0.02 -0.02) (f 0.1 0.2 22.5))"
        + "(hear WaveDemo 12.30 self hello)(hear WaveDemo 12.32 -30.5 hi)(Unknown (x 1))";

    public class 時刻とゲーム状態を読み取る
    {
        [Fact]
        public void サーバー時刻とプレイモードとサイドと背番号を読み取り届いていない得点はnullにする()
        {
            var p = new SExpParser().Parse(Frame);

            p.ServerTime.ShouldBe(12.34);
            var gameState = p.GameState.ShouldNotBeNull();
            gameState.PlayMode.ShouldBe("BeforeKickOff");
            gameState.Side.ShouldBe(TeamSide.Left);
            gameState.Unum.ShouldBe(2);
            gameState.ScoreLeft.ShouldBeNull();
        }

        [Fact]
        public void teamにleftでもrightでもない値が届いたらサイドを未受信として扱う()
        {
            var p = new SExpParser().Parse("(GS (team center) (t 0) (pm PlayOn))");

            p.GameState.ShouldNotBeNull().Side.ShouldBeNull();
        }
    }

    public class 対称補正を適用して関節角を読み取る
    {
        [Fact]
        public void 左右対称の補正対象関節は符号を反転しnanの関節は捨てる()
        {
            var p = new SExpParser().Parse(Frame);

            p.JointAngles.Count.ShouldBe(2);
            p.JointAngles["hj1"].ShouldBe(-1.5);
            p.JointAngles["raj2"].ShouldBe(45.0);
            p.JointAngles.ContainsKey("laj1").ShouldBeFalse();
        }
    }

    public class 慣性センサーと足裏圧力と視覚と聴覚を読み取る
    {
        [Fact]
        public void 加速度とジャイロと足裏の力と視覚の有無と発話の方向と本文を読み取る()
        {
            var p = new SExpParser().Parse(Frame);

            p.Accel!.Value.Z.ShouldBe(9.81f, 1e-5f);
            p.Gyro!.Value.Y.ShouldBe(-0.02f, 1e-5f);
            p.FootForces.Count.ShouldBe(1);
            p.FootForces[0].Force.Z.ShouldBe(22.5f, 1e-5f);
            p.HasVision.ShouldBeTrue();
            p.HeardMessages.Count.ShouldBe(2);
            p.HeardMessages[0].Direction.ShouldBeNull();
            p.HeardMessages[1].Direction.ShouldBe(-30.5);
            p.HeardMessages[1].Message.ShouldBe("hi");
        }

        [Fact]
        public void 方向が数値でもselfでもない発話は捨てる()
        {
            var p = new SExpParser().Parse("(hear FC-neko3cs 12.30 bogus hi)(hear FC-neko3cs 12.32 self ok)");

            p.HeardMessages.Count.ShouldBe(1);
            p.HeardMessages[0].Direction.ShouldBeNull();
            p.HeardMessages[0].Message.ShouldBe("ok");
        }

        [Fact]
        public void チーム内通信でエンコードした発話は記号を含んでも1つのメッセージとしてそのまま読み取る()
        {
            var encoded = TeamComm.Encode(new TeamMessage(11, new System.Numerics.Vector2(15.9f, -10.9f), true, new System.Numerics.Vector2(-15.9f, 10.9f)));

            var p = new SExpParser().Parse($"(hear FC-neko3cs 12.30 -45 {encoded})");

            var heard = p.HeardMessages.ShouldHaveSingleItem();
            heard.Team.ShouldBe("FC-neko3cs");
            heard.Direction.ShouldBe(-45.0);
            heard.Message.ShouldBe(encoded);
        }
    }

    public class 壊れた入力や非有限値を安全に処理する
    {
        [Fact]
        public void 途中で切れたフレームや余分な閉じ括弧があっても読める部分だけを読み取る()
        {
            var p = new SExpParser().Parse(")(time (now 1.0))(HJ (n hj1) (ax 2");

            p.ServerTime.ShouldBe(1.0);
            p.JointAngles.ShouldBeEmpty();
        }

        [Fact]
        public void nanや無限大の値はどのセンサーでも観測として捨てる()
        {
            const string frame =
                "(time (now nan))(GS (t Infinity) (pm PlayOn) (unum nan))"
                + "(GYR (n torso) (rt 0 Infinity 0))(ACC (n torso) (a nan 0 9.81))"
                + "(HJ (n hj1) (ax Infinity))(HJ (n hj2) (ax -Infinity))";

            var p = new SExpParser().Parse(frame);

            p.ServerTime.ShouldBeNull();
            var gameState = p.GameState.ShouldNotBeNull();
            gameState.GameTime.ShouldBeNull();
            gameState.Unum.ShouldBeNull();
            gameState.PlayMode.ShouldBe("PlayOn");
            p.Gyro.ShouldBeNull();
            p.Accel.ShouldBeNull();
            p.JointAngles.ShouldBeEmpty();
        }
    }
}
