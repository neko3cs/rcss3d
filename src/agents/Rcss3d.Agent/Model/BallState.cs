using System.Numerics;

namespace Rcss3d.Agent.Model;

/// <summary>
/// ボールの推定状態（F-06・F-08）。<see cref="WorldModel"/> が毎サイクル更新し、未観測の間は信頼度を減衰させる。
/// 視覚の無いサイクル（60ms 周期の間の 20ms × 2）は <see cref="BallPredictor"/> で位置を補間する。
/// </summary>
public sealed record BallState
{
    /// <summary>一度も観測していない（または失効した）状態。</summary>
    public static BallState Unknown { get; } = new();

    /// <summary>有効な推定値を持つか（失効すると <c>false</c>）。</summary>
    public bool IsKnown { get; init; }

    /// <summary>直近の <c>See</c> でボールが見えていたか。</summary>
    public bool IsVisible { get; init; }

    /// <summary>最終観測時のカメラ座標系の位置（m、x = 前, y = 左, z = 上）。</summary>
    public Vector3 CameraPosition { get; init; }

    /// <summary>最終観測時の胴体座標系の位置（m）。</summary>
    public Vector3 TorsoPosition { get; init; }

    /// <summary>最終観測時の自チーム基準のフィールド座標（m）。自己位置が未推定なら <c>null</c>。</summary>
    public Vector3? FieldPosition { get; init; }

    /// <summary>最終観測時のサーバー時刻（s）。未観測なら <c>null</c>。</summary>
    public double? LastSeenTime { get; init; }

    /// <summary>信頼度（0〜1、観測直後が 1 で時間とともに減衰）。</summary>
    public double Confidence { get; init; }

    /// <summary>現在のサーバー時刻における推定速度（m/s、自チーム基準・減衰後）。推定できなければ 0。</summary>
    public Vector2 Velocity { get; init; }

    /// <summary>現在のサーバー時刻へ補間した水平位置（m、自チーム基準）。フィールド座標が無ければ <c>null</c>。</summary>
    public Vector2? EstimatedPosition { get; init; }

    /// <summary>ボールが転がっているとみなせるか（速さが <see cref="BallPredictor.MinSpeed"/> 以上）。</summary>
    public bool IsMoving => Velocity.Length() >= BallPredictor.MinSpeed;

    /// <summary>現在から <paramref name="secondsAhead"/> 秒後の水平位置を予測する。<see cref="EstimatedPosition"/> が無ければ <c>null</c>。</summary>
    public Vector2? PredictPosition(double secondsAhead) =>
        EstimatedPosition is { } p ? BallPredictor.Extrapolate(p, Velocity, secondsAhead) : null;

    /// <summary>ボールが止まる水平位置を予測する。<see cref="EstimatedPosition"/> が無ければ <c>null</c>。</summary>
    public Vector2? PredictStopPosition() =>
        EstimatedPosition is { } p ? BallPredictor.StopPosition(p, Velocity) : null;

    /// <summary>現在から、ボールが直線 <c>x = </c><paramref name="targetX"/> を横切る時刻と y 座標を予測する。<see cref="EstimatedPosition"/> が無い・届かなければ <c>null</c>。</summary>
    /// <param name="targetX">横切りを調べる直線の x（m）。</param>
    public LineCrossing? PredictXCrossing(double targetX) =>
        EstimatedPosition is { } p ? BallPredictor.PredictXCrossing(p, Velocity, targetX) : null;
}
