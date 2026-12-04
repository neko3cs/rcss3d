using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Tests.Communication;

/// <summary>エフェクタ S 式の組み立て（F-01）: 1 サイクル分の送信メッセージと初期化ハンドシェイク。</summary>
public static class EffectorBuilderTests
{
    public class 関節速度とbeamコマンドを組み立てる
    {
        [Fact]
        public void 左右対称の補正対象関節だけ速度の符号を反転し末尾にsynを付ける()
        {
            var type = RobotType.Nao();
            var message = new EffectorBuilder()
                .AddBeam(-2, 0, 0)
                .AddJointVelocity(type.FindJoint("laj4")!, 1.5)
                .AddJointVelocity(type.FindJoint("raj4")!, 1.5)
                .Build();

            message.ShouldBe("(beam -2 0 0)(lae4 -1.5)(rae4 1.5)(syn)");
        }

        [Fact]
        public void nanや無限大の座標と速度は0に置き換えて送る()
        {
            var type = RobotType.Nao();
            var message = new EffectorBuilder()
                .AddBeam(double.NaN, double.PositiveInfinity, double.NegativeInfinity)
                .AddJointVelocity(type.FindJoint("hj1")!, double.NaN)
                .AddJointVelocity(type.FindJoint("hj2")!, double.PositiveInfinity)
                .Build();

            message.ShouldBe("(beam 0 0 0)(he1 0)(he2 0)(syn)");
        }
    }

    public class 制約を検証して発話sayコマンドを組み立てる
    {
        [Fact]
        public void 使用可能な文字だけのメッセージはsayとして送る() =>
            new EffectorBuilder().AddSay("hello").Build().ShouldBe("(say hello)(syn)");

        [Theory]
        [InlineData("")]
        [InlineData(")(beam 0 0 0")]
        [InlineData("a b")]
        public void 空文字や括弧や空白を含むメッセージはArgumentExceptionで拒否する(string message) =>
            Should.Throw<ArgumentException>(() => new EffectorBuilder().AddSay(message)).ShouldBeOfType<ArgumentException>();

        [Fact]
        public void 二十文字ちょうどは送れて二十一文字以上はArgumentExceptionで拒否する()
        {
            new EffectorBuilder().AddSay(new string('a', 20)).Build().ShouldBe($"(say {new string('a', 20)})(syn)");
            Should.Throw<ArgumentException>(() => new EffectorBuilder().AddSay(new string('a', 21))).ShouldBeOfType<ArgumentException>();
        }

        [Theory]
        [InlineData("it's")]
        [InlineData("say\"hi\"")]
        [InlineData("tail\\")]
        [InlineData("a\\\\b")]
        [InlineData(";head")]
        public void メッセージが途中で切れる既知の不具合を起こす文字の並びはArgumentExceptionで拒否する(string message) =>
            Should.Throw<ArgumentException>(() => new EffectorBuilder().AddSay(message)).ShouldBeOfType<ArgumentException>();

        [Theory]
        [InlineData("a\\b")]
        [InlineData("a;b")]
        public void 末尾でも連続でもないバックスラッシュと先頭以外のセミコロンは送れる(string message) =>
            new EffectorBuilder().AddSay(message).Build().ShouldBe($"(say {message})(syn)");
    }

    public class FatProxy用の高レベル指令を組み立てる
    {
        [Fact]
        public void 移動指令は前後と左右と旋回をproxy_dashとして送り末尾にsynを付ける() =>
            new EffectorBuilder().AddProxyDash(100, -20.5, 12.25).Build().ShouldBe("(proxy dash 100 -20.5 12.25)(syn)");

        [Fact]
        public void 移動指令は上限でクランプし非有限値を0にし負のゼロを出さない() =>
            new EffectorBuilder().AddProxyDash(250, double.NaN, -999).AddProxyDash(-0.001, 0, 0).Build()
                .ShouldBe("(proxy dash 100 0 -60)(proxy dash 0 0 0)(syn)");

        [Fact]
        public void キック指令は強さと胴体基準の方向と仰角をproxy_kickとして送る() =>
            new EffectorBuilder().AddProxyKick(10, -30, 20).Build().ShouldBe("(proxy kick 10 -30 20)(syn)");

        [Fact]
        public void キック指令は強さと仰角をクランプし方向をマイナス180から180へ正規化する() =>
            new EffectorBuilder().AddProxyKick(15, 270, 90).AddProxyKick(double.NaN, double.NaN, -5).Build()
                .ShouldBe("(proxy kick 10 -90 70)(proxy kick 0 0 0)(syn)");

        [Fact]
        public void beamとsayをproxy指令と同じメッセージに並べられる() =>
            new EffectorBuilder().AddBeam(-1, 2, 0).AddProxyDash(0, 0, 0).AddSay("T0").Build()
                .ShouldBe("(beam -1 2 0)(proxy dash 0 0 0)(say T0)(syn)");
    }

    public class 初期化ハンドシェイクのコマンドを生成する
    {
        [Fact]
        public void タイプ未指定なら標準モデルのsceneを作る() =>
            EffectorBuilder.Scene(null).ShouldBe("(scene rsg/agent/nao/nao.rsg)(syn)");

        [Fact]
        public void タイプを指定すると異種ロボット用のsceneにタイプ番号を付ける() =>
            EffectorBuilder.Scene(3).ShouldBe("(scene rsg/agent/nao/nao_hetero.rsg 3)(syn)");

        [Fact]
        public void 背番号とチーム名からinitを作る() =>
            EffectorBuilder.Init(2, "WaveDemo").ShouldBe("(init (unum 2)(teamname WaveDemo))(syn)");
    }
}
