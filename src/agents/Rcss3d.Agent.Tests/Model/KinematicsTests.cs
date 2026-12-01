using System.Numerics;
using Rcss3d.Agent.Model;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Model;

/// <summary>順運動学・逆運動学（F-05）と異種タイプのリンク長（F-17）。座標は胴体基準（x = 前, y = 左, z = 上）。</summary>
public static class KinematicsTests
{
    /// <summary>IK → FK 往復の検証ケース（左脚基準の足首目標と足先 yaw。右脚は y と yaw を鏡像にする）。</summary>
    public static TheoryData<int, LegSide, float, float, float, double> RoundTripCases()
    {
        (float X, float Y, float Z, double Yaw)[] leftTargets =
        [
            (0.0f, 0.055f, -0.295f, 0.0),
            (0.03f, 0.07f, -0.285f, 10.0),
            (-0.02f, 0.04f, -0.305f, 0.0),
            (0.0f, 0.055f, -0.315f, 5.0),
            (0.04f, 0.06f, -0.275f, 15.0),
        ];
        var data = new TheoryData<int, LegSide, float, float, float, double>();
        for (var type = 0; type <= 4; type++)
        {
            foreach (var (x, y, z, yaw) in leftTargets)
            {
                data.Add(type, LegSide.Left, x, y, z, yaw);
                data.Add(type, LegSide.Right, x, -y, z, -yaw);
            }
        }
        return data;
    }

    public class 異種タイプごとのリンク長を保持する
    {
        [Theory]
        [InlineData(0, 0.055, 0.12, 0.1)]
        [InlineData(1, 0.055, 0.13832, 0.11832)]
        [InlineData(2, 0.055, 0.12, 0.1)]
        [InlineData(3, 0.072954143, 0.147868424, 0.127868424)]
        [InlineData(4, 0.055, 0.12, 0.1)]
        public void FCPのIK仕様表と同じ股関節間隔と大腿長と下腿長を持つ(int typeId, double hipOffsetY, double upperLegHeight, double lowerLegLength)
        {
            var links = RobotType.Nao(typeId).Links;

            links.HipOffsetY.ShouldBe(hipOffsetY, 1e-12);
            links.UpperLegHeight.ShouldBe(upperLegHeight, 1e-12);
            links.LowerLegLength.ShouldBe(lowerLegLength, 1e-12);
        }
    }

    public class 順運動学でカメラと足の位置を求める
    {
        [Fact]
        public void 首が0度ならカメラは胴体の真上16cmにあり正面を向く()
        {
            var cameraToTorso = BodyWithHead(0, 0).CameraToTorso;

            AssertClose(cameraToTorso.Translation, new Vector3(0f, 0f, 0.16f));
            AssertClose(Vector3.TransformNormal(Vector3.UnitX, cameraToTorso), Vector3.UnitX);
        }

        [Fact]
        public void hj1が正なら左を向きhj2が正なら上を向く()
        {
            AssertClose(Vector3.TransformNormal(Vector3.UnitX, BodyWithHead(90, 0).CameraToTorso), Vector3.UnitY);

            var lookUp = Vector3.TransformNormal(Vector3.UnitX, BodyWithHead(0, 30).CameraToTorso);
            lookUp.Z.ShouldBe(0.5f, 1e-5f);
        }

        [Theory]
        [InlineData(0, -0.335)]
        [InlineData(1, -0.37164)]
        [InlineData(3, -0.390736848)]
        public void 全関節0度では足首が股関節の真下で膝の前方オフセット分だけ前にある(int typeId, double ankleZ)
        {
            var body = new BodyModel(RobotType.Nao(typeId));
            var hipY = (float)body.Type.Links.HipOffsetY;

            var left = body.ComputeLegFrames(LegSide.Left);
            var right = body.ComputeLegFrames(LegSide.Right);

            AssertClose(left.AnklePosition, new Vector3(-0.005f, hipY, (float)ankleZ));
            AssertClose(right.AnklePosition, new Vector3(-0.005f, -hipY, (float)ankleZ));
            AssertClose(left.FootPosition, left.AnklePosition + new Vector3((float)body.Type.Links.AnkleToFootX, 0f, -0.04f));
        }
    }

