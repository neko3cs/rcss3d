using Rcss3d.Agent.Model;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Model;

/// <summary>転倒・姿勢判定（F-04）: 胴体の加速度計から直立／俯せ／仰向け／横倒れを判定する。</summary>
public static class BodyModelTests
{
    public class 加速度ベクトルから転倒方向を分類する
    {
        [Theory]
        [InlineData(0.0, 0.0, 9.81, FallState.Upright)]
        [InlineData(0.0, -9.8, 0.3, FallState.FallenFront)]
        [InlineData(0.0, 9.8, 0.3, FallState.FallenBack)]
        [InlineData(9.8, 0.0, 0.3, FallState.FallenLeft)]
        [InlineData(-9.8, 0.0, 0.3, FallState.FallenRight)]
        public void 重力反力の向きから姿勢を判定し直立以外を転倒とみなす(double x, double y, double z, FallState expected)
        {
            var body = BodyAfter(20, x, y, z);

            body.FallState.ShouldBe(expected);
            body.FallState.IsFallen.ShouldBe(expected != FallState.Upright);
        }
    }

    public class 足圧センサーを保持する
    {
        private const string Contact = "(HJ (n hj1) (ax 1))(FRP (n lf) (c 0.01 0.02 0.03) (f 1 2 30))(FRP (n rf) (c -0.01 0 0) (f 0 0 25))";

        [Fact]
        public void 左右の足圧を足の名前で保持する()
        {
            var body = new BodyModel(RobotType.Nao());

            body.Update(Parse(Contact));

            body.LeftFootForce.ShouldNotBeNull().Force.Z.ShouldBe(30f);
            body.RightFootForce.ShouldNotBeNull().Force.Z.ShouldBe(25f);
        }

        [Fact]
        public void 関節角を含むフレームに足圧が無ければ接触なしとして消す()
        {
            var body = new BodyModel(RobotType.Nao());
            body.Update(Parse(Contact));

            body.Update(Parse("(HJ (n hj1) (ax 2))(FRP (n rf) (c 0 0 0) (f 0 0 9))"));

            body.LeftFootForce.ShouldBeNull();
            body.RightFootForce.ShouldNotBeNull().Force.Z.ShouldBe(9f);
        }

        [Fact]
        public void 関節角を含まないフレームでは足圧を持ち越しタイプ4の分割足は無視する()
        {
            var body = new BodyModel(RobotType.Nao(4));
            body.Update(Parse(Contact));

            body.Update(Acc(0, 0, 9.81));
            body.Update(Parse("(HJ (n hj1) (ax 3))(FRP (n lf1) (c 0 0 0) (f 0 0 7))"));

            body.LeftFootForce.ShouldBeNull(); // lf1 は契約外
            body.RightFootForce.ShouldBeNull();
        }
    }

    public class 平滑化と連続判定で姿勢状態を確定する
    {
        [Fact]
        public void 初期状態はUnknownで転倒とはみなさず同じ判定が規定サイクル続いてから確定する()
        {
            var body = new BodyModel(RobotType.Nao());
            body.FallState.ShouldBe(FallState.Unknown);
            body.FallState.IsFallen.ShouldBeFalse();

            for (var i = 1; i < BodyModel.ConfirmCycles; i++)
            {
                body.Update(Acc(0, 0, 9.81));
                body.FallState.ShouldBe(FallState.Unknown, $"cycle {i}");
            }
            body.Update(Acc(0, 0, 9.81));
            body.FallState.ShouldBe(FallState.Upright);
        }

        [Fact]
        public void 衝突などによる数サイクルだけの異常な加速度では直立のまま変えない()
        {
            var body = UprightBody();

            // 仰向けに似た値（衝突の衝撃など）が数サイクルだけ届き、その後は通常値に戻る。
            for (var i = 0; i < 3; i++)
            {
                body.Update(Acc(0, 15, -3));
            }
            for (var i = 0; i < 20; i++)
            {
                body.Update(Acc(0, 0, 9.81));
                body.FallState.ShouldBe(FallState.Upright);
            }
        }

        [Fact]
        public void 有限でない加速度は無視して直前の姿勢を保つ()
        {
            var body = BodyAfter(20, 0, -9.8, 0.3);

            body.Update(Acc(double.NaN, 0, 9.81));

            body.FallState.ShouldBe(FallState.FallenFront);
        }

        [Fact]
        public void 転倒後に起き上がると直立に戻る()
        {
            var body = FallenBackBody();
            body.FallState.ShouldBe(FallState.FallenBack);

            for (var i = 0; i < 20; i++)
            {
                body.Update(Acc(0, 0, 9.81));
            }

            body.FallState.ShouldBe(FallState.Upright);
        }
    }

    public class 転倒状態を直立へ固定する
    {
        [Fact]
        public void Unknownの初期状態から直立にする()
        {
            var body = new BodyModel(RobotType.Nao());
            body.FallState.ShouldBe(FallState.Unknown);

            body.ForceUpright();

            body.FallState.ShouldBe(FallState.Upright);
            body.FallState.IsFallen.ShouldBeFalse();
        }

        [Fact]
        public void 転倒が確定していても直立にする()
        {
            var body = FallenBackBody();
            body.FallState.ShouldBe(FallState.FallenBack);

            body.ForceUpright();

            body.FallState.ShouldBe(FallState.Upright);
            body.FallState.IsFallen.ShouldBeFalse();
        }

        [Fact]
        public void 進行中の転倒判定カウンタもリセットする()
        {
            // 仰向けの候補が確定の 1 サイクル手前まで続いた状態（まだ Unknown）。
            var body = BodyAfter(BodyModel.ConfirmCycles - 1, 0, 9.8, 0.3);
            body.FallState.ShouldBe(FallState.Unknown);

            body.ForceUpright();

            // カウンタが残っていれば次の 1 サイクルで FallenBack に確定してしまう。
            body.Update(Acc(0, 9.8, 0.3));
            body.FallState.ShouldBe(FallState.Upright);

            // リセット後は確定サイクル数を改めて満たして初めて転倒とみなす。
            for (var i = 1; i < BodyModel.ConfirmCycles; i++)
            {
                body.Update(Acc(0, 9.8, 0.3));
            }
            body.FallState.ShouldBe(FallState.FallenBack);
        }
    }

    public class 受信した関節角を現在姿勢へ反映する
    {
        [Fact]
        public void 受信した関節だけ現在角度を更新し届かなかった関節は前回の値を保つ()
        {
            var body = new BodyModel(RobotType.Nao());

            body.Update(Parse("(HJ (n hj1) (ax 10))(HJ (n hj2) (ax 20))"));
            body.Update(Parse("(HJ (n hj1) (ax 15))"));

            body.CurrentAngles["hj1"].ShouldBe(15.0);
            body.CurrentAngles["hj2"].ShouldBe(20.0);
        }
    }
}
