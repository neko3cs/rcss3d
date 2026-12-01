using System.Numerics;
using System.Text;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Drawing;

namespace Rcss3d.Agent.Tests.Drawing;

/// <summary>RoboViz 描画パケット（F-15）: バイナリ UDP プロトコルへのエンコード。</summary>
public static class RoboVizPacketsTests
{
    /// <summary>パケット検証で使用する代表色（赤）。</summary>
    private static readonly RgbColor Red = RgbColor.Red;

    /// <summary>文字列（ASCII）・バイト列・1 バイト整数を連結して期待パケットを作る。</summary>
    internal static byte[] Bytes(params object[] parts)
    {
        var result = new List<byte>();
        foreach (var part in parts)
        {
            switch (part)
            {
                case string s:
                    result.AddRange(Encoding.ASCII.GetBytes(s));
                    break;
                case byte[] b:
                    result.AddRange(b);
                    break;
                case int i:
                    result.Add((byte)i);
                    break;
                default:
                    throw new ArgumentException(part.GetType().Name);
            }
        }
        return [.. result];
    }

    public class 数値を固定幅ASCII文字列に整形する
    {
        [Theory]
        [InlineData(1.5f, "1.5000")]
        [InlineData(-1.5f, "-1.500")]
        [InlineData(0f, "0.0000")]
        [InlineData(12.3456789f, "12.345")]
        [InlineData(-14.99f, "-14.99")]
        public void C言語のsprintfの6f書式を6文字に切り詰めた形にする(float value, string expected) =>
            RoboVizPackets.FormatFloat(value).ShouldBe(expected);
    }

    public class 図形とバッファ切替のパケットを生成する
    {
        [Fact]
        public void バッファ切り替えは0が2バイトと描画セット名にする() =>
            RoboVizPackets.BufferSwap("l_2_status").ShouldBe(Bytes(0, 0, "l_2_status", 0));

        [Fact]
        public void 点は位置と大きさと色と描画セット名にする() =>
            RoboVizPackets.Point("s", new Vector3(1f, -2f, 0.5f), 3f, Red)
                .ShouldBe(Bytes(1, 2, "1.0000", "-2.000", "0.5000", "3.0000", 0xFF, 0, 0, "s", 0));

        [Fact]
        public void 線は両端と太さと色と描画セット名にする() =>
            RoboVizPackets.Line("s", Vector3.Zero, new Vector3(1f, 2f, 3f), 2f, RgbColor.Green)
                .ShouldBe(Bytes(1, 1, "0.0000", "0.0000", "0.0000", "1.0000", "2.0000", "3.0000", "2.0000", 0, 0xFF, 0, "s", 0));

        [Fact]
        public void 円は中心と半径と太さと色と描画セット名にする() =>
            RoboVizPackets.Circle("s", new Vector2(-2f, 0f), 0.3f, 2f, RgbColor.Blue)
                .ShouldBe(Bytes(1, 0, "-2.000", "0.0000", "0.3000", "2.0000", 0, 0, 0xFF, "s", 0));

        [Fact]
        public void 注釈は位置と色と文字列と描画セット名にする() =>
            RoboVizPackets.Annotation("s", new Vector3(1f, 2f, 0.6f), "Hi", Red)
                .ShouldBe(Bytes(2, 0, "1.0000", "2.0000", "0.6000", 0xFF, 0, 0, "Hi", 0, "s", 0));
    }

    public class 選手の頭上注釈パケットを生成する
    {
        [Fact]
        public void 左チームは背番号から1を引いた値を選手バイトにする() =>
            RoboVizPackets.AgentAnnotation(TeamSide.Left, 5, "Wave", Red).ShouldBe(Bytes(2, 1, 4, 0xFF, 0, 0, "Wave", 0));

        [Fact]
        public void 右チームは背番号に127を足した値を選手バイトにする() =>
            RoboVizPackets.AgentAnnotation(TeamSide.Right, 10, "x", Red).ShouldBe(Bytes(2, 1, 137, 0xFF, 0, 0, "x", 0));

        [Fact]
        public void 文字列がnullなら注釈を消すパケットにする() =>
            RoboVizPackets.AgentAnnotation(TeamSide.Left, 1, null, Red).ShouldBe(Bytes(2, 2, 0));

        [Fact]
        public void サイドが不明ならArgumentExceptionで拒否する() =>
            Should.Throw<ArgumentException>(() => RoboVizPackets.AgentAnnotation(TeamSide.Unknown, 1, "x", Red)).ShouldBeOfType<ArgumentException>();
    }
}
