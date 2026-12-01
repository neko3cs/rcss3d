using System.Numerics;

namespace Rcss3d.Agent.Model;

/// <summary>
/// 自チーム基準のフィールド座標（自陣ゴールが −x、m）における胴体の推定姿勢（F-07）。
/// ロール・ピッチは <see cref="BodyModel.TorsoToLevel"/> で別途扱い、ここではヨーのみ保持する。
/// </summary>
/// <param name="Position">胴体原点の位置（m）。</param>
/// <param name="YawDeg">胴体の向き（deg、+x から反時計回り、(−180, 180]）。</param>
/// <param name="HasEstimate">推定値を持つか（未推定なら他の値は無意味）。</param>
/// <param name="Confidence">信頼度（0〜1）。</param>
public readonly record struct Pose3D(Vector3 Position, double YawDeg, bool HasEstimate, double Confidence)
{
    /// <summary>未推定の姿勢。</summary>
    public static Pose3D Unknown => new(Vector3.Zero, 0.0, false, 0.0);

    /// <summary>水平面上の位置（m）。</summary>
    public Vector2 Position2D => new(Position.X, Position.Y);

    /// <summary>水平化座標系（<see cref="BodyModel.TorsoToLevel"/> 適用後）のベクトルをフィールド座標へ変換する。</summary>
    public Vector3 LevelToField(Vector3 level)
    {
        var (s, c) = Math.SinCos(double.DegreesToRadians(YawDeg));
        return new Vector3(
            Position.X + (float)((c * level.X) - (s * level.Y)),
            Position.Y + (float)((s * level.X) + (c * level.Y)),
            Position.Z + level.Z);
    }

    /// <summary>フィールド座標を水平化座標系（胴体基準・向きは胴体のヨー）へ変換する（<see cref="LevelToField"/> の逆）。</summary>
    public Vector3 FieldToLevel(Vector3 field)
    {
        var (s, c) = Math.SinCos(double.DegreesToRadians(YawDeg));
        double dx = field.X - Position.X;
        double dy = field.Y - Position.Y;
        return new Vector3((float)((c * dx) + (s * dy)), (float)((-s * dx) + (c * dy)), field.Z - Position.Z);
    }

    /// <summary>角度を (−180, 180] に正規化する。</summary>
    public static double NormalizeDeg(double deg)
    {
        var r = Math.IEEERemainder(deg, 360.0);
        return r <= -180.0 ? r + 360.0 : r;
    }
}
