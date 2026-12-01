namespace Rcss3d.Agent.Communication;

/// <summary>
/// 左右対称性の補正（仕様 §1.4.1）。これらの関節は鏡像側と逆向きの軸で回転するため、知覚器・エフェクタの両方で
/// 符号を反転する（FCP <c>Robot.FIX_PERCEPTOR_SET</c>）。通信境界以外からは使わないこと。
/// </summary>
public static class JointSymmetry
{
    /// <summary>符号反転が必要な関節の知覚器名。</summary>
    private static readonly HashSet<string> FlippedPerceptors = ["rlj2", "rlj6", "raj2", "laj3", "laj4"];

    /// <summary>符号反転が必要な関節か。</summary>
    public static bool IsFlipped(string perceptor) => FlippedPerceptors.Contains(perceptor);

    /// <summary>サーバー表現と内部表現を相互変換する（自己逆変換）。</summary>
    public static double Apply(string perceptor, double value) => IsFlipped(perceptor) ? -value : value;
}
