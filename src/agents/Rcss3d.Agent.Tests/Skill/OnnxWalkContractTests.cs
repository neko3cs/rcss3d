using System.Text.Json;
using Rcss3d.Agent.Control;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Tests.Skill;

/// <summary>Python（<c>src/tools/rl/spec.py</c>）と共有する観測・行動の契約が、.NET の定数・関節表・運動学と一致することを検証する。</summary>
public static class OnnxWalkContractTests
{
    /// <summary>契約 JSON のルート。</summary>
    private static JsonElement Contract => JsonDocument.Parse(File.ReadAllText(OnnxFixtures.ContractJson)).RootElement;

    /// <summary>JSON の数値配列を <see cref="double"/> の配列にする。</summary>
    private static double[] Doubles(JsonElement array) => [.. array.EnumerateArray().Select(e => e.GetDouble())];

    public class PythonとのcontractJsonが一致する
    {
        [Fact]
        public void 次元と関節名と足名とオフセットが一致する()
        {
            var c = Contract;

            c.GetProperty("obsDim").GetInt32().ShouldBe(OnnxWalkContract.ObservationDimension);
            c.GetProperty("actDim").GetInt32().ShouldBe(OnnxWalkContract.ActionDimension);
            c.GetProperty("jointNames").EnumerateArray().Select(e => e.GetString()).ShouldBe(OnnxWalkContract.JointNames);
            c.GetProperty("footNames").EnumerateArray().Select(e => e.GetString()).ShouldBe(OnnxWalkContract.FootNames);
            var offsets = c.GetProperty("offsets");
            offsets.GetProperty("joints").GetInt32().ShouldBe(0);
            offsets.GetProperty("gyro").GetInt32().ShouldBe(OnnxWalkContract.GyroOffset);
            offsets.GetProperty("accel").GetInt32().ShouldBe(OnnxWalkContract.AccelOffset);
            offsets.GetProperty("leftFoot").GetInt32().ShouldBe(OnnxWalkContract.LeftFootOffset);
            offsets.GetProperty("rightFoot").GetInt32().ShouldBe(OnnxWalkContract.RightFootOffset);
            offsets.GetProperty("target").GetInt32().ShouldBe(OnnxWalkContract.TargetOffset);
            offsets.GetProperty("phase").GetInt32().ShouldBe(OnnxWalkContract.PhaseOffset);
            OnnxWalkContract.LeftFootOffset.ShouldBe(OnnxWalkContract.AccelOffset + 3);
            OnnxWalkContract.RightFootOffset.ShouldBe(OnnxWalkContract.LeftFootOffset + OnnxWalkContract.FootDimension);
            OnnxWalkContract.TargetOffset.ShouldBe(OnnxWalkContract.RightFootOffset + OnnxWalkContract.FootDimension);
            OnnxWalkContract.PhaseOffset.ShouldBe(OnnxWalkContract.TargetOffset + 3);
            (OnnxWalkContract.PhaseOffset + 2).ShouldBe(OnnxWalkContract.ObservationDimension);
            OnnxWalkContract.ObservationDimension.ShouldBe(45);
        }

        [Fact]
        public void 中立姿勢と行動の倍率とスケールとゲインが一致する()
        {
            var c = Contract;

            Doubles(c.GetProperty("neutralDeg")).ShouldBe([.. OnnxWalkContract.NeutralDeg]);
            Doubles(c.GetProperty("actionScaleDeg")).ShouldBe([.. OnnxWalkContract.ActionScaleDeg]);
            c.GetProperty("actionGain").GetDouble().ShouldBe(OnnxWalkContract.ActionGain);
            c.GetProperty("jointObsScale").GetDouble().ShouldBe(OnnxWalkContract.JointObsScale, 1e-15);
            c.GetProperty("gyroObsScale").GetDouble().ShouldBe(OnnxWalkContract.GyroObsScale);
            c.GetProperty("accelObsScale").GetDouble().ShouldBe(OnnxWalkContract.AccelObsScale);
            c.GetProperty("footPointObsScale").GetDouble().ShouldBe(OnnxWalkContract.FootPointObsScale);
            c.GetProperty("footForceObsScale").GetDouble().ShouldBe(OnnxWalkContract.FootForceObsScale);
        }

        [Fact]
        public void 残差の倍率と通常モードの位相周期が一致する()
        {
            var c = Contract;

            c.GetProperty("residual_action_scale_deg").GetDouble().ShouldBe(OnnxWalkContract.ResidualActionScaleDeg);
            c.GetProperty("residual_head_scale_deg").GetDouble().ShouldBe(OnnxWalkContract.ResidualHeadScaleDeg);
            c.GetProperty("neutralPhasePeriod").GetDouble().ShouldBe(OnnxWalkContract.NeutralPhasePeriod);
        }

        [Fact]
        public void 論理座標の可動範囲とゲインと速度上限が関節表と関節制御器に一致する()
        {
            var c = Contract;
            var type = RobotType.Nao();

            var limits = c.GetProperty("jointLimitsDeg").EnumerateArray().Select(Doubles).ToArray();
            for (var i = 0; i < OnnxWalkContract.JointNames.Count; i++)
            {
                var joint = type.FindJoint(OnnxWalkContract.JointNames[i]).ShouldNotBeNull();
                limits[i].ShouldBe([joint.Min, joint.Max], OnnxWalkContract.JointNames[i]);
            }
            c.GetProperty("maxJointVelocity").GetDouble().ShouldBe(new JointController().MaxVelocity);
        }
    }

