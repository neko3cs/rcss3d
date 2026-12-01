using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Tests.Communication;

/// <summary>左右対称性の補正（仕様 §1.4.1）: 通信境界でだけ使う符号反転の規則。</summary>
public static class JointSymmetryTests
{
    public class 左右反転対象の5関節のみ符号を反転する
    {
        [Theory]
        [InlineData("rlj2")]
        [InlineData("rlj6")]
        [InlineData("raj2")]
        [InlineData("laj3")]
        [InlineData("laj4")]
        public void 回転軸が逆向きの関節は符号を反転する(string perceptor)
        {
            JointSymmetry.IsFlipped(perceptor).ShouldBeTrue();
            JointSymmetry.Apply(perceptor, 30.0).ShouldBe(-30.0);
        }

        [Theory]
        [InlineData("hj1")]
        [InlineData("llj2")]
        [InlineData("llj6")]
        [InlineData("laj2")]
        [InlineData("raj3")]
        [InlineData("raj4")]
        public void それ以外の関節は値をそのまま返す(string perceptor)
        {
            JointSymmetry.IsFlipped(perceptor).ShouldBeFalse();
            JointSymmetry.Apply(perceptor, 30.0).ShouldBe(30.0);
        }

        [Fact]
        public void 二回適用すると元の値に戻るので受信と送信の両方向に同じ規則を使える() =>
            JointSymmetry.Apply("raj2", JointSymmetry.Apply("raj2", 12.5)).ShouldBe(12.5);
    }
}
