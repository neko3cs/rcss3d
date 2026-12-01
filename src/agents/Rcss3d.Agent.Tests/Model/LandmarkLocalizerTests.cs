using System.Numerics;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Model;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Model;

/// <summary>自己位置推定（F-07）: フラッグ・ゴールポストの観測から自チーム基準の (x, y, z, yaw) を求める（仕様 §1.6）。</summary>
public static class LandmarkLocalizerTests
{
    /// <summary>フィールド上の全固定ランドマーク名。</summary>
    private static readonly string[] AllLandmarks = ["F1L", "F2L", "F1R", "F2R", "G1L", "G2L", "G1R", "G2R"];

    /// <summary>推定姿勢が真値と許容誤差内で一致することを検証する。</summary>
    private static void ShouldMatch(Pose3D estimated, Pose3D truth, double positionTolerance = 1e-3, double yawTolerance = 0.01)
    {
        estimated.HasEstimate.ShouldBeTrue();
        estimated.Position.X.ShouldBe(truth.Position.X, positionTolerance);
        estimated.Position.Y.ShouldBe(truth.Position.Y, positionTolerance);
        estimated.Position.Z.ShouldBe(truth.Position.Z, positionTolerance);
        Pose3D.NormalizeDeg(estimated.YawDeg - truth.YawDeg).ShouldBe(0.0, yawTolerance);
    }

    public class ランドマーク観測から自己位置を推定する
    {
        [Theory]
        [InlineData(-2.0, 0.0, 0.0, 0.0, 0.0)]
        [InlineData(5.5, -3.2, 135.0, 40.0, -20.0)]
        [InlineData(-10.0, 7.0, -60.0, -70.0, 25.0)]
        public void 既知の姿勢から合成した複数ランドマークの観測から元の位置と向きを高精度で復元する(
            double x, double y, double yawDeg, double hj1, double hj2)
        {
            var body = BodyWithHead(hj1, hj2);
            var truth = new Pose3D(new Vector3((float)x, (float)y, 0.4f), yawDeg, true, 1.0);
            var observations = SynthesizeLandmarks(truth, body, TeamSide.Left, AllLandmarks);

            var pose = new LandmarkLocalizer().EstimatePose(observations, body, TeamSide.Left, Pose3D.Unknown);

            ShouldMatch(pose, truth);
            pose.Confidence.ShouldBe(LandmarkLocalizer.MultiLandmarkConfidence, 1e-2);
        }

        [Fact]
        public void 観測が2点だけでも位置と向きを復元し3点以上より低い信頼度を付ける()
        {
            var body = BodyWithHead(0, -20);
            var truth = new Pose3D(new Vector3(-6f, 1.5f, 0.4f), 170.0, true, 1.0);

            var pose = new LandmarkLocalizer().EstimatePose(
                SynthesizeLandmarks(truth, body, TeamSide.Left, "G1L", "G2L"), body, TeamSide.Left, Pose3D.Unknown);

            ShouldMatch(pose, truth);
            pose.Confidence.ShouldBeLessThan(LandmarkLocalizer.MultiLandmarkConfidence);
        }

        [Fact]
        public void 胴体が傾いていても加速度から求めた傾きを補正して復元する()
        {
            var body = BodyWithHead(10, -30, accX: 1.2, accY: -2.0, accZ: 9.5);
            var truth = new Pose3D(new Vector3(3f, -4f, 0.38f), -100.0, true, 1.0);

            var pose = new LandmarkLocalizer().EstimatePose(
                SynthesizeLandmarks(truth, body, TeamSide.Left, "F1R", "F2R", "G1R", "G2R"), body, TeamSide.Left, Pose3D.Unknown);

            ShouldMatch(pose, truth);
        }

        [Fact]
        public void ランドマークが1点だけで前回推定も無ければ推定しない()
        {
            var body = BodyWithHead(0, 0);
            var truth = new Pose3D(new Vector3(0f, 0f, 0.4f), 0.0, true, 1.0);

            var pose = new LandmarkLocalizer().EstimatePose(
                SynthesizeLandmarks(truth, body, TeamSide.Left, "F1R"), body, TeamSide.Left, Pose3D.Unknown);

            pose.HasEstimate.ShouldBeFalse();
        }

        [Fact]
        public void ランドマークが1点だけなら前回のヨーを保ったまま位置だけ補正する()
        {
            var body = BodyWithHead(0, 0);
            var truth = new Pose3D(new Vector3(1f, 2f, 0.4f), 30.0, true, 1.0);
            var previous = new Pose3D(new Vector3(0.5f, 1.5f, 0.4f), 30.0, true, 0.9);

            var pose = new LandmarkLocalizer().EstimatePose(
                SynthesizeLandmarks(truth, body, TeamSide.Left, "G1R"), body, TeamSide.Left, previous);

            ShouldMatch(pose, truth);
            pose.Confidence.ShouldBe(LandmarkLocalizer.SingleLandmarkConfidence);
        }
    }