    public class 逆運動学で足首目標から脚の関節角を求める
    {
        [Theory]
        [MemberData(nameof(RoundTripCases), MemberType = typeof(KinematicsTests))]
        public void IKで求めた関節角を順運動学に戻すと目標の足首位置と足先yawに一致し可動域内に収まる(
            int typeId, LegSide side, float x, float y, float z, double yawDeg)
        {
            var type = RobotType.Nao(typeId);
            var target = new Vector3(x, y, z);

            var ik = Kinematics.SolveLegIK(type, side, target, yawDeg);
            var frames = Kinematics.LegToTorso(type.Links, side, [.. Kinematics.LegJoints(side).Select(j => ik.Angles[j])]);

            ik.IsExact.ShouldBeTrue();
            AssertClose(frames.AnklePosition, target, 1e-4f);
            var foot = frames.FootToTorso;
            double.RadiansToDegrees(Math.Atan2(foot.M12, foot.M11)).ShouldBe(yawDeg, 0.05);
            foreach (var (joint, angle) in ik.Angles)
            {
                var info = type.FindJoint(joint).ShouldNotBeNull();
                angle.ShouldBeInRange(info.Min, info.Max);
            }
        }

        [Fact]
        public void 鏡像の目標に対して左右の脚は内部表現で同じ関節角になる()
        {
            var type = RobotType.Nao();

            var left = Kinematics.SolveLegIK(type, LegSide.Left, new Vector3(0.03f, 0.07f, -0.285f), 10);
            var right = Kinematics.SolveLegIK(type, LegSide.Right, new Vector3(0.03f, -0.07f, -0.285f), -10);

            for (var i = 0; i < 6; i++)
            {
                right.Angles[Kinematics.RightLegJoints[i]].ShouldBe(left.Angles[Kinematics.LeftLegJoints[i]], 1e-9);
            }
        }

        [Fact]
        public void 身体モデル経由でも同じ解を返し脚を伸ばしきっても届かない目標は到達不能と報告する()
        {
            var body = new BodyModel(RobotType.Nao());
            var direct = Kinematics.SolveLegIK(body.Type, LegSide.Left, new Vector3(0f, 0.055f, -0.3f));

            body.SolveLegIK(LegSide.Left, new Vector3(0f, 0.055f, -0.3f)).Angles.ShouldBe(direct.Angles);
            var far = body.SolveLegIK(LegSide.Left, new Vector3(0f, 0.055f, -0.6f));
            far.IsReachable.ShouldBeFalse();
            far.IsExact.ShouldBeFalse();
        }

        [Fact]
        public void 可動域外になる関節はクランプしてその関節名を報告する()
        {
            // 左脚で足先を右（内股）へ大きく向けると股ヨーピッチ関節（llj1: −90〜1）が上限を超える。
            var result = Kinematics.SolveLegIK(RobotType.Nao(), LegSide.Left, new Vector3(0f, 0.055f, -0.295f), -30);

            result.ClampedJoints.ShouldContain("llj1");
            result.Angles["llj1"].ShouldBe(1.0);
        }
    }

    /// <summary>ベクトルの各成分が許容誤差内で一致することを検証する。</summary>
    private static void AssertClose(Vector3 actual, Vector3 expected, float tolerance = 1e-5f)
    {
        actual.X.ShouldBe(expected.X, tolerance);
        actual.Y.ShouldBe(expected.Y, tolerance);
        actual.Z.ShouldBe(expected.Z, tolerance);
    }

    public class 特異な足首目標でも数値的に破綻しない
    {
        [Theory]
        [InlineData(-0.01f, 0.055f, -0.115f)] // 左股関節そのもの（距離 0）
        [InlineData(-0.005f, 0.055f, -0.125f)] // 大腿と下腿の長さの差より近い
        public void 股関節に近すぎる目標はNaNを出さず到達不能と報告する(float x, float y, float z)
        {
            var result = Kinematics.SolveLegIK(RobotType.Nao(), LegSide.Left, new Vector3(x, y, z));

            result.IsReachable.ShouldBeFalse();
            result.Angles.Values.ShouldAllBe(a => double.IsFinite(a));
        }

        [Fact]
        public void 股関節と同じ高さの真正面の目標でもNaNを出さず有限の関節角を返す()
        {
            var result = Kinematics.SolveLegIK(RobotType.Nao(), LegSide.Left, new Vector3(0.19f, 0.055f, -0.115f));

            result.IsReachable.ShouldBeTrue();
            result.Angles.Values.ShouldAllBe(a => double.IsFinite(a));
        }
    }
}
