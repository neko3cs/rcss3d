using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Skill;

/// <summary>手振りデモ動作: サーバー時刻に応じて腕と首を振り、脚は 0° に保つ。</summary>
public static class WaveSkillTests
{
    public class 時刻に応じた手振り目標角度を算出する
    {
        [Fact]
        public void サーバー時刻に応じた腕と首の角度を内部表現で返しサーバー表現に戻すと期待どおりになる()
        {
            const double t = 0.7;

            var targets = new WaveSkill().Execute(World(t), new BodyModel(RobotType.Nao()));

            // 対称性補正対象の関節はサーバー表現へ戻して検証する。
            JointSymmetry.Apply("raj2", targets["raj2"]).ShouldBe(-45.0 - 25.0 * Math.Sin(3.0 * t), 1e-9);
            JointSymmetry.Apply("laj4", targets["laj4"]).ShouldBe(-45.0 + 35.0 * Math.Cos(4.0 * t), 1e-9);
            JointSymmetry.Apply("raj4", targets["raj4"]).ShouldBe(45.0 - 35.0 * Math.Cos(4.0 * t), 1e-9);
            targets["hj1"].ShouldBe(45.0 * Math.Sin(2.0 * t), 1e-9);
        }

        [Fact]
        public void 首と両腕と両脚の全22関節に目標を出し脚は0度に保つ()
        {
            var targets = new WaveSkill().Execute(World(0.7), new BodyModel(RobotType.Nao()));

            targets.Count.ShouldBe(22);
            targets["llj4"].ShouldBe(0.0);
            targets["rlj6"].ShouldBe(0.0);
        }
    }
}
