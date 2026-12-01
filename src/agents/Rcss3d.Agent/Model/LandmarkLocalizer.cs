using System.Numerics;
using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Model;

/// <summary>
/// フラッグ・ゴールポストの観測から自己位置を求める推定器（F-07）。各観測をカメラ → 胴体 → 水平化座標系へ変換し、
/// 既知のランドマーク座標との 2 次元剛体位置合わせ（最小二乗、2 点以上）で (x, y, yaw) を、高さの差の平均で z を求める。
/// ロール・ピッチは加速度（<see cref="BodyModel.TorsoToLevel"/>）で補正し、視覚の無いサイクルはジャイロでヨーを積分する。
/// 2 点の間隔が短い（ゴールポスト 2 本など）と距離ノイズでヨーが大きく暴れるため、前回推定があればヨーは前回値を保ち位置だけ補正する。
/// </summary>
public sealed class LandmarkLocalizer : ILocalizer
{
    /// <summary>2 点観測時の基本信頼度。</summary>
    public const double TwoLandmarkConfidence = 0.6;

    /// <summary>3 点以上観測時の基本信頼度。</summary>
    public const double MultiLandmarkConfidence = 0.9;

    /// <summary>残差による信頼度減衰の尺度（m）。</summary>
    public const double ResidualScale = 0.3;

    /// <summary>1 点観測（前回ヨーを流用）時の信頼度の上限。</summary>
    public const double SingleLandmarkConfidence = 0.4;

    /// <summary>
    /// 2 点観測からヨーを求めるのに必要な 2 点間の水平距離（m）。これ未満（例: 間隔 2.1 m のゴールポスト 2 本を 15 m 先から見る）では
    /// サーバーの距離ノイズが増幅されてヨーが数十〜百数十度ずれるため、前回推定があれば 2 点からヨーを求めない。
    /// </summary>
    public const double MinBaselineForYaw = 4.0;

    /// <summary>未観測時に信頼度が 1/e になる時間（s）。</summary>
    public const double ConfidenceTimeConstant = 5.0;

    /// <inheritdoc />
    public Pose3D EstimatePose(IReadOnlyList<VisionLandmark> landmarks, BodyModel body, TeamSide side, Pose3D previous)
    {
        var cameraToLevel = body.CameraToTorso * body.TorsoToLevel;
        var local = new List<Vector3>();
        var field = new List<Vector3>();
        var seen = new HashSet<string>();
        foreach (var landmark in landmarks)
        {
            // 同一フレーム内で同じ名前が重複したら最初の観測だけを使う（同一点の重複は剛体位置合わせを退化させる）。
            if (FieldLandmarks.Position(landmark.Name, side) is { } known && landmark.Position.Distance > 0 && seen.Add(landmark.Name))
            {
                local.Add(Vector3.Transform(landmark.Position.ToCartesian(), cameraToLevel));
                field.Add(known);
            }
        }

        if (previous.HasEstimate && (local.Count == 1 || (local.Count == 2 && HorizontalDistance(field[0], field[1]) < MinBaselineForYaw)))
        {
            // 1 点、または間隔の短い 2 点だけならヨーを前回（ジャイロ予測）値で固定して位置だけ更新する。
            return UpdatePositionOnly(local, field, previous);
        }
        if (local.Count >= 2)
        {
            return Register(local, field, previous);
        }
        return previous;
    }

    /// <summary>
    /// ヨーを <paramref name="previous"/> の値に固定し、各観測が示す胴体位置の平均で位置だけを更新する。
    /// 信頼度は <see cref="SingleLandmarkConfidence"/> と前回の信頼度の小さい方にする。
    /// </summary>
    private static Pose3D UpdatePositionOnly(List<Vector3> local, List<Vector3> field, Pose3D previous)
    {
        var heading = new Pose3D(Vector3.Zero, previous.YawDeg, true, 0.0);
        var sum = Vector3.Zero;
        for (var i = 0; i < local.Count; i++)
        {
            sum += field[i] - heading.LevelToField(local[i]);
        }
        return previous with
        {
            Position = sum / local.Count,
            Confidence = Math.Min(SingleLandmarkConfidence, previous.Confidence),
        };
    }

    /// <summary>2 点間の水平（x-y 平面上の）距離（m）。</summary>
    private static double HorizontalDistance(Vector3 a, Vector3 b) =>
        Vector2.Distance(new Vector2(a.X, a.Y), new Vector2(b.X, b.Y));

    /// <inheritdoc />
    public Pose3D Predict(Pose3D previous, BodyModel body, double elapsedSeconds)
    {
        if (!previous.HasEstimate || elapsedSeconds <= 0 || !double.IsFinite(elapsedSeconds))
        {
            return previous;
        }
        // サーバー GYR の z（deg/s）は胴体の鉛直軸回りで、反時計回りが正（フィールドのヨーと同じ向き）。
        return previous with
        {
            YawDeg = Pose3D.NormalizeDeg(previous.YawDeg + (body.Gyro.Z * elapsedSeconds)),
            Confidence = previous.Confidence * Math.Exp(-elapsedSeconds / ConfidenceTimeConstant),
        };
    }

    /// <summary>
    /// 水平化座標系の観測点 <paramref name="local"/> をフィールド座標 <paramref name="field"/> に重ねる 2 次元剛体変換を
    /// 最小二乗で求める（2 次元 Procrustes / Kabsch）。点が一致・縮退して向きが定まらなければ <paramref name="previous"/> を返す。
    /// </summary>
    private static Pose3D Register(List<Vector3> local, List<Vector3> field, Pose3D previous)
    {
        var n = local.Count;
        double lx = 0, ly = 0, fx = 0, fy = 0, dz = 0;
        for (var i = 0; i < n; i++)
        {
            lx += local[i].X;
            ly += local[i].Y;
            fx += field[i].X;
            fy += field[i].Y;
            dz += field[i].Z - local[i].Z;
        }
        lx /= n;
        ly /= n;
        fx /= n;
        fy /= n;
        dz /= n;

        double dot = 0, cross = 0;
        for (var i = 0; i < n; i++)
        {
            var ax = local[i].X - lx;
            var ay = local[i].Y - ly;
            var bx = field[i].X - fx;
            var by = field[i].Y - fy;
            dot += (ax * bx) + (ay * by);
            cross += (ax * by) - (ay * bx);
        }
        if ((dot * dot) + (cross * cross) < 1e-12)
        {
            return previous;
        }
        var yaw = Math.Atan2(cross, dot);
        var (s, c) = Math.SinCos(yaw);
        var x = fx - ((c * lx) - (s * ly));
        var y = fy - ((s * lx) + (c * ly));

        double squared = 0;
        for (var i = 0; i < n; i++)
        {
            var ex = x + (c * local[i].X) - (s * local[i].Y) - field[i].X;
            var ey = y + (s * local[i].X) + (c * local[i].Y) - field[i].Y;
            squared += (ex * ex) + (ey * ey);
        }
        var rms = Math.Sqrt(squared / n);
        var baseConfidence = n >= 3 ? MultiLandmarkConfidence : TwoLandmarkConfidence;
        return new Pose3D(
            new Vector3((float)x, (float)y, (float)dz),
            Pose3D.NormalizeDeg(double.RadiansToDegrees(yaw)),
            true,
            baseConfidence * Math.Exp(-rms / ResidualScale));
    }
}
