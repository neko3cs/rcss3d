using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Tests.Skill;

/// <summary>起き上がり動作の定義（F-09）: FCP のスロットデータから作るキーフレーム表。</summary>
public static class GetUpMotionsTests
{
    public class タイプ別の起き上がり動作表を提供する
    {
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void どのタイプでもZero姿勢から始まり最終スロットで全22関節を指定し実在する関節だけを使う(int type)
        {
            foreach (var motion in new[] { GetUpMotions.GetUpFront(type), GetUpMotions.GetUpBack(type), GetUpMotions.Flip() })
            {
                motion[0].Targets.ShouldBeSameAs(GetUpMotions.ZeroPose);
                motion[^1].Targets.Count.ShouldBe(22);
                foreach (var slot in motion)
                {
                    foreach (var joint in slot.Targets.Keys)
                    {
                        RobotType.Nao(type).FindJoint(joint).ShouldNotBeNull(joint);
                    }
                }
            }
        }

        [Fact]
        public void FCPの角度は補正済みの内部表現なので左右の対応関節に同じ値をそのまま使う()
        {
            // FCP r0 Get_Up_Back.xml のスロット 1: id 16 (laj2) = id 17 (raj2) = -64.761406。FCP の角度は対称性補正済みなので
            // 左右の対応関節は同じ値になる。符号反転は JointSymmetry でだけ行う。
            var slot = GetUpMotions.GetUpBack(0)[2];

            slot.Targets["laj2"].ShouldBe(-64.761406, 1e-9);
            slot.Targets["raj2"].ShouldBe(-64.761406, 1e-9);
            slot.Duration.ShouldBe(0.02, 1e-12);
        }
    }
}
