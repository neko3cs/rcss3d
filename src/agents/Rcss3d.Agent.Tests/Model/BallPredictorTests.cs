using System.Numerics;
using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Tests.Model;

/// <summary>ボール軌道予測（F-08）: 観測履歴からの速度推定、減衰モデルによる将来位置・停止位置の予測、跳躍した観測の棄却。</summary>
public static class BallPredictorTests
{
    /// <summary>
    /// 減衰モデルどおりに転がるボールを、時刻 <paramref name="start"/> から視覚周期 0.06 s で <paramref name="count"/> 回観測させた予測器。
    /// 時刻 0 の位置 <paramref name="origin"/>・速度 <paramref name="velocity"/>。
    /// </summary>
    private static BallPredictor Rolling(Vector2 origin, Vector2 velocity, int count, double start = 0.0)
    {
        var predictor = new BallPredictor();
        for (var i = 0; i < count; i++)
        {
            var t = start + (i * 0.06);
            predictor.AddObservation(t, BallPredictor.Extrapolate(origin, velocity, t));
        }
        return predictor;
    }

    public class 観測履歴から速度を推定する
    {
        [Fact]
        public void 観測が無ければ予測できず速度は0()
        {
            var predictor = new BallPredictor();

            predictor.HasEstimate.ShouldBeFalse();
            predictor.Velocity.ShouldBe(Vector2.Zero);
            predictor.PredictPosition(1.0).ShouldBeNull();
            predictor.PredictStopPosition().ShouldBeNull();
            predictor.PredictAt(1.0).ShouldBeNull();
        }

        [Fact]
        public void 観測が1つだけなら静止とみなしその位置を予測する()
        {
            var predictor = new BallPredictor();

            predictor.AddObservation(1.0, new Vector2(2f, 3f));

            predictor.Velocity.ShouldBe(Vector2.Zero);
            predictor.PredictPosition(5.0).ShouldBe(new Vector2(2f, 3f));
            predictor.PredictStopPosition().ShouldBe(new Vector2(2f, 3f));
        }

        [Fact]
        public void 減衰しながら転がるボールの最新観測時点の速度を推定する()
        {
            var v0 = new Vector2(3f, -1f);

            var predictor = Rolling(Vector2.Zero, v0, 6);

            // 最新観測は t = 0.30 s。その時点の真の速度は v0·e^(−k·0.3)。
            var expected = BallPredictor.DecayVelocity(v0, 0.30);
            predictor.Velocity.X.ShouldBe(expected.X, 0.05f);
            predictor.Velocity.Y.ShouldBe(expected.Y, 0.05f);
            predictor.LastTime.ShouldNotBeNull().ShouldBe(0.30, 1e-9);
        }

        [Fact]
        public void 視覚ノイズ程度の小さな動きは静止とみなす()
        {
            var predictor = new BallPredictor();
            predictor.AddObservation(0.00, new Vector2(1.000f, 0f));
            predictor.AddObservation(0.06, new Vector2(1.002f, 0f));
            predictor.AddObservation(0.12, new Vector2(0.999f, 0f));

            predictor.Velocity.ShouldBe(Vector2.Zero);
        }

        [Fact]
        public void 保持する観測は時間幅と最大数で古いものから捨てる()
        {
            var predictor = Rolling(Vector2.Zero, new Vector2(1f, 0f), 20);

            predictor.SampleCount.ShouldBeLessThanOrEqualTo(BallPredictor.MaxSamples);
            predictor.SampleCount.ShouldBe((int)Math.Floor(BallPredictor.HistorySeconds / 0.06) + 1);
        }

        [Fact]
        public void 推定速度は上限の速さに制限する()
        {
            var predictor = new BallPredictor();
            predictor.AddObservation(0.00, Vector2.Zero);
            predictor.AddObservation(0.06, new Vector2(1.1f, 0f)); // 18 m/s 相当だが跳躍判定の許容内

            predictor.Velocity.Length().ShouldBe((float)BallPredictor.MaxBallSpeed, 1e-3f);
        }
    }

