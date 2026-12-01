using Rcss3d.Agent.Runtime;

namespace Rcss3d.Agent.Tests.Runtime;

/// <summary>コマンドライン引数: 接続先・チーム登録・beam 位置・描画・転倒テストの設定。</summary>
public static class AgentOptionsTests
{
    public class 有効なCLI引数をオプションへ解釈する
    {
        [Fact]
        public void 接続先とチーム名と背番号とタイプとbeam位置を読み取る()
        {
            var o = AgentOptions.Parse(["--host", "10.0.0.1", "--port", "3101", "--team", "Neko", "--unum", "7", "--type", "4", "--beam", "-5", "1.5", "90"]);

            o.ShouldBe(new AgentOptions
            {
                Host = "10.0.0.1", Port = 3101, TeamName = "Neko", Unum = 7, RobotType = 4, BeamX = -5, BeamY = 1.5, BeamRotation = 90,
            });
        }

        [Fact]
        public void 描画の無効化と描画先と転倒テストの方向を読み取る()
        {
            var o = AgentOptions.Parse(["--no-draw", "--draw-host", "10.0.0.2", "--draw-port", "40000", "--fall-test", "back"]);

            o.Draw.ShouldBeFalse();
            o.DrawHost.ShouldBe("10.0.0.2");
            o.DrawPort.ShouldBe(40000);
            o.FallTest.ShouldBe("back");
        }

        [Fact]
        public void 引数が無ければ既定のサーバーポートと標準モデルと自陣のbeam位置と描画有効を使う()
        {
            var o = AgentOptions.Parse([]);

            o.Port.ShouldBe(3100);
            o.RobotType.ShouldBeNull();
            o.BeamX.ShouldBe(-2.0);
            o.Draw.ShouldBeTrue();
            o.DrawPort.ShouldBe(32769);
        }
    }

    public class 不正なCLI引数を拒否する
    {
        public static TheoryData<string[]> InvalidArguments { get; } = new()
        {
            { ["--unum", "12"] },
            { ["--team", "a b"] },
            { ["--beam", "1", "0", "0"] },
            { ["--beam", "nan", "0", "0"] },
            { ["--fall-test", "diagonal"] },
            { ["--type", "5"] },
            { ["--port"] },
            { ["--unknown"] },
        };

        [Theory]
        [MemberData(nameof(InvalidArguments))]
        public void 範囲外の値や自陣外のbeamや未知のオプションや値の欠落はArgumentExceptionで拒否する(string[] args) =>
            Should.Throw<ArgumentException>(() => AgentOptions.Parse(args)).ShouldBeOfType<ArgumentException>();
    }
}
