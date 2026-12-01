using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Model;

/// <summary>自己位置推定器（F-07、アーキテクチャ §3 の <c>ILocalizer</c>）。</summary>
public interface ILocalizer
{
    /// <summary>
    /// 固定ランドマークの観測から自チーム基準の胴体姿勢を推定する。推定に足りなければ <paramref name="previous"/> を返す。
    /// </summary>
    /// <param name="landmarks">このサイクルで観測したフラッグ・ゴールポスト（カメラ基準の極座標）。</param>
    /// <param name="body">身体モデル（カメラ → 胴体変換と胴体の傾き）。</param>
    /// <param name="side">自チームのサイド（ランドマーク座標の反転に使う）。</param>
    /// <param name="previous">前回（予測済み）の姿勢。</param>
    Pose3D EstimatePose(IReadOnlyList<VisionLandmark> landmarks, BodyModel body, TeamSide side, Pose3D previous);

    /// <summary>視覚の無いサイクルの姿勢を予測する（ジャイロ積分によるヨー補間と信頼度の減衰）。</summary>
    /// <param name="previous">前回の姿勢。</param>
    /// <param name="body">身体モデル（ジャイロ）。</param>
    /// <param name="elapsedSeconds">前回からの経過時間（s）。</param>
    Pose3D Predict(Pose3D previous, BodyModel body, double elapsedSeconds);
}