    public class チームのサイドに応じてランドマーク座標を切り替える
    {
        [Fact]
        public void 右チームではランドマークを180度回転した座標で照合して自チーム基準の姿勢を返す()
        {
            var body = BodyWithHead(0, -15);
            var truth = new Pose3D(new Vector3(-4f, 2.5f, 0.4f), 20.0, true, 1.0);
            var observations = SynthesizeLandmarks(truth, body, TeamSide.Right, AllLandmarks);

            var pose = new LandmarkLocalizer().EstimatePose(observations, body, TeamSide.Right, Pose3D.Unknown);

            ShouldMatch(pose, truth);
        }

        [Fact]
        public void 同じ観測を左チームとして解釈するとフィールド中心について点対称な姿勢になる()
        {
            var body = BodyWithHead(0, -15);
            var truth = new Pose3D(new Vector3(-4f, 2.5f, 0.4f), 20.0, true, 1.0);
            var observations = SynthesizeLandmarks(truth, body, TeamSide.Right, AllLandmarks);

            var asLeft = new LandmarkLocalizer().EstimatePose(observations, body, TeamSide.Left, Pose3D.Unknown);

            ShouldMatch(asLeft, new Pose3D(new Vector3(4f, -2.5f, 0.4f), -160.0, true, 1.0));
        }

        [Fact]
        public void サイドが未確定なら照合せず前回の姿勢を返す()
        {
            var body = BodyWithHead(0, 0);
            var truth = new Pose3D(new Vector3(0f, 0f, 0.4f), 0.0, true, 1.0);

            var pose = new LandmarkLocalizer().EstimatePose(
                SynthesizeLandmarks(truth, body, TeamSide.Left, AllLandmarks), body, TeamSide.Unknown, Pose3D.Unknown);

            pose.ShouldBe(Pose3D.Unknown);
        }
    }

    public class 視覚の無いサイクルをジャイロで補間する
    {
        [Fact]
        public void ジャイロのz軸角速度を経過時間で積分してヨーを進め信頼度を減衰させる()
        {
            var body = new BodyModel(RobotType.Nao());
            body.Update(Parse("(GYR (n torso) (rt 0 0 90))"));
            var previous = new Pose3D(new Vector3(1f, 1f, 0.4f), 178.0, true, 0.9);

            var predicted = new LandmarkLocalizer().Predict(previous, body, 0.04);

            predicted.YawDeg.ShouldBe(-178.4, 1e-6); // 178 + 90 × 0.04 = 181.6 → 正規化
            predicted.Position.ShouldBe(previous.Position);
            predicted.Confidence.ShouldBe(0.9 * Math.Exp(-0.04 / LandmarkLocalizer.ConfidenceTimeConstant), 1e-9);
        }

        [Fact]
        public void 未推定の姿勢は予測しない()
        {
            var body = new BodyModel(RobotType.Nao());
            body.Update(Parse("(GYR (n torso) (rt 0 0 90))"));

            new LandmarkLocalizer().Predict(Pose3D.Unknown, body, 0.02).ShouldBe(Pose3D.Unknown);
        }
    }

    public class 重複や縮退した観測を安全に扱う
    {
        [Fact]
        public void 同一フレーム内で重複したランドマーク名は最初の観測だけを使って推定する()
        {
            var body = BodyWithHead(0, -15);
            var truth = new Pose3D(new Vector3(-5f, 1f, 0.4f), 15.0, true, 1.0);
            var observations = SynthesizeLandmarks(truth, body, TeamSide.Left, "G1L", "G2L", "F1L");
            observations.Add(new VisionLandmark("G1L", new PolarCoord(3.0, -80.0, 5.0))); // 誤った重複観測

            var pose = new LandmarkLocalizer().EstimatePose(observations, body, TeamSide.Left, Pose3D.Unknown);

            ShouldMatch(pose, truth);
        }

        [Fact]
        public void 観測点がすべて同じ位置に縮退して向きが定まらなければ前回の姿勢を返す()
        {
            var body = BodyWithHead(0, 0);
            var same = new PolarCoord(5.0, 10.0, -5.0);
            var previous = new Pose3D(new Vector3(1f, 2f, 0.4f), 45.0, true, 0.7);

            var pose = new LandmarkLocalizer().EstimatePose(
                [new VisionLandmark("F1L", same), new VisionLandmark("G1L", same)], body, TeamSide.Left, previous);

            pose.ShouldBe(previous);
        }
    }
}
