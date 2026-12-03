using System.Numerics;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Skill;

/// <summary>観測ベクトル（45 次元 float32）の並び・単位・欠損処理。<c>src/tools/rl/spec.py</c> の <c>pack_observation</c> と同じ並びを検証する。</summary>
public static class OnnxWalkObservationTests
{
    /// <summary>度をラジアンの float にする。</summary>
    private static float Rad(double degrees) => (float)(degrees * Math.PI / 180.0);

    public class 観測ベクトルのレイアウト
    {
        [Fact]
        public void 関節角は正準順でラジアンになり反転関節は論理座標のまま入る()
        {
            var body = OnnxFixtures.BodyWithAllSensors();

            var obs = OnnxWalkObservation.Build(body, WalkCommand.Stop);

            obs.Length.ShouldBe(OnnxWalkContract.ObservationDimension);
            var names = OnnxWalkContract.JointNames.ToList();
            for (var i = 0; i < names.Count; i++)
            {
                // フレームはサーバー表現 (i - 5) deg。パーサが 5 関節だけ反転して論理座標にする。観測側で再反転しない。
                var logical = JointSymmetry.Apply(names[i], i - 5);
                obs[i].ShouldBe(Rad(logical), 1e-6f, names[i]);
            }
            obs[names.IndexOf("rlj2")].ShouldBe(Rad(-(names.IndexOf("rlj2") - 5)), 1e-6f);
            obs[names.IndexOf("llj2")].ShouldBe(Rad(names.IndexOf("llj2") - 5), 1e-6f);
        }

        [Fact]
        public void ジャイロと加速度と足圧と速度指令が契約の位置と倍率で入る()
        {
            var body = OnnxFixtures.BodyWithAllSensors();

            var obs = OnnxWalkObservation.Build(body, new WalkCommand(0.5, -0.25, 1.0));

            obs[22..25].ShouldBe([0.1f, -0.2f, 0.3f], 1e-6f);
            obs[25..28].ShouldBe([0.05f, 0.15f, 0.95f], 1e-6f);
            obs[28..34].ShouldBe([0.1f, 0.2f, 0.3f, 0.02f, 0.04f, 0.6f], 1e-6f); // 左足: 作用点 × 10、力 × 0.02
            obs[34..40].ShouldBe([-0.1f, -0.2f, 0.0f, 0.0f, 0.0f, 0.5f], 1e-6f);
            obs[40..43].ShouldBe([0.5f, -0.25f, 1.0f]);
        }

        [Fact]
        public void 接触のない足と未受信のセンサーは0になる()
        {
            var body = new BodyModel(RobotType.Nao());
            body.Update(Parse("(FRP (n lf) (c 0.01 0.02 0.03) (f 1 2 30))(HJ (n hj1) (ax 1))"));
            body.Update(Parse("(HJ (n hj1) (ax 2))")); // 次フレームは FRP なし = 接触なし

            var obs = OnnxWalkObservation.Build(body, WalkCommand.Stop);

            obs[28..40].ShouldBe(new float[12]);
            obs[22..28].ShouldBe(new float[6]);
            obs[2..22].ShouldBe(new float[20]);
            obs[0].ShouldBe(Rad(2), 1e-6f);
        }

        [Fact]
        public void 速度指令は正規化され非有限値は0になる()
        {
            var body = new BodyModel(RobotType.Nao());

            var obs = OnnxWalkObservation.Build(body, new WalkCommand(3.0, double.NaN, -9.0));

            obs[40..43].ShouldBe([1f, 0f, -1f]);
        }

        [Fact]
        public void 非有限のセンサー値や欠けた関節は0にして有限な観測を返す()
        {
            var obs = new float[OnnxWalkContract.ObservationDimension];
            Array.Fill(obs, 99f);

            OnnxWalkObservation.Fill(
                obs,
                new Dictionary<string, double> { ["hj1"] = double.NaN, ["llj3"] = 10.0 },
                new Vector3(float.PositiveInfinity, 0f, 0f),
                new Vector3(0f, float.NaN, 0f),
                new ForceResistance("lf", new Vector3(float.NaN, 0f, 0f), Vector3.Zero),
                null,
                WalkCommand.Stop);

            obs.ShouldAllBe(v => float.IsFinite(v));
            obs[0].ShouldBe(0f);
            obs[OnnxWalkContract.JointNames.ToList().IndexOf("llj3")].ShouldBe(Rad(10), 1e-6f);
            obs.Count(v => v == 99f).ShouldBe(0); // 以前の内容を残さない
        }

        [Theory]
        [InlineData(0.0, 0.0, 1.0)]
        [InlineData(0.25, 1.0, 0.0)]
        [InlineData(0.5, 0.0, -1.0)]
        [InlineData(0.75, -1.0, 0.0)]
        [InlineData(double.NaN, 0.0, 1.0)]
        public void 歩行位相はsinとcosで末尾2要素に入る(double phase, double sin, double cos)
        {
            var obs = OnnxWalkObservation.Build(OnnxFixtures.BodyWithAllSensors(), WalkCommand.Stop, phase);

            obs[OnnxWalkContract.PhaseOffset].ShouldBe((float)sin, 1e-6f);
            obs[OnnxWalkContract.PhaseOffset + 1].ShouldBe((float)cos, 1e-6f);
        }

        [Fact]
        public void 位相の既定は0でsin0cos1になる()
        {
            var obs = OnnxWalkObservation.Build(OnnxFixtures.BodyWithAllSensors(), WalkCommand.Stop);

            obs[43..45].ShouldBe([0f, 1f]);
        }

        [Fact]
        public void 出力バッファが短ければArgumentExceptionで拒否する() =>
            Should.Throw<ArgumentException>(() => OnnxWalkObservation.Fill(new float[10], new BodyModel(RobotType.Nao()), WalkCommand.Stop));
    }
}
