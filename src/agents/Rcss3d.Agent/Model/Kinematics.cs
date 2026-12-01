using System.Numerics;

namespace Rcss3d.Agent.Model;

/// <summary>脚の左右。</summary>
public enum LegSide
{
    /// <summary>左脚（<c>llj1</c>〜<c>llj6</c>）。</summary>
    Left,

    /// <summary>右脚（<c>rlj1</c>〜<c>rlj6</c>）。</summary>
    Right,
}

/// <summary>脚の順運動学の結果。いずれも胴体座標系（x = 前, y = 左, z = 上）への同次変換（行ベクトル規約）。</summary>
/// <param name="AnkleToTorso">足首関節（<c>lj5</c>/<c>lj6</c> の交点）座標系 → 胴体座標系。</param>
/// <param name="FootToTorso">足リンク中心座標系 → 胴体座標系。</param>
public readonly record struct LegFrames(Matrix4x4 AnkleToTorso, Matrix4x4 FootToTorso)
{
    /// <summary>胴体基準の足首位置（m）。</summary>
    public Vector3 AnklePosition => AnkleToTorso.Translation;

    /// <summary>胴体基準の足リンク中心位置（m）。</summary>
    public Vector3 FootPosition => FootToTorso.Translation;
}

/// <summary>脚の逆運動学の結果。</summary>
/// <param name="Angles">関節名（知覚器名）→ 関節角（deg・内部表現・可動域でクランプ済み）。</param>
/// <param name="IsReachable">足首目標が脚の長さで届く距離か。</param>
/// <param name="ClampedJoints">可動域外のためクランプした関節名。</param>
public sealed record LegIKResult(IReadOnlyDictionary<string, double> Angles, bool IsReachable, IReadOnlyList<string> ClampedJoints)
{
    /// <summary>到達可能かつクランプなしで厳密に解けたか。</summary>
    public bool IsExact => IsReachable && ClampedJoints.Count == 0;
}

/// <summary>
/// NAO の順運動学（FK）と脚の解析的逆運動学（IK）（F-05）。座標系は FCP 準拠の胴体座標系（x = 前, y = 左, z = 上）で、
/// 関節角はすべて内部表現（<c>JointSymmetry</c> で対称補正済み）として扱い、ここで再反転はしない。
/// 変換行列は <c>System.Numerics</c> の行ベクトル規約（<c>Vector3.Transform(p, M)</c>）。
/// </summary>
public static class Kinematics
{
    /// <summary>左脚の関節名（股ヨーピッチ・股ロール・股ピッチ・膝・足首ピッチ・足首ロール）。</summary>
    public static readonly IReadOnlyList<string> LeftLegJoints = ["llj1", "llj2", "llj3", "llj4", "llj5", "llj6"];

    /// <summary>右脚の関節名（並びは <see cref="LeftLegJoints"/> と同じ）。</summary>
    public static readonly IReadOnlyList<string> RightLegJoints = ["rlj1", "rlj2", "rlj3", "rlj4", "rlj5", "rlj6"];

    /// <summary>1/√2（股ヨーピッチ関節の 45° 傾斜軸）。</summary>
    private const float InvSqrt2 = 0.70710678f;

    /// <summary>脚の関節名を返す。</summary>
    public static IReadOnlyList<string> LegJoints(LegSide side) => side == LegSide.Left ? LeftLegJoints : RightLegJoints;

    /// <summary>胴体基準の股関節中心（左右股関節の中点）。</summary>
    public static Vector3 HipCenter(RobotLinkParams links) => new((float)links.TorsoToHipX, 0f, (float)links.TorsoToHipZ);

    /// <summary>
    /// 首の関節角からカメラ（頭部）座標系 → 胴体座標系の変換を求める。<paramref name="hj1Deg"/> 正 = 左向き、
    /// <paramref name="hj2Deg"/> 正 = 上向き（FCP <c>nao*.xml</c> の <c>head1</c>/<c>head2</c> 軸を順方向に読み替えたもの）。
    /// </summary>
    public static Matrix4x4 CameraToTorso(RobotLinkParams links, double hj1Deg, double hj2Deg)
    {
        var neckToTorso = Joint(new Vector3(0f, 0f, (float)links.TorsoToNeckZ), Vector3.UnitZ, hj1Deg, Vector3.Zero);
        var headToNeck = Joint(
            new Vector3(0f, 0f, (float)links.NeckToHeadPitchZ),
            -Vector3.UnitY,
            hj2Deg,
            new Vector3(0f, 0f, -(float)links.HeadPitchToCameraZ));
        return headToNeck * neckToTorso;
    }