    public class 減衰モデルで将来位置と停止位置を予測する
    {
        [Fact]
        public void 速度が指数減衰するモデルで指定秒後の位置を予測する()
        {
            var p = BallPredictor.Extrapolate(new Vector2(1f, 1f), new Vector2(2f, 0f), 1.0);

            p.X.ShouldBe(1f + (float)(2.0 * (1.0 - Math.Exp(-BallPredictor.DecayRate)) / BallPredictor.DecayRate), 1e-5f);
            p.Y.ShouldBe(1f);
        }

        [Fact]
        public void 負や非有限の時間は0秒とみなす()
        {
            BallPredictor.Extrapolate(Vector2.One, Vector2.UnitX, -1.0).ShouldBe(Vector2.One);
            BallPredictor.Extrapolate(Vector2.One, Vector2.UnitX, double.NaN).ShouldBe(Vector2.One);
            BallPredictor.DecayVelocity(Vector2.UnitX, double.PositiveInfinity).ShouldBe(Vector2.UnitX);
        }

        [Fact]
        public void 停止位置は速度を減衰率で割った距離だけ先で十分先の予測位置と一致する()
        {
            var predictor = Rolling(Vector2.Zero, new Vector2(2f, 1f), 6);

            var stop = predictor.PredictStopPosition().ShouldNotBeNull();
            var far = predictor.PredictPosition(60.0).ShouldNotBeNull();

            stop.X.ShouldBe(far.X, 1e-3f);
            stop.Y.ShouldBe(far.Y, 1e-3f);
            stop.X.ShouldBe(2f / (float)BallPredictor.DecayRate, 0.1f); // 真の軌道の停止位置 (2, 1) に近い
            stop.Y.ShouldBe(1f / (float)BallPredictor.DecayRate, 0.1f);
        }

        [Fact]
        public void 観測の間のサイクルは最新観測から経過した時間ぶん位置と速度を補間する()
        {
            var v0 = new Vector2(2f, 0f);
            var predictor = Rolling(Vector2.Zero, v0, 6);

            var at = predictor.PredictAt(0.34).ShouldNotBeNull();
            var truth = BallPredictor.Extrapolate(Vector2.Zero, v0, 0.34);

            at.X.ShouldBe(truth.X, 0.01f);
            at.Y.ShouldBe(0f, 1e-4f);
            predictor.VelocityAt(0.34).X.ShouldBeLessThan(predictor.Velocity.X);
            predictor.PredictAt(0.0).ShouldBe(predictor.LastPosition); // 最新観測より前は最新観測の位置
        }
    }

    public class 不連続な観測では履歴を捨てて新しい軌道とする
    {
        [Fact]
        public void キックオフでボールが中央へ戻されるような跳躍は履歴を捨てて静止から推定し直す()
        {
            var predictor = Rolling(new Vector2(5f, 5f), new Vector2(2f, 0f), 5);

            predictor.AddObservation(0.30, Vector2.Zero);

            predictor.SampleCount.ShouldBe(1);
            predictor.Velocity.ShouldBe(Vector2.Zero);
            predictor.LastPosition.ShouldBe(Vector2.Zero);
        }

        [Fact]
        public void サーバー時刻が巻き戻ったら履歴を捨てる()
        {
            var predictor = Rolling(Vector2.Zero, new Vector2(2f, 0f), 5);

            predictor.AddObservation(0.10, new Vector2(0.2f, 0f));

            predictor.SampleCount.ShouldBe(1);
            predictor.Velocity.ShouldBe(Vector2.Zero);
        }

        [Fact]
        public void 同じ時刻の観測は最新の観測を置き換える()
        {
            var predictor = new BallPredictor();
            predictor.AddObservation(1.0, new Vector2(1f, 0f));

            predictor.AddObservation(1.0, new Vector2(1.1f, 0f));

            predictor.SampleCount.ShouldBe(1);
            predictor.LastPosition.ShouldBe(new Vector2(1.1f, 0f));
        }

        [Fact]
        public void 非有限の観測は無視しResetで履歴を空にする()
        {
            var predictor = new BallPredictor();
            predictor.AddObservation(1.0, new Vector2(float.NaN, 0f));
            predictor.AddObservation(double.NaN, Vector2.Zero);
            predictor.HasEstimate.ShouldBeFalse();

            predictor.AddObservation(1.0, Vector2.Zero);
            predictor.Reset();

            predictor.HasEstimate.ShouldBeFalse();
            predictor.Velocity.ShouldBe(Vector2.Zero);
        }
    }
}
