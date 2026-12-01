using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Tests.Model;

/// <summary>異種ロボット定義（F-17, 仕様 §1.4・§1.8）: タイプごとの関節表と可動域。</summary>
public static class RobotTypeTests
{
    public class ロボットタイプ別の関節表を提供する
    {
        [Theory]
        [InlineData(0, 22)]
        [InlineData(3, 22)]
        [InlineData(4, 24)]
        public void Type0から3は22関節でType4だけつま先を加えた24関節にする(int typeId, int expectedJointCount) =>
            RobotType.Nao(typeId).JointCount.ShouldBe(expectedJointCount);

        [Fact]
        public void Type4にはつま先関節llj7とrlj7がある()
        {
            var type = RobotType.Nao(4);

            type.FindJoint("llj7").ShouldNotBeNull().Effector.ShouldBe("lle7");
            type.FindJoint("rlj7").ShouldNotBeNull().Effector.ShouldBe("rle7");
            RobotType.Nao(0).FindJoint("llj7").ShouldBeNull();
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(5)]
        public void 範囲外のタイプ番号はArgumentOutOfRangeExceptionで拒否する(int typeId) =>
            Should.Throw<ArgumentOutOfRangeException>(() => RobotType.Nao(typeId));
    }

    public class サーバー可動域を内部表現の関節情報へ変換する
    {
        [Fact]
        public void 左右対称の補正対象関節は可動域の符号と上下を入れ替えて内部表現にする()
        {
            var raj2 = JointInfo.FromServerRange("raj2", "rae2", -95, 1);

            raj2.Min.ShouldBe(-1);
            raj2.Max.ShouldBe(95);
        }

        [Fact]
        public void 補正対象でない関節は可動域をそのまま使う()
        {
            var laj2 = JointInfo.FromServerRange("laj2", "lae2", -1, 95);

            laj2.Min.ShouldBe(-1);
            laj2.Max.ShouldBe(95);
        }

        [Fact]
        public void 可動域の外の角度は近い方の端に収める()
        {
            var hj2 = RobotType.Nao().FindJoint("hj2").ShouldNotBeNull();

            hj2.Clamp(60).ShouldBe(45);
            hj2.Clamp(-60).ShouldBe(-45);
            hj2.Clamp(10).ShouldBe(10);
        }
    }
}