    /// <summary>
    /// 脚の順運動学。<paramref name="anglesDeg"/> は <see cref="LegJoints"/> の順の 6 関節角（deg・内部表現）。
    /// 軸とアンカーは FCP <c>nao*.xml</c>（x/y 入れ替え済み）に従い、右脚の <c>rlj2</c>/<c>rlj6</c> は内部表現なので軸を反転する。
    /// </summary>
    /// <exception cref="ArgumentException">関節角が 6 個でない。</exception>
    public static LegFrames LegToTorso(RobotLinkParams links, LegSide side, IReadOnlyList<double> anglesDeg)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(anglesDeg.Count, 6, nameof(anglesDeg));
        var left = side == LegSide.Left;
        var y = left ? 1f : -1f;
        var hip = new Vector3((float)links.TorsoToHipX, y * (float)links.HipOffsetY, (float)links.TorsoToHipZ);
        var yawPitchAxis = left ? new Vector3(0f, InvSqrt2, -InvSqrt2) : new Vector3(0f, InvSqrt2, InvSqrt2);
        var rollAxis = left ? Vector3.UnitX : -Vector3.UnitX;
        var pitchAxis = -Vector3.UnitY;

        var hip1 = Joint(hip, yawPitchAxis, anglesDeg[0], Vector3.Zero);
        var hip2 = Joint(Vector3.Zero, rollAxis, anglesDeg[1], Vector3.Zero) * hip1;
        var thigh = Joint(Vector3.Zero, pitchAxis, anglesDeg[2], Vector3.Zero) * hip2;
        var shank = Joint(new Vector3((float)links.UpperLegDepth, 0f, -(float)links.UpperLegHeight), pitchAxis, anglesDeg[3], Vector3.Zero) * thigh;
        var ankle = Joint(new Vector3(0f, 0f, -(float)links.LowerLegLength), pitchAxis, anglesDeg[4], Vector3.Zero) * shank;
        var foot = Joint(
            Vector3.Zero,
            rollAxis,
            anglesDeg[5],
            new Vector3(-(float)links.AnkleToFootX, 0f, -(float)links.AnkleToFootZ)) * ankle;
        return new LegFrames(ankle, foot);
    }

    /// <summary>
    /// 脚の解析的逆運動学（FCP <c>Inverse_Kinematics.leg</c> の <c>dynamic_pose = False</c> 版）。
    /// 足首目標位置（胴体基準）と足先 yaw から 6 関節角を求め、足先 pitch/roll は FCP と同じく足首関節へのバイアスとして加える。
    /// </summary>
    /// <param name="type">ロボットタイプ（リンク長・可動域）。</param>
    /// <param name="side">左右。</param>
    /// <param name="ankleRelTorso">足首関節の目標位置（m、胴体基準）。</param>
    /// <param name="footYawDeg">足先の yaw（deg、左回り正）。</param>
    /// <param name="footPitchDeg">足首ピッチのバイアス（deg）。</param>
    /// <param name="footRollDeg">足首ロールのバイアス（deg）。</param>
    public static LegIKResult SolveLegIK(
        RobotType type,
        LegSide side,
        Vector3 ankleRelTorso,
        double footYawDeg = 0.0,
        double footPitchDeg = 0.0,
        double footRollDeg = 0.0)
    {
        var links = type.Links;
        var sign = side == LegSide.Left ? -1.0 : 1.0;

        // 股関節中心基準 → 各脚の股関節基準へ平行移動し、足先 yaw を打ち消す向きに回す。
        var hip = HipCenter(links);
        var px = (double)ankleRelTorso.X - hip.X;
        var py = (double)ankleRelTorso.Y - hip.Y + sign * links.HipOffsetY;
        var pz = (double)ankleRelTorso.Z - hip.Z;
        var yaw = double.DegreesToRadians(footYawDeg);
        (px, py) = ((Math.Cos(yaw) * px) + (Math.Sin(yaw) * py), (-Math.Sin(yaw) * px) + (Math.Cos(yaw) * py));

        // 余弦定理で膝角と足首ピッチを求める。
        var upper = links.UpperLegLength;
        var lower = links.LowerLegLength;
        var rawDist = Math.Sqrt((px * px) + (py * py) + (pz * pz));
        var dist = Math.Max(rawDist, 1e-6); // 股関節と一致する目標での 0/0（NaN）を防ぐ
        var kneeExtra = Math.Atan(links.UpperLegDepth / links.UpperLegHeight);
        var knee = SafeAcos(((upper * upper) + (lower * lower) - (dist * dist)) / (2 * upper * lower)) + kneeExtra;
        var footAngle = SafeAcos(((lower * lower) + (dist * dist) - (upper * upper)) / (2 * lower * dist));
        var reachable = rawDist <= upper + lower && rawDist >= Math.Abs(upper - lower);

        var kneeAngle = Math.PI - knee;
        var footPitch = footAngle - Math.Atan2(px, Math.Sqrt((py * py) + (pz * pz)));
        var footRoll = Math.Atan(py / Math.Min(-0.05, pz)) * -sign; // z が -0.05 m より上では不安定になるため制限

        // 45° 傾斜したヨーピッチ軸を考慮して股関節 3 軸へ分解する。
        var m = Mat3.RotY(footPitch - kneeAngle)
            .Mul(Mat3.RotX(-sign * footRoll))
            .Mul(Mat3.RotZ(yaw))
            .Mul(Mat3.RotX(double.DegreesToRadians(-45.0 * sign)));
        var hipRoll = (Math.PI / 4) - (sign * Math.Asin(Math.Clamp(m[1, 2], -1.0, 1.0)));
        var hipPitch = -Math.Atan2(m[0, 2], m[2, 2]);
        var hipYaw = sign * Math.Atan2(m[1, 0], m[1, 1]);

        double[] values =
        [
            double.RadiansToDegrees(hipYaw),
            double.RadiansToDegrees(hipRoll),
            double.RadiansToDegrees(hipPitch),
            double.RadiansToDegrees(-kneeAngle),
            double.RadiansToDegrees(footPitch) - footPitchDeg,
            double.RadiansToDegrees(footRoll) - (footRollDeg * sign),
        ];

        var names = LegJoints(side);
        var angles = new Dictionary<string, double>();
        var clamped = new List<string>();
        for (var i = 0; i < names.Count; i++)
        {
            var value = values[i];
            if (type.FindJoint(names[i]) is { } joint)
            {
                var limited = joint.Clamp(value);
                if (limited != value)
                {
                    clamped.Add(names[i]);
                }
                value = limited;
            }
            angles[names[i]] = value;
        }
        return new LegIKResult(angles, reachable, clamped);
    }

    /// <summary>
    /// 1 関節分の子 → 親変換（行ベクトル規約）。FCP <c>Robot.update_pose</c> の
    /// 「親アンカーへ平行移動 → 軸回り回転 → 子アンカーの逆平行移動」を合成したもの。
    /// </summary>
    private static Matrix4x4 Joint(Vector3 parentAnchor, Vector3 axis, double angleDeg, Vector3 childAnchor) =>
        Matrix4x4.CreateTranslation(-childAnchor)
        * Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis), (float)double.DegreesToRadians(angleDeg))
        * Matrix4x4.CreateTranslation(parentAnchor);

    /// <summary>引数を [-1, 1] に制限した arccos。</summary>
    private static double SafeAcos(double value) => Math.Acos(Math.Clamp(value, -1.0, 1.0));

    /// <summary>IK 用の倍精度 3×3 回転行列（列ベクトル規約）。</summary>
    private readonly struct Mat3
    {
        /// <summary>行列要素（行優先）。</summary>
        private readonly double[,] _m;

        /// <summary>要素配列から作成する。</summary>
        private Mat3(double[,] m) => _m = m;

        /// <summary>要素 (<paramref name="row"/>, <paramref name="col"/>)。</summary>
        public double this[int row, int col] => _m[row, col];

        /// <summary>x 軸回りの回転。</summary>
        public static Mat3 RotX(double rad)
        {
            var (s, c) = Math.SinCos(rad);
            return new Mat3(new[,] { { 1, 0, 0 }, { 0, c, -s }, { 0, s, c } });
        }

        /// <summary>y 軸回りの回転。</summary>
        public static Mat3 RotY(double rad)
        {
            var (s, c) = Math.SinCos(rad);
            return new Mat3(new[,] { { c, 0, s }, { 0, 1, 0 }, { -s, 0, c } });
        }

        /// <summary>z 軸回りの回転。</summary>
        public static Mat3 RotZ(double rad)
        {
            var (s, c) = Math.SinCos(rad);
            return new Mat3(new[,] { { c, -s, 0 }, { s, c, 0 }, { 0, 0, 1 } });
        }

        /// <summary>行列積 <c>this × other</c>。</summary>
        public Mat3 Mul(Mat3 other)
        {
            var r = new double[3, 3];
            for (var i = 0; i < 3; i++)
            {
                for (var j = 0; j < 3; j++)
                {
                    r[i, j] = (_m[i, 0] * other._m[0, j]) + (_m[i, 1] * other._m[1, j]) + (_m[i, 2] * other._m[2, j]);
                }
            }
            return new Mat3(r);
        }
    }
}
