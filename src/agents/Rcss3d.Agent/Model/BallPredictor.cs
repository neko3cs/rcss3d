using System.Numerics;

namespace Rcss3d.Agent.Model;

/// <summary>ボールが直線 <c>x = 定数</c> を横切る予測（GK のシュート予測に使う）。</summary>
/// <param name="TimeSeconds">横切るまでの時間（s、基準時刻から）。</param>
/// <param name="Y">横切る点の y 座標（m）。</param>
public readonly record struct LineCrossing(double TimeSeconds, double Y);

/// <summary>
/// ボール軌道予測（F-08）。直近の観測（サーバー時刻とフィールド座標）から最小二乗で速度を推定し、
/// 転がり抵抗による速度の指数減衰（FCP <c>ball_predictor.cpp</c> の抵抗 <c>a = k1·v² + k2·v</c> の線形項 <c>k2 = −1</c>）で
/// 将来位置と停止位置を予測する。予測から大きく外れた観測（キックオフ時のボール再配置・自己位置の飛びなど）は
/// 履歴を捨てて新しい軌道として扱う。座標は自チーム基準のフィールド座標（m）。
/// </summary>
public sealed class BallPredictor
{
    /// <summary>転がり抵抗による速度の減衰率（1/s）。速度は <c>v(t) = v0·exp(−DecayRate·t)</c>、停止までの移動距離は <c>v0 / DecayRate</c>。</summary>
    public const double DecayRate = 1.0;

    /// <summary>速度推定に使う観測履歴の時間幅（s）。視覚 60ms 周期で 5〜6 回分。</summary>
    public const double HistorySeconds = 0.35;

    /// <summary>保持する観測の最大数。</summary>
    public const int MaxSamples = 8;

    /// <summary>速度を推定するのに必要な観測の最小時間幅（s）。これ未満は静止とみなす。</summary>
    public const double MinFitSpanSeconds = 0.05;

    /// <summary>ボール速度の上限（m/s）。推定値はこの大きさに制限し、跳躍判定にも使う。</summary>
    public const double MaxBallSpeed = 15.0;

    /// <summary>予測位置からのずれの許容量（m、視覚ノイズ分）。これに <see cref="MaxBallSpeed"/> × 経過時間を加えた距離を超えると跳躍とみなす。</summary>
    public const double JumpTolerance = 0.3;

    /// <summary>この速さ（m/s）未満は視覚ノイズとみなし静止扱いにする。</summary>
    public const double MinSpeed = 0.1;

    /// <summary>同時刻とみなす時刻差（s）。</summary>
    private const double TimeEpsilon = 1e-6;

    /// <summary>観測履歴（古い順）。</summary>
    private readonly List<(double Time, Vector2 Position)> _samples = [];

    /// <summary>最新観測時点の推定速度（m/s）。観測が無い・静止なら 0。</summary>
    public Vector2 Velocity { get; private set; }

    /// <summary>観測を 1 つ以上持ち、予測できるか。</summary>
    public bool HasEstimate => _samples.Count > 0;

    /// <summary>最新観測の位置（m）。観測が無ければ <c>null</c>。</summary>
    public Vector2? LastPosition => _samples.Count > 0 ? _samples[^1].Position : null;

    /// <summary>最新観測のサーバー時刻（s）。観測が無ければ <c>null</c>。</summary>
    public double? LastTime => _samples.Count > 0 ? _samples[^1].Time : null;

    /// <summary>観測履歴の数（テスト・診断用）。</summary>
    public int SampleCount => _samples.Count;

    /// <summary>
    /// 観測を追加して速度を推定し直す。時刻が巻き戻った観測や予測から跳躍した観測は履歴を捨てて新たに始め、
    /// 同時刻の観測は最新の観測を置き換える。非有限値の観測は無視する。
    /// </summary>
    /// <param name="time">観測時のサーバー時刻（s）。</param>
    /// <param name="position">観測したボール位置（m）。</param>
    public void AddObservation(double time, Vector2 position)
    {
        if (!double.IsFinite(time) || !float.IsFinite(position.X) || !float.IsFinite(position.Y))
        {
            return;
        }
        if (_samples.Count > 0)
        {
            var (lastTime, _) = _samples[^1];
            var dt = time - lastTime;
            if (dt < -TimeEpsilon)
            {
                Reset();
            }
            else if (dt <= TimeEpsilon)
            {
                _samples.RemoveAt(_samples.Count - 1);
            }
            else if (Vector2.Distance(PredictAt(time)!.Value, position) > (MaxBallSpeed * dt) + JumpTolerance)
            {
                Reset();
            }
        }

        _samples.Add((time, position));
        _samples.RemoveAll(s => time - s.Time > HistorySeconds);
        if (_samples.Count > MaxSamples)
        {
            _samples.RemoveRange(0, _samples.Count - MaxSamples);
        }
        Velocity = EstimateVelocity();
    }

    /// <summary>観測履歴と速度を破棄する。</summary>
    public void Reset()
    {
        _samples.Clear();
        Velocity = Vector2.Zero;
    }

    /// <summary>サーバー時刻 <paramref name="time"/> のボール位置を予測する（最新観測より前の時刻は最新観測の位置）。観測が無ければ <c>null</c>。</summary>
    public Vector2? PredictAt(double time) =>
        _samples.Count > 0 ? Extrapolate(_samples[^1].Position, Velocity, time - _samples[^1].Time) : null;

    /// <summary>サーバー時刻 <paramref name="time"/> のボール速度（m/s）を予測する（減衰後）。観測が無ければ 0。</summary>
    public Vector2 VelocityAt(double time) =>
        _samples.Count > 0 ? DecayVelocity(Velocity, time - _samples[^1].Time) : Vector2.Zero;

