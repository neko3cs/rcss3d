using Rcss3d.Agent.Communication;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Communication;

/// <summary>視覚パーサ（F-06）: <c>See</c> ノードをボール・ランドマーク・ライン・他選手へ構造化する（仕様 §1.3.2）。</summary>
public static class VisionParserTests
{
    /// <summary>主要な視覚オブジェクトをすべて含む <c>See</c> フレーム。</summary>
    private const string FullSeeFrame =
        "(time (now 1.00))(See (G1L (pol 14.2 10.5 1.2)) (G2L (pol 14.1 2.3 1.3)) (F1R (pol 18.0 -30.0 -2.0))"
        + " (B (pol 3.1 -10.2 -5.0))"
        + " (P (team Opp) (id 7) (head (pol 5.0 20.0 3.0)) (rlowerarm (pol 5.1 21.0 0.5)) (lfoot (pol 5.2 19.0 -4.0)))"
        + " (L (pol 8.0 -40.0 -10.0) (pol 12.0 35.0 -8.0)))";

    public class Seeノードを構造化する
    {
        [Fact]
        public void ボールを距離と水平角と垂直角の極座標で読み取る()
        {
            var vision = Parse(FullSeeFrame).VisionObjects.ShouldNotBeNull();

            vision.Ball.ShouldBe(new PolarCoord(3.1, -10.2, -5.0));
        }

        [Fact]
        public void フラッグとゴールポストをサーバー絶対座標の名前のまま読み取る()
        {
            var vision = Parse(FullSeeFrame).VisionObjects.ShouldNotBeNull();

            vision.Landmarks.Select(l => l.Name).ShouldBe(["G1L", "G2L", "F1R"]);
            vision.Landmarks[2].Position.ShouldBe(new PolarCoord(18.0, -30.0, -2.0));
        }

        [Fact]
        public void ラインを始点と終点の2つの極座標として読み取る()
        {
            var line = Parse(FullSeeFrame).VisionObjects.ShouldNotBeNull().Lines.ShouldHaveSingleItem();

            line.Start.ShouldBe(new PolarCoord(8.0, -40.0, -10.0));
            line.End.ShouldBe(new PolarCoord(12.0, 35.0, -8.0));
        }

        [Fact]
        public void 他選手のチーム名と背番号と見えている部位だけを読み取る()
        {
            var player = Parse(FullSeeFrame).VisionObjects.ShouldNotBeNull().Players.ShouldHaveSingleItem();

            player.Team.ShouldBe("Opp");
            player.Id.ShouldBe(7);
            player.BodyParts.Keys.ShouldBe(["head", "rlowerarm", "lfoot"], ignoreOrder: true);
            player.BodyParts["head"].ShouldBe(new PolarCoord(5.0, 20.0, 3.0));
        }

        [Fact]
        public void 視覚を含まないフレームでは構造化した視覚もnullにする() =>
            Parse("(time (now 1.02))").VisionObjects.ShouldBeNull();
    }

    public class 不正な観測を安全に捨てる
    {
        [Fact]
        public void nanや無限大を含むボールとランドマークとラインと選手の部位は観測として捨てる()
        {
            var vision = Parse(
                "(See (B (pol nan 1 2)) (F1L (pol 3 inf 0)) (G1R (pol 10 5 1))"
                + " (L (pol nan 1 2) (pol 3 4 5)) (P (team T) (id 2) (head (pol 1 nan 0)) (lfoot (pol 2 0 -5))))")
                .VisionObjects.ShouldNotBeNull();

            vision.Ball.ShouldBeNull();
            vision.Landmarks.ShouldHaveSingleItem().Name.ShouldBe("G1R");
            vision.Lines.ShouldBeEmpty();
            vision.Players.ShouldHaveSingleItem().BodyParts.Keys.ShouldBe(["lfoot"]);
        }

        [Fact]
        public void 未知のタグや座標の欠けた観測は読み飛ばして残りを読み取る()
        {
            var vision = Parse("(See (Unknown (pol 1 2 3)) (F2L (pol 1 2)) (mypos 1 2 3) (B (pol 1 2 3)))")
                .VisionObjects.ShouldNotBeNull();

            vision.Landmarks.ShouldBeEmpty();
            vision.Ball.ShouldBe(new PolarCoord(1, 2, 3));
        }
    }

    public class 極座標を直交座標へ変換する
    {
        [Fact]
        public void 水平角が左向き正で垂直角が上向き正のカメラ座標に変換する()
        {
            var p = new PolarCoord(2.0, 90.0, 30.0).ToCartesian();

            p.X.ShouldBe(0f, 1e-6f);
            p.Y.ShouldBe((float)(2.0 * Math.Cos(Math.PI / 6)), 1e-6f);
            p.Z.ShouldBe(1f, 1e-6f);
        }

        [Fact]
        public void 直交座標から極座標へ戻すと元の極座標と一致する()
        {
            var original = new PolarCoord(7.5, -123.0, -12.5);

            var back = PolarCoord.FromCartesian(original.ToCartesian());

            back.Distance.ShouldBe(7.5, 1e-5);
            back.HorizontalDeg.ShouldBe(-123.0, 1e-4);
            back.VerticalDeg.ShouldBe(-12.5, 1e-4);
        }
    }
}
