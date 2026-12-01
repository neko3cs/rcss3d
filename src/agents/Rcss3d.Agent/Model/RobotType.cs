using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Model;

/// <summary>ヒンジ関節の定義。可動範囲 <see cref="Min"/>/<see cref="Max"/> は deg・内部表現（対称補正済み）。</summary>
/// <param name="Perceptor">知覚器名（例: <c>laj1</c>）。</param>
/// <param name="Effector">エフェクタ名（例: <c>lae1</c>）。</param>
/// <param name="Min">可動範囲の下限（deg・内部表現）。</param>
/// <param name="Max">可動範囲の上限（deg・内部表現）。</param>
public sealed record JointInfo(string Perceptor, string Effector, double Min, double Max)
{
    /// <summary>サーバー表現の可動範囲（仕様 §1.4 の表）から関節を作成する。反転関節は範囲を符号反転して入れ替える。</summary>
    public static JointInfo FromServerRange(string perceptor, string effector, double serverMin, double serverMax) =>
        JointSymmetry.IsFlipped(perceptor)
            ? new JointInfo(perceptor, effector, -serverMax, -serverMin)
            : new JointInfo(perceptor, effector, serverMin, serverMax);

    /// <summary>角度（deg）を可動範囲内に丸める。</summary>
    public double Clamp(double degrees) => Math.Clamp(degrees, Min, Max);
}

/// <summary>ロボットタイプ固有のデータ（関節構成・可動範囲・beam 高さ）。アーキテクチャ §6-7 参照。</summary>
public sealed class RobotType
{
    /// <summary>サーバーの関節速度上限（rad/s。<c>$MaxAbsJointSpeed</c> = 351.77 deg/s）。</summary>
    public const double ServerMaxJointSpeedRadPerSec = 6.1395;

    /// <summary>知覚器名 → 関節定義の索引。</summary>
    private readonly Dictionary<string, JointInfo> _byPerceptor;

    /// <summary>ロボットタイプを作成する（生成は <see cref="Nao"/> 経由）。</summary>
    private RobotType(int typeId, IReadOnlyList<JointInfo> joints, double beamHeight)
    {
        TypeId = typeId;
        Joints = joints;
        BeamHeight = beamHeight;
        _byPerceptor = joints.ToDictionary(j => j.Perceptor);
    }

    /// <summary>NAO 異種タイプ番号（0〜4）。</summary>
    public int TypeId { get; }

    /// <summary>全関節の定義。</summary>
    public IReadOnlyList<JointInfo> Joints { get; }

    /// <summary>関節数。</summary>
    public int JointCount => Joints.Count;

    /// <summary>非公式 beam 時の推奨高さ（m、FCP <c>Robot.BEAM_HEIGHTS</c>）。</summary>
    public double BeamHeight { get; }

    /// <summary>知覚器名から関節を探す。存在しなければ <c>null</c>。</summary>
    public JointInfo? FindJoint(string perceptor) => _byPerceptor.GetValueOrDefault(perceptor);

    /// <summary>タイプ 0〜4 ごとの beam 高さ（m）。</summary>
    private static readonly double[] BeamHeights = [0.4, 0.43, 0.4, 0.46, 0.4];

    /// <summary>NAO 異種タイプ 0〜4 の関節表を作成する（タイプ 4 はつま先関節を追加）。</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="typeId"/> が 0〜4 の範囲外。</exception>
    public static RobotType Nao(int typeId = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(typeId);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(typeId, 4);

        List<JointInfo> joints =
        [
            JointInfo.FromServerRange("hj1", "he1", -120, 120),
            JointInfo.FromServerRange("hj2", "he2", -45, 45),
            JointInfo.FromServerRange("laj1", "lae1", -120, 120),
            JointInfo.FromServerRange("laj2", "lae2", -1, 95),
            JointInfo.FromServerRange("laj3", "lae3", -120, 120),
            JointInfo.FromServerRange("laj4", "lae4", -90, 1),
            JointInfo.FromServerRange("raj1", "rae1", -120, 120),
            JointInfo.FromServerRange("raj2", "rae2", -95, 1),
            JointInfo.FromServerRange("raj3", "rae3", -120, 120),
            JointInfo.FromServerRange("raj4", "rae4", -1, 90),
            JointInfo.FromServerRange("llj1", "lle1", -90, 1),
            JointInfo.FromServerRange("llj2", "lle2", -25, 45),
            JointInfo.FromServerRange("llj3", "lle3", -25, 100),
            JointInfo.FromServerRange("llj4", "lle4", -130, 1),
            JointInfo.FromServerRange("llj5", "lle5", -45, 75),
            JointInfo.FromServerRange("llj6", "lle6", -45, 25),
            JointInfo.FromServerRange("rlj1", "rle1", -90, 1),
            JointInfo.FromServerRange("rlj2", "rle2", -45, 25),
            JointInfo.FromServerRange("rlj3", "rle3", -25, 100),
            JointInfo.FromServerRange("rlj4", "rle4", -130, 1),
            JointInfo.FromServerRange("rlj5", "rle5", -45, 75),
            JointInfo.FromServerRange("rlj6", "rle6", -25, 45),
        ];
        if (typeId == 4)
        {
            joints.Add(JointInfo.FromServerRange("llj7", "lle7", -1, 70));
            joints.Add(JointInfo.FromServerRange("rlj7", "rle7", -1, 70));
        }
        return new RobotType(typeId, joints, BeamHeights[typeId]);
    }
}
