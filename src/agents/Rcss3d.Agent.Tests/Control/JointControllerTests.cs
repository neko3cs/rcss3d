using Rcss3d.Agent.Control;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Tests.Control;

/// <summary>関節 P 制御（F-03）: 目標角度（deg）と現在角度から角速度指令（rad/s）を求める。</summary>
public static class JointControllerTests
{
    /// <summary>算出結果リストから指定したパーセプタ名の角速度（rad/s）を取り出す。</summary>
    private static double VelocityOf(IReadOnlyList<(JointInfo Joint, double Velocity)> velocities, string perceptor) =>
        velocities.Single(v => v.Joint.Perceptor == perceptor).Velocity;

    public class 目標角度から可動域と速度上限内で角速度を算出する
    {
        [Fact]
        public void 角度の差に既定ゲインを掛け最大速度で頭打ちにする()
        {
            var type = RobotType.Nao();
            var targets = new JointTargets { ["hj1"] = 10.0, ["hj2"] = 45.0 };
            var current = new Dictionary<string, double> { ["hj1"] = 0.0, ["hj2"] = -45.0 };

            var velocities = new JointController().ComputeVelocities(type, current, targets);

            VelocityOf(velocities, "hj1").ShouldBe(1.2, 1e-9);
            VelocityOf(velocities, "hj2").ShouldBe(6.0, 1e-9);
        }

        [Fact]
        public void 目標角度を内部表現の可動域に収めてから速度を求める()
        {
            var type = RobotType.Nao();
            // raj2 のサーバー可動域は [-95, 1] なので、内部表現の可動域は [-1, 95]。
            var velocities = new JointController(kp: 0.01).ComputeVelocities(
                type, new Dictionary<string, double> { ["raj2"] = 0.0 }, new JointTargets { ["raj2"] = 200.0 });

            VelocityOf(velocities, "raj2").ShouldBe(0.95, 1e-9);
        }
    }

    public class 全関節へ指令を出し未受信や未指定の関節を停止する
    {
        [Fact]
        public void 目標が無い関節も含めロボットの全関節に指令を出し目標の無い関節は0で止める()
        {
            var type = RobotType.Nao();

            var velocities = new JointController().ComputeVelocities(
                type, new Dictionary<string, double> { ["hj1"] = 0.0 }, new JointTargets { ["hj1"] = 10.0 });

            velocities.Count.ShouldBe(22);
            VelocityOf(velocities, "llj1").ShouldBe(0.0);
        }

        [Fact]
        public void 現在角度を受信していない関節は目標があっても0で止める()
        {
            var type = RobotType.Nao();

            var velocities = new JointController().ComputeVelocities(
                type, new Dictionary<string, double>(), new JointTargets { ["hj1"] = 45.0 });

            VelocityOf(velocities, "hj1").ShouldBe(0.0, 1e-9);
        }
    }

    public class 目標側のゲイン指定を優先し不正値では既定値を使う
    {
        [Fact]
        public void 正の有限値のゲインは既定ゲインより優先する()
        {
            var velocities = new JointController(kp: 0.12).ComputeVelocities(
                RobotType.Nao(), new Dictionary<string, double> { ["hj1"] = 0.0 }, new JointTargets { Gain = 0.5, ["hj1"] = 10.0 });

            VelocityOf(velocities, "hj1").ShouldBe(5.0, 1e-9);
        }

        [Theory]
        [InlineData(null)]
        [InlineData(0.0)]
        [InlineData(-0.5)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void 未指定や0以下や有限でないゲインは無視して既定ゲインを使う(double? gain)
        {
            var velocities = new JointController(kp: 0.12).ComputeVelocities(
                RobotType.Nao(), new Dictionary<string, double> { ["hj1"] = 0.0 }, new JointTargets { Gain = gain, ["hj1"] = 10.0 });

            VelocityOf(velocities, "hj1").ShouldBe(1.2, 1e-9);
        }
    }
}
