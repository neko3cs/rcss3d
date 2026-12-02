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
            OnnxWalkContract.LeftFootOffset.ShouldBe(OnnxWalkContract.AccelOffset + 3);
            OnnxWalkContract.RightFootOffset.ShouldBe(OnnxWalkContract.LeftFootOffset + OnnxWalkContract.FootDimension);
            OnnxWalkContract.TargetOffset.ShouldBe(OnnxWalkContract.RightFootOffset + OnnxWalkContract.FootDimension);
            (OnnxWalkContract.TargetOffset + 3).ShouldBe(OnnxWalkContract.ObservationDimension);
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
