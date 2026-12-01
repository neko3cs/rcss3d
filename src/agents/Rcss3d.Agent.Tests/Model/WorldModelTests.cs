using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Model;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Model;

/// <summary>世界モデル: 時刻・ゲーム状態を保持し、beam 可能なプレイモードを判定する（仕様 §1.3.1・§1.5）。</summary>
public static class WorldModelTests
{
    /// <summary>S 式フレームをパースして世界モデルへ反映する。</summary>
    private static void Feed(WorldModel world, string frame) =>
        world.Update(Parse(frame), new BodyModel(RobotType.Nao()));

    public class 知覚フレームから試合状態と時刻を更新する
    {
        [Fact]
        public void 一部のフレームにしか含まれない背番号とサイドは届かないフレームでも前回の値を保つ()
        {
            var world = new WorldModel();

            Feed(world, "(time (now 0.02))(GS (unum 7) (team right) (t 0) (pm BeforeKickOff) (sl 1) (sr 2))");
            Feed(world, "(time (now 0.04))(GS (t 0.5) (pm PlayOn))");

            world.ServerTime.ShouldBe(0.04);
            world.GameTime.ShouldBe(0.5);
            world.PlayMode.ShouldBe("PlayOn");
            world.Side.ShouldBe(TeamSide.Right);
            world.Unum.ShouldBe(7);
            world.ScoreLeft.ShouldBe(1);
            world.ScoreRight.ShouldBe(2);
        }

        [Fact]
        public void teamに不正な値が届いても確定済みのサイドを失わない()
        {
            var world = new WorldModel();

            Feed(world, "(GS (team left) (t 0) (pm BeforeKickOff))");
            Feed(world, "(GS (team center) (t 0) (pm BeforeKickOff))");

            world.Side.ShouldBe(TeamSide.Left);
        }

        [Fact]
        public void サーバー時刻が届かないフレームでは前回のサーバー時刻を保つ()
        {
            var world = World(1.5);

            Feed(world, "(GS (t 3) (pm PlayOn))");

            world.ServerTime.ShouldBe(1.5);
        }

        [Fact]
        public void 視覚を受け取ったサーバー時刻を最終観測時刻として記録する()
        {
            var world = new WorldModel();
            world.LastVisionTime.ShouldBeNull();

            Feed(world, "(time (now 0.06))(See (B (pol 1 0 0)))");
            Feed(world, "(time (now 0.08))");

            world.LastVisionTime.ShouldBe(0.06);
        }
    }

    public class beam可能なプレイモードかを判定する
    {
        [Theory]
        [InlineData("BeforeKickOff", true)]
        [InlineData("Goal_Left", true)]
        [InlineData("Goal_Right", true)]
        [InlineData("PlayOn", false)]
        [InlineData("KickOff_Left", false)]
        [InlineData("GameOver", false)]
        public void キックオフ前と得点直後のモードだけをbeam可能とする(string playMode, bool expected) =>
            World(0.0, playMode).IsBeamable.ShouldBe(expected);
    }
}