    public class 行動から目標角への変換
    {
        /// <summary>全成分が <paramref name="value"/> の行動。</summary>
        private static float[] Filled(float value)
        {
            var action = new float[OnnxWalkContract.ActionDimension];
            Array.Fill(action, value);
            return action;
        }

        [Fact]
        public void 基準姿勢なしの通常モードは中立姿勢と行動の倍率で変換し可動範囲でクランプする()
        {
            var type = RobotType.Nao();

            var targets = OnnxWalkContract.ToTargets(Filled(0.5f), null, residual: false);
            var extreme = OnnxWalkContract.ToTargets(Filled(float.NaN), null, residual: false);

            for (var i = 0; i < OnnxWalkContract.ActionDimension; i++)
            {
                var joint = type.FindJoint(OnnxWalkContract.JointNames[i])!;
                targets[i].ShouldBe(joint.Clamp(OnnxWalkContract.NeutralDeg[i] + (OnnxWalkContract.ActionScaleDeg[i] * 0.5)));
                extreme[i].ShouldBe(OnnxWalkContract.NeutralDeg[i]); // 非有限値は 0
            }
        }

        [Fact]
        public void 残差モードは基準姿勢に残差の倍率を加え反転関節も論理座標のまま可動範囲でクランプする()
        {
            var basePose = OnnxWalkContract.JointNames.ToDictionary(n => n, _ => 10.0);
            basePose["llj4"] = -129.0;
            var action = Filled(0.5f);
            action[OnnxWalkContract.JointNames.ToList().IndexOf("llj4")] = -1f;

            var targets = OnnxWalkContract.ToTargets(action, basePose, residual: true);

            var names = OnnxWalkContract.JointNames.ToList();
            targets[names.IndexOf("hj1")].ShouldBe(10.0 + (OnnxWalkContract.ResidualHeadScaleDeg * 0.5));
            targets[names.IndexOf("llj3")].ShouldBe(10.0 + (OnnxWalkContract.ResidualActionScaleDeg * 0.5));
            targets[names.IndexOf("rlj2")].ShouldBe(17.5);
            targets[names.IndexOf("llj4")].ShouldBe(-130.0);
            OnnxWalkContract.ToTargets(Filled(5f), null, residual: true)[names.IndexOf("llj3")].ShouldBe(20.0 + 15.0); // [-1, 1] にクランプ
        }

        [Fact]
        public void 行動の長さが契約と違えばArgumentExceptionで拒否する() =>
            Should.Throw<ArgumentException>(() => OnnxWalkContract.ToTargets(new float[3], null, residual: false));
    }

    public class 関節表と運動学との整合
    {
        [Fact]
        public void 関節の並びはタイプ0の関節表の先頭22関節と同じで全関節が存在する()
        {
            var type = RobotType.Nao();

            OnnxWalkContract.JointNames.ShouldBe([.. type.Joints.Take(OnnxWalkContract.ActionDimension).Select(j => j.Perceptor)]);
            OnnxWalkContract.NeutralDeg.Count.ShouldBe(OnnxWalkContract.ActionDimension);
            OnnxWalkContract.ActionScaleDeg.Count.ShouldBe(OnnxWalkContract.ActionDimension);
        }

        [Fact]
        public void 中立姿勢は全タイプで可動範囲内でありタイプ4でも22関節の契約を満たす()
        {
            foreach (var typeId in new[] { 0, 1, 2, 3, 4 })
            {
                var type = RobotType.Nao(typeId);
                for (var i = 0; i < OnnxWalkContract.JointNames.Count; i++)
                {
                    var joint = type.FindJoint(OnnxWalkContract.JointNames[i]).ShouldNotBeNull();
                    joint.Clamp(OnnxWalkContract.NeutralDeg[i]).ShouldBe(OnnxWalkContract.NeutralDeg[i], $"type {typeId} {joint.Perceptor}");
                }
            }
        }

        [Fact]
        public void 論理座標では左右の脚に同じ角度を与えると足の位置が左右対称になる()
        {
            // Python 側 spec.py の左右ミラー（左右同名の関節は符号反転なしで入れ替える）の根拠: 順運動学が左右鏡像になる。
            double[] angles = [12.0, 7.0, 20.0, -35.0, 15.0, 4.0];
            var links = RobotType.Nao().Links;

            var left = Kinematics.LegToTorso(links, LegSide.Left, angles);
            var right = Kinematics.LegToTorso(links, LegSide.Right, angles);

            right.AnklePosition.X.ShouldBe(left.AnklePosition.X, 1e-5f);
            right.AnklePosition.Y.ShouldBe(-left.AnklePosition.Y, 1e-5f);
            right.AnklePosition.Z.ShouldBe(left.AnklePosition.Z, 1e-5f);
            right.FootPosition.X.ShouldBe(left.FootPosition.X, 1e-5f);
            right.FootPosition.Y.ShouldBe(-left.FootPosition.Y, 1e-5f);
            right.FootPosition.Z.ShouldBe(left.FootPosition.Z, 1e-5f);
        }
    }
}
