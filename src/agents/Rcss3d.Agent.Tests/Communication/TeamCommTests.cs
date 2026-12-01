using System.Globalization;
using System.Numerics;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Model;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Communication;

/// <summary>チーム内通信（F-14、仕様 §1.7）: 発話のエンコード／デコードと時分割の送信枠。</summary>
public static class TeamCommTests
{
    /// <summary>量子化 1 段の半分（x の範囲 32 m を 4095 段）に余裕を持たせた座標の許容誤差（m）。</summary>
    private const float Tolerance = 0.005f;

    public class 自位置と転倒とボールを安全な文字だけでエンコードする
    {
        [Fact]
        public void エンコード結果は二十文字以内で空白や括弧や引用符やバックスラッシュやセミコロンを含まない()
        {
            var messages = new[]
            {
                new TeamMessage(1, new Vector2(-15f, -10f), false, null),
                new TeamMessage(11, new Vector2(15f, 10f), true, new Vector2(15f, 10f)),
                new TeamMessage(6, new Vector2(0f, 0f), false, new Vector2(-3.21f, 4.56f)),
            };

            foreach (var message in messages)
            {
                var text = TeamComm.Encode(message);

                text.Length.ShouldBe(TeamComm.MessageLength);
                text.Length.ShouldBeLessThanOrEqualTo(20);
                text.ShouldAllBe(c => c >= '!' && c <= '~');
                text.IndexOfAny(['(', ')', '\'', '"', '\\', ';', ' ']).ShouldBe(-1);
                Should.NotThrow(() => new EffectorBuilder().AddSay(text));
            }
        }

        [Fact]
        public void 使用文字集合は六十四種類の重複しない安全な文字である()
        {
            TeamComm.Alphabet.Length.ShouldBe(64);
            TeamComm.Alphabet.Distinct().Count().ShouldBe(64);
            TeamComm.Alphabet.ShouldAllBe(c => char.IsAsciiLetterOrDigit(c) || c == '+' || c == '/');
        }

        [Theory]
        [InlineData(0)]
        [InlineData(12)]
        public void 背番号が範囲外ならArgumentOutOfRangeExceptionで拒否する(int unum) =>
            Should.Throw<ArgumentOutOfRangeException>(() => TeamComm.Encode(new TeamMessage(unum, Vector2.Zero, false, null)));

        [Fact]
        public void 非有限の座標はArgumentExceptionで拒否する()
        {
            Should.Throw<ArgumentException>(() => TeamComm.Encode(new TeamMessage(2, new Vector2(float.NaN, 0f), false, null)));
            Should.Throw<ArgumentException>(() => TeamComm.Encode(new TeamMessage(2, Vector2.Zero, false, new Vector2(0f, float.PositiveInfinity))));
        }
    }

    public class エンコードした発話を元の情報へデコードする
    {
        [Theory]
        [InlineData(1, -14.0, 0.0, false, true, 0.5, -0.5)]
        [InlineData(7, 3.33, -7.77, true, false, 0.0, 0.0)]
        [InlineData(11, 15.0, 10.0, false, true, -15.0, -10.0)]
        public void 量子化誤差の範囲で背番号と位置と転倒とボールを復元する(int unum, double x, double y, bool fallen, bool hasBall, double bx, double by)
        {
            Vector2? ball = hasBall ? new Vector2((float)bx, (float)by) : null;
            var original = new TeamMessage(unum, new Vector2((float)x, (float)y), fallen, ball);

            var decoded = TeamComm.Decode(TeamComm.Encode(original)).ShouldNotBeNull();

            decoded.Unum.ShouldBe(unum);
            decoded.IsFallen.ShouldBe(fallen);
            decoded.Position.X.ShouldBe((float)x, Tolerance);
            decoded.Position.Y.ShouldBe((float)y, Tolerance);
            if (hasBall)
            {
                var b = decoded.Ball.ShouldNotBeNull();
                b.X.ShouldBe((float)bx, Tolerance);
                b.Y.ShouldBe((float)by, Tolerance);
            }
            else
            {
                decoded.Ball.ShouldBeNull();
            }
        }

        [Fact]
        public void 符号化範囲の外の座標は範囲の端にクランプする()
        {
            var decoded = TeamComm.Decode(TeamComm.Encode(new TeamMessage(3, new Vector2(100f, -100f), false, null))).ShouldNotBeNull();

            decoded.Position.X.ShouldBe((float)TeamComm.MaxX, Tolerance);
            decoded.Position.Y.ShouldBe((float)TeamComm.MinY, Tolerance);
        }

        [Fact]
        public void nullはデコードせずnullを返す() =>
            TeamComm.Decode(null).ShouldBeNull();

