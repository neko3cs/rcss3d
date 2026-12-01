using System.Globalization;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Skill;

/// <summary>能動視覚（F-10）: ボールが見えていれば視野中央に追従し、見失えば左右にスイープして探す。</summary>
public static class HeadSkillTests
{
    /// <summary>首の角度 <paramref name="hj1"/>/<paramref name="hj2"/> でボールを観測した直後の世界モデルと身体モデル。</summary>
    private static (WorldModel World, BodyModel Body) SeeBall(double hj1, double hj2, string pol, double time = 1.0)
    {
        var body = BodyWithHead(hj1, hj2);
        var world = new WorldModel();
        world.Update(Parse(string.Create(CultureInfo.InvariantCulture, $"(time (now {time}))(See (B (pol {pol})))")), body);
        return (world, body);
    }

    public class 見えているボールを視野中央に追従する
    {
        [Fact]
        public void 首が正面のとき左30度下20度に見えたボールへ首のヨーとピッチを向ける()
        {
            var (world, body) = SeeBall(0, 0, "2 30 -20");

            var targets = new HeadSkill().Execute(world, body);

            // カメラは首ピッチ軸の 5 mm 上にあるため、ピッチ軸から見た俯角はわずかに浅くなる。
            var horizontal = 2.0 * Math.Cos(double.DegreesToRadians(20.0));
            var height = (2.0 * Math.Sin(double.DegreesToRadians(-20.0))) + 0.005;
            targets.Count.ShouldBe(2);
            targets["hj1"].ShouldBe(30.0, 1e-3);
            targets["hj2"].ShouldBe(double.RadiansToDegrees(Math.Atan2(height, horizontal)), 1e-3);
        }

        [Fact]
        public void 首を回した状態で見えたボールも胴体基準の方向へ向け直す()
        {
            var (world, body) = SeeBall(20, 0, "3 10 -15");

            new HeadSkill().Execute(world, body)["hj1"].ShouldBe(30.0, 1e-3);
        }

        [Fact]
        public void 足元のごく近いボールはヨーを正面に固定して見下ろす()
        {
            var (world, body) = SeeBall(0, 0, "0.3 60 -80");

            var targets = new HeadSkill().Execute(world, body);

            targets["hj1"].ShouldBe(0.0);
            targets["hj2"].ShouldBe(-45.0); // 可動域の下限でクランプ
        }

        [Fact]
        public void 真後ろ寄りのボールは首ヨーの可動域でクランプする()
        {
            var (world, body) = SeeBall(100, 0, "4 60 -10");

            new HeadSkill().Execute(world, body)["hj1"].ShouldBe(120.0);
        }
    }

    public class 見失ったボールを左右にスイープして探す
    {
        [Theory]
        [InlineData(0.0, -100.0, HeadSkill.SearchPitchLowDeg)]
        [InlineData(1.0, -10.0, HeadSkill.SearchPitchLowDeg)]
        [InlineData(3.0, 30.0, HeadSkill.SearchPitchHighDeg)]
        [InlineData(4.0, -60.0, HeadSkill.SearchPitchHighDeg)]
        [InlineData(5.0, -50.0, HeadSkill.SearchPitchLowDeg)]
        public void ボールを観測したことがなければ時刻に応じた三角波でヨーを振り往路と復路でピッチを切り替える(
            double time, double expectedYaw, double expectedPitch)
        {
            var targets = new HeadSkill().Execute(World(time), new BodyModel(RobotType.Nao()));

            targets["hj1"].ShouldBe(expectedYaw, 1e-9);
            targets["hj2"].ShouldBe(expectedPitch);
        }

        [Fact]
        public void 新しさを失ったボールは追従せず探索に切り替える()
        {
            var (world, body) = SeeBall(0, 0, "2 30 -20", time: 1.0);
            Update(world, 1.0 + WorldModel.BallFreshSeconds + 0.5);

            var targets = new HeadSkill().Execute(world, body);

            var (yaw, pitch) = HeadSkill.Sweep(world.ServerTime);
            targets["hj1"].ShouldBe(yaw, 1e-9);
            targets["hj2"].ShouldBe(pitch);
        }

        [Fact]
        public void 探索中のヨーは常にスイープ幅の内側に収まる()
        {
            for (var t = 0.0; t < 20.0; t += 0.02)
            {
                var (yaw, _) = HeadSkill.Sweep(t);
                yaw.ShouldBeInRange(-HeadSkill.SweepLimitDeg, HeadSkill.SweepLimitDeg);
            }
        }
    }
}
