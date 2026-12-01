using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Tests.Skill;

/// <summary>キック動作の定義（F-12）: FCP のキックスロットに準備・復帰スロットを足したキーフレーム表。</summary>
public static class KickMotionsTests
{
    public class タイプ別のキック動作表を提供する
    {
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void どのタイプでも実在する関節名だけを有限かつ可動域内の角度で指定する(int type)
        {
            var robot = RobotType.Nao(type);

            foreach (var slot in KickMotions.BasicKick(type))
            {
                foreach (var (joint, angle) in slot.Targets)
                {
                    var info = robot.FindJoint(joint).ShouldNotBeNull(joint);
                    double.IsFinite(angle).ShouldBeTrue(joint);
                    angle.ShouldBeInRange(info.Min, info.Max, joint);
                }
            }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void 中腰の準備姿勢で首以外の全関節を指定して始まり同じ姿勢へ戻って終わる(int type)
        {
            var motion = KickMotions.BasicKick(type);
            var bodyJoints = RobotType.Nao(type).Joints.Select(j => j.Perceptor).Where(j => j is not ("hj1" or "hj2"));

            motion[0].Targets.Keys.ShouldBe(bodyJoints, ignoreOrder: true);
            motion[^1].Targets.ShouldBe(motion[0].Targets);
            motion[^2].Targets.ShouldBe(motion[0].Targets);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void 踏み込みで右膝を深く曲げて引き上げ蹴り出しで右股関節を前へ振り上げて膝を伸ばす(int type)
        {
            var motion = KickMotions.BasicKick(type);
            var lean = motion[1].Targets;
            var kick = motion[2].Targets;

            lean["rlj4"].ShouldBeLessThanOrEqualTo(-115.0);
            lean["rlj3"].ShouldBe(65.0);
            kick["rlj3"].ShouldBeGreaterThanOrEqualTo(80.0);
            kick["rlj4"].ShouldBe(0.0);
            kick["llj4"].ShouldBe(0.0);
            motion[2].Duration.ShouldBeLessThan(motion[1].Duration); // 蹴り出しは素早く
        }

        [Fact]
        public void FCPの角度は補正済みの内部表現なので反転せずにそのまま使う()
        {
            // FCP r0 Kick_Motion.xml の踏み込み: id 5 (rlj2) = -10、蹴り出し: id 3 (rlj1) = -45。rlj2 は反転関節だが
            // 内部表現のまま保持し、符号反転は JointSymmetry でだけ行う。
            var motion = KickMotions.BasicKick(0);

            motion[1].Targets["rlj2"].ShouldBe(-10.0);
            motion[1].Duration.ShouldBe(0.22);
            motion[2].Targets["rlj1"].ShouldBe(-45.0);
            motion[2].Duration.ShouldBe(0.12);
        }

        [Fact]
        public void キーフレームスキルとして再生すると完了まで中断できない()
        {
            new KeyframeSkill("Kick", KickMotions.BasicKick(0)).Interruptible.ShouldBeFalse();
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(5)]
        public void 範囲外のタイプは拒否する(int type) =>
            Should.Throw<ArgumentOutOfRangeException>(() => KickMotions.BasicKick(type));
    }
}