        [Theory]
        [InlineData("")]
        [InlineData("hello")]
        [InlineData("T000000000")]
        [InlineData("T0000000000Z")]
        [InlineData("X0000000000")]
        public void 長さやヘッダが違う発話はデコードせずnullを返す(string text) =>
            TeamComm.Decode(text).ShouldBeNull();

        [Fact]
        public void 一文字でも化けてチェックサムが合わない発話や使用文字以外を含む発話はnullを返す()
        {
            var text = TeamComm.Encode(new TeamMessage(5, new Vector2(1f, 2f), false, new Vector2(3f, 4f)));
            var chars = text.ToCharArray();
            chars[3] = chars[3] == 'A' ? 'B' : 'A';

            TeamComm.Decode(new string(chars)).ShouldBeNull();
            TeamComm.Decode(text[..^1] + "-").ShouldBeNull();
        }

        [Fact]
        public void チェックサムが合っていても背番号が範囲外ならnullを返す()
        {
            // データ全体が 0 なら背番号 0 になり、チェックサムも 0（'0'）。
            TeamComm.Decode("T0000000000").ShouldBeNull();
        }
    }

    public class サーバー時刻に基づく時分割で発話枠を決める
    {
        [Theory]
        [InlineData(0.00, 1, true)]
        [InlineData(0.02, 1, false)]
        [InlineData(0.04, 2, true)]
        [InlineData(0.40, 11, true)]
        [InlineData(0.44, 1, true)]
        [InlineData(0.46, 2, false)]
        [InlineData(0.48, 2, true)]
        public void サイクル数を二十二で割った余りが背番号から決まる枠と一致するときだけ発話できる(double serverTime, int unum, bool expected) =>
            TeamComm.IsSendSlot(serverTime, unum).ShouldBe(expected);

        [Fact]
        public void 二十二サイクルの周期の中で各背番号の枠はちょうど一度ずつ現れ重ならない()
        {
            for (var cycle = 0; cycle < 22; cycle++)
            {
                var time = 100.0 + (cycle * 0.02);
                var speakers = Enumerable.Range(1, 11).Count(u => TeamComm.IsSendSlot(time, u));
                speakers.ShouldBe(cycle % 2 == 0 ? 1 : 0);
            }
        }

        [Fact]
        public void 浮動小数の誤差でサイクル数が一つ減らないよう補正して切り捨てる() =>
            TeamComm.Cycles(0.06 - 1e-12).ShouldBe(3);

        [Theory]
        [InlineData(0)]
        [InlineData(12)]
        public void 範囲外の背番号は発話枠を持たない(int unum) =>
            TeamComm.IsSendSlot(0.0, unum).ShouldBeFalse();
    }

    public class 世界状態から自分の発話内容を作る
    {
        [Fact]
        public void 自己位置が未推定なら発話内容を作らない() =>
            TeamComm.CreateMessage(World(1.0), UprightBody(), 2).ShouldBeNull();

        [Fact]
        public void 自己位置と転倒状態と新しいボール位置を載せる()
        {
            var body = BodyWithHead(0, 0);
            var world = new WorldModel();
            world.Update(Parse("(time (now 1))(GS (team left) (t 0) (pm PlayOn))"), body);
            world.ResetPose(-3.0, 2.0, 0.0, 0.4);
            world.Update(Parse(string.Create(CultureInfo.InvariantCulture, $"(time (now 1)){SeeFrame([], new PolarCoord(2.0, 0.0, 0.0))}")), body);

            var message = TeamComm.CreateMessage(world, FallenBackBody(), 4).ShouldNotBeNull();

            message.Unum.ShouldBe(4);
            message.Position.ShouldBe(new Vector2(-3f, 2f));
            message.IsFallen.ShouldBeTrue();
            var ball = message.Ball.ShouldNotBeNull();
            ball.X.ShouldBe(-1f, 1e-4f);
            ball.Y.ShouldBe(2f, 1e-4f);
        }

        [Fact]
        public void ボールが古ければボールを載せない()
        {
            var body = BodyWithHead(0, 0);
            var world = new WorldModel();
            world.Update(Parse("(time (now 1))(GS (team left) (t 0) (pm PlayOn))"), body);
            world.ResetPose(-3.0, 2.0, 0.0, 0.4);
            world.Update(Parse("(time (now 1))(See (B (pol 2 0 0)))"), body);
            world.Update(Parse("(time (now 2))"), body);

            TeamComm.CreateMessage(world, UprightBody(), 4).ShouldNotBeNull().Ball.ShouldBeNull();
        }
    }
}
