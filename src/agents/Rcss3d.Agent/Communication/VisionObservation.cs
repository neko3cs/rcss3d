using System.Numerics;

namespace Rcss3d.Agent.Communication;

/// <summary>カメラ（頭部）基準の極座標 <c>(pol d h v)</c>（仕様 §1.3.2）。</summary>
/// <param name="Distance">距離（m）。</param>
/// <param name="HorizontalDeg">水平角（deg、左が正）。</param>
/// <param name="VerticalDeg">垂直角（deg、上が正）。</param>
public readonly record struct PolarCoord(double Distance, double HorizontalDeg, double VerticalDeg)
{
    /// <summary>
    /// カメラ座標系（x = 前, y = 左, z = 上）の直交座標へ変換する（FCP <c>Math_Ops.deg_sph2cart</c>）。
    /// </summary>
    public Vector3 ToCartesian()
    {
        var h = double.DegreesToRadians(HorizontalDeg);
        var v = double.DegreesToRadians(VerticalDeg);
        return new Vector3(
            (float)(Distance * Math.Cos(v) * Math.Cos(h)),
            (float)(Distance * Math.Cos(v) * Math.Sin(h)),
            (float)(Distance * Math.Sin(v)));
    }

    /// <summary>カメラ座標系の直交座標から極座標を作る（<see cref="ToCartesian"/> の逆変換）。</summary>
    public static PolarCoord FromCartesian(Vector3 p)
    {
        var horizontal = Math.Sqrt((double)p.X * p.X + (double)p.Y * p.Y);
        return new PolarCoord(
            p.Length(),
            double.RadiansToDegrees(Math.Atan2(p.Y, p.X)),
            double.RadiansToDegrees(Math.Atan2(p.Z, horizontal)));
    }
}

/// <summary>固定ランドマーク（コーナーフラッグ・ゴールポスト）の観測。</summary>
/// <param name="Name">サーバー絶対座標の名前（<c>F1L</c> / <c>G2R</c> など）。</param>
/// <param name="Position">カメラ基準の極座標。</param>
public sealed record VisionLandmark(string Name, PolarCoord Position);

/// <summary>視野で切り取られたフィールドラインの観測。</summary>
/// <param name="Start">始点（カメラ基準の極座標）。</param>
/// <param name="End">終点（カメラ基準の極座標）。</param>
public sealed record VisionLine(PolarCoord Start, PolarCoord End);

/// <summary>他選手の観測。見えている部位だけを含む。</summary>
/// <param name="Team">チーム名（欠落時は <c>null</c>）。</param>
/// <param name="Id">背番号（欠落時は <c>null</c>）。</param>
/// <param name="BodyParts">部位名（<c>head</c> / <c>rlowerarm</c> / <c>llowerarm</c> / <c>rfoot</c> / <c>lfoot</c>）→ カメラ基準の極座標。</param>
public sealed record VisionPlayer(string? Team, int? Id, IReadOnlyDictionary<string, PolarCoord> BodyParts);

/// <summary>1 回の <c>See</c> で得た構造化済みの視覚情報。座標はすべてカメラ基準。</summary>
public sealed class VisionObservation
{
    /// <summary>コーナーフラッグの名前。</summary>
    public static readonly IReadOnlySet<string> FlagNames = new HashSet<string> { "F1L", "F2L", "F1R", "F2R" };

    /// <summary>ゴールポストの名前。</summary>
    public static readonly IReadOnlySet<string> GoalPostNames = new HashSet<string> { "G1L", "G2L", "G1R", "G2R" };

    /// <summary>ボールの極座標。見えていなければ <c>null</c>。</summary>
    public PolarCoord? Ball { get; init; }

    /// <summary>観測したフラッグ・ゴールポスト。</summary>
    public IReadOnlyList<VisionLandmark> Landmarks { get; init; } = [];

    /// <summary>観測したフィールドライン。</summary>
    public IReadOnlyList<VisionLine> Lines { get; init; } = [];

    /// <summary>観測した他選手。</summary>
    public IReadOnlyList<VisionPlayer> Players { get; init; } = [];
}
