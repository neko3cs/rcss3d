using Rcss3d.Agent.Runtime;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Tests.Runtime;

/// <summary>コマンドライン引数: 接続先・チーム登録・beam 位置・描画・転倒テスト・歩行指令の設定。</summary>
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
            o.Walk.ShouldBeNull();
            o.Soccer.ShouldBeFalse();
            o.FatProxy.ShouldBeFalse();
        }

        [Fact]
        public void 歩行指令の前後と左右と旋回の速度比を読み取る()
        {
            var o = AgentOptions.Parse(["--walk", "0.5", "-0.25", "1"]);

            o.Walk.ShouldBe(new WalkCommand(0.5, -0.25, 1.0));
        }

        [Fact]
        public void サッカーモードの指定を読み取り首振りや歩行指令は変えない()
        {
            var o = AgentOptions.Parse(["--soccer"]);

            o.Soccer.ShouldBeTrue();
            o.HeadTrack.ShouldBeFalse(); // 首振りの自動有効化は Program.cs が行う
            o.Walk.ShouldBeNull();
        }

        [Fact]
        public void FatProxyモードの指定を読み取る()
        {
            var o = AgentOptions.Parse(["--fat-proxy"]);

            o.FatProxy.ShouldBeTrue();
        }
    }

    public class パラメータJSONのCLI引数
    {
        [Fact]
        public void 三種のパラメータファイルと書き出し対象を読み取る()
        {
            var o = AgentOptions.Parse(["--walk-params", "w.json", "--kick-params", "k.json", "--getup-params", "g.json", "--dump-default-params", "kick"]);

            o.WalkParamsPath.ShouldBe("w.json");
            o.KickParamsPath.ShouldBe("k.json");
            o.GetUpParamsPath.ShouldBe("g.json");
            o.DumpDefaultParams.ShouldBe("kick");
        }

        [Fact]
        public void 未指定なら全て既定動作のnullになる()
        {
            var o = AgentOptions.Parse([]);

            o.WalkParamsPath.ShouldBeNull();
            o.KickParamsPath.ShouldBeNull();
            o.GetUpParamsPath.ShouldBeNull();
            o.DumpDefaultParams.ShouldBeNull();
        }
    }

    public class 戦術パラメータのCLI引数
    {
        [Fact]
        public void tactics_paramsのパスを読み取る()
        {
            AgentOptions.Parse(["--tactics-params", "t.json"]).TacticsParamsPath.ShouldBe("t.json");
        }

        [Fact]
        public void tactics_paramsはfat_proxyと併用できる()
        {
            var o = AgentOptions.Parse(["--fat-proxy", "--soccer", "--tactics-params", "t.json"]);

            o.FatProxy.ShouldBeTrue();
            o.TacticsParamsPath.ShouldBe("t.json");
        }

        [Fact]
        public void 未指定ならnullになる()
        {
            AgentOptions.Parse([]).TacticsParamsPath.ShouldBeNull();
        }

        [Fact]
        public void 書き出し対象にtacticsを指定できる()
        {
            AgentOptions.Parse(["--dump-default-params", "tactics"]).DumpDefaultParams.ShouldBe("tactics");
        }

        [Theory]
        [InlineData("--tactics-params", "")]
        [InlineData("--tactics-params", "  ")]
        public void 空のパスはエラーになる(string option, string value)
        {
            Should.Throw<ArgumentException>(() => AgentOptions.Parse([option, value]));
        }
    }

    public class ONNX歩行方策のCLI引数
    {
        [Fact]
        public void walk_onnxのパスを歩行指令またはサッカーモードと併用して読み取る()
        {
            var withWalk = AgentOptions.Parse(["--walk-onnx", "policy.onnx", "--walk", "1", "0", "0"]);
            var withSoccer = AgentOptions.Parse(["--soccer", "--walk-onnx", "dir/policy.onnx"]); // 順序に依存しない

            withWalk.WalkOnnxPath.ShouldBe("policy.onnx");
            withWalk.Walk.ShouldBe(new WalkCommand(1, 0, 0));
            withSoccer.WalkOnnxPath.ShouldBe("dir/policy.onnx");
            withSoccer.Soccer.ShouldBeTrue();
        }

        [Fact]
        public void 未指定なら従来どおりnullでありIK歩行のオプション解釈は変わらない()
        {
            AgentOptions.Parse([]).WalkOnnxPath.ShouldBeNull();
            AgentOptions.Parse(["--walk", "1", "0", "0", "--walk-params", "w.json"]).WalkOnnxPath.ShouldBeNull();
            AgentOptions.Usage.ShouldContain("--walk-onnx <path>");
        }

        public static TheoryData<string[]> InvalidCombinations { get; } = new()
        {
            { ["--walk-onnx"] },
            { ["--walk-onnx", " ", "--soccer"] },
            { ["--walk-onnx", "policy.onnx"] },
            { ["--walk-onnx", "policy.onnx", "--head-track"] },
            { ["--walk-onnx", "policy.onnx", "--soccer", "--fat-proxy"] },
        };

        [Theory]
        [MemberData(nameof(InvalidCombinations))]
        public void 値の欠落や空のパスや歩行を使わないモードやFatProxyとの併用はArgumentExceptionで拒否する(string[] args) =>
            Should.Throw<ArgumentException>(() => AgentOptions.Parse(args)).ShouldBeOfType<ArgumentException>();
    }

    public class キック試験のCLI引数
    {
        [Theory]
        [InlineData("basic", KickKind.Basic)]
        [InlineData("power-shot", KickKind.PowerShot)]
        [InlineData("pass", KickKind.Pass)]
        public void kick_testの種類を解析する(string text, KickKind expected)
        {
            var o = AgentOptions.Parse(["--kick-test", text, "--kick-params", "k.json"]);

            o.KickTest.ShouldBe(expected);
            o.KickParamsPath.ShouldBe("k.json");
        }

        [Fact]
        public void 未指定ならnullでUsageに載っている()
        {
            AgentOptions.Parse([]).KickTest.ShouldBeNull();
            AgentOptions.Usage.ShouldContain("--kick-test <basic|power-shot|pass>");
        }

        public static TheoryData<string[]> InvalidKickTests { get; } = new()
        {
            { ["--kick-test"] },
            { ["--kick-test", "side-left"] },
            { ["--kick-test", "Basic"] },
            { ["--kick-test", "basic", "--soccer"] },
            { ["--fat-proxy", "--kick-test", "basic"] },
            { ["--kick-test", "pass", "--walk", "1", "0", "0"] },
            { ["--kick-test", "basic", "--fall-test", "front"] },
        };

        [Theory]
        [MemberData(nameof(InvalidKickTests))]
        public void 値の欠落や未知の種類や他の行動モードとの併用はArgumentExceptionで拒否する(string[] args) =>
            Should.Throw<ArgumentException>(() => AgentOptions.Parse(args)).ShouldBeOfType<ArgumentException>();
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
            { ["--walk", "1.5", "0", "0"] },
            { ["--walk", "0", "nan", "0"] },
            { ["--walk", "0", "0"] },
            { ["--port"] },
            { ["--walk-params"] },
            { ["--kick-params", " "] },
            { ["--dump-default-params", "arm"] },
            { ["--unknown"] },
        };

        [Theory]
        [MemberData(nameof(InvalidArguments))]
        public void 範囲外の値や自陣外のbeamや非有限の歩行指令や未知のオプションや値の欠落はArgumentExceptionで拒否する(string[] args) =>
            Should.Throw<ArgumentException>(() => AgentOptions.Parse(args)).ShouldBeOfType<ArgumentException>();
    }
}
