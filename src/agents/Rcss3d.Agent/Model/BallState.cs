using System.Numerics;

namespace Rcss3d.Agent.Model;

/// <summary>ボールの推定状態（F-06）。<see cref="WorldModel"/> が毎サイクル更新し、未観測の間は信頼度を減衰させる。</summary>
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

    /// <summary>自チーム基準のフィールド座標（m）。自己位置が未推定なら <c>null</c>。</summary>
    public Vector3? FieldPosition { get; init; }

    /// <summary>最終観測時のサーバー時刻（s）。未観測なら <c>null</c>。</summary>
    public double? LastSeenTime { get; init; }

    /// <summary>信頼度（0〜1、観測直後が 1 で時間とともに減衰）。</summary>
    public double Confidence { get; init; }
}