    /// <summary>最新観測から <paramref name="secondsAhead"/> 秒後のボール位置を予測する。観測が無ければ <c>null</c>。</summary>
    public Vector2? PredictPosition(double secondsAhead) =>
        _samples.Count > 0 ? Extrapolate(_samples[^1].Position, Velocity, secondsAhead) : null;

    /// <summary>ボールが止まる位置を予測する。観測が無ければ <c>null</c>。</summary>
    public Vector2? PredictStopPosition() =>
        _samples.Count > 0 ? StopPosition(_samples[^1].Position, Velocity) : null;

    /// <summary>
    /// 位置 <paramref name="position"/>・速度 <paramref name="velocity"/> のボールの <paramref name="seconds"/> 秒後の位置
    /// （<c>p + v·(1 − e^(−k·t)) / k</c>）。負・非有限の時間は 0 とみなす。
    /// </summary>
    public static Vector2 Extrapolate(Vector2 position, Vector2 velocity, double seconds)
    {
        var t = double.IsFinite(seconds) ? Math.Max(0.0, seconds) : 0.0;
        return position + (velocity * (float)((1.0 - Math.Exp(-DecayRate * t)) / DecayRate));
    }

    /// <summary>速度 <paramref name="velocity"/> を <paramref name="seconds"/> 秒ぶん減衰させる。負・非有限の時間は 0 とみなす。</summary>
    public static Vector2 DecayVelocity(Vector2 velocity, double seconds)
    {
        var t = double.IsFinite(seconds) ? Math.Max(0.0, seconds) : 0.0;
        return velocity * (float)Math.Exp(-DecayRate * t);
    }

    /// <summary>位置 <paramref name="position"/>・速度 <paramref name="velocity"/> のボールが止まる位置（<c>p + v / k</c>）。</summary>
    public static Vector2 StopPosition(Vector2 position, Vector2 velocity) => position + (velocity / (float)DecayRate);

    /// <summary>最新観測の位置・速度から、ボールが直線 <c>x = </c><paramref name="targetX"/> を横切る時刻と y 座標を予測する。観測が無ければ <c>null</c>。</summary>
    /// <param name="targetX">横切りを調べる直線の x（m）。</param>
    public LineCrossing? PredictXCrossing(double targetX) =>
        _samples.Count > 0 ? PredictXCrossing(_samples[^1].Position, Velocity, targetX) : null;

    /// <summary>
    /// 指数減衰軌道 <c>p(t) = p + v·(1 − e^(−k·t)) / k</c> が直線 <c>x = </c><paramref name="targetX"/> を横切る時刻と y 座標を解析的に求める。
    /// 非有限値・x 方向に静止・逆方向・停止位置が直線に届かない場合は <c>null</c>、すでに直線上なら時刻 0 を返す。
    /// </summary>
    /// <param name="position">現在のボール位置（m）。</param>
    /// <param name="velocity">現在のボール速度（m/s）。</param>
    /// <param name="targetX">横切りを調べる直線の x（m）。</param>
    public static LineCrossing? PredictXCrossing(Vector2 position, Vector2 velocity, double targetX)
    {
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(velocity.X) || !float.IsFinite(velocity.Y) || !double.IsFinite(targetX))
        {
            return null;
        }
        var dx = targetX - position.X;
        if (Math.Abs(dx) <= 1e-6)
        {
            return new LineCrossing(0.0, position.Y);
        }
        if (Math.Abs(velocity.X) < 1e-6)
        {
            return null;
        }
        // x(t) = x0 + vx·(1 − e^(−k·t)) / k = targetX ⇔ 1 − e^(−k·t) = s。s ∈ (0, 1) のときだけ有限時間で届く。
        var s = DecayRate * dx / velocity.X;
        if (s <= 0.0 || s >= 1.0)
        {
            return null;
        }
        var t = -Math.Log(1.0 - s) / DecayRate;
        var y = position.Y + (velocity.Y * dx / velocity.X);
        return new LineCrossing(t, y);
    }

    /// <summary>
    /// 履歴の最小二乗直線の傾き（履歴の平均時刻における速度）を最新観測時刻まで減衰させて返す。
    /// 観測の時間幅が足りない、または <see cref="MinSpeed"/> 未満なら 0、<see cref="MaxBallSpeed"/> を超えればその大きさに制限する。
    /// </summary>
    private Vector2 EstimateVelocity()
    {
        if (_samples.Count < 2 || _samples[^1].Time - _samples[0].Time < MinFitSpanSeconds)
        {
            return Vector2.Zero;
        }
        double meanT = 0, meanX = 0, meanY = 0;
        foreach (var (t, p) in _samples)
        {
            meanT += t;
            meanX += p.X;
            meanY += p.Y;
        }
        meanT /= _samples.Count;
        meanX /= _samples.Count;
        meanY /= _samples.Count;
        double stt = 0, stx = 0, sty = 0;
        foreach (var (t, p) in _samples)
        {
            var dt = t - meanT;
            stt += dt * dt;
            stx += dt * (p.X - meanX);
            sty += dt * (p.Y - meanY);
        }
        var slope = new Vector2((float)(stx / stt), (float)(sty / stt));
        var velocity = DecayVelocity(slope, _samples[^1].Time - meanT);
        var speed = velocity.Length();
        if (speed < MinSpeed)
        {
            return Vector2.Zero;
        }
        return speed > MaxBallSpeed ? velocity * (float)(MaxBallSpeed / speed) : velocity;
    }
}
