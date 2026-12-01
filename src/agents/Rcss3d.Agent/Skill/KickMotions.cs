namespace Rcss3d.Agent.Skill;

/// <summary>
/// キックのキーフレームモーション集（F-12 のキック）。本体の「踏み込み（Lean）」「蹴り出し（Kick）」は FCPCodebase の
/// <c>behaviors/slot/r{type}/Kick_Motion.xml</c> 由来で、FCP の角度は対称補正済み（内部表現と一致）のため反転しない。
/// FCP は自身の歩行の中腰姿勢から直接蹴るが、本エージェントの歩行とは姿勢が異なるため、前後に中腰の準備姿勢と
/// 蹴り足の引き戻し・立位復帰のスロットを足して転倒しにくくしている。
/// </summary>
public static class KickMotions
{
    /// <summary>準備（中腰）姿勢へ移行する時間（s）。歩行の遊脚を着地させて両足支持にする。</summary>
    public const double PrepareTime = 0.25;

    /// <summary>蹴り足を中腰の位置へ引き戻す時間（s）。</summary>
    public const double RetractTime = 0.25;

    /// <summary>中腰姿勢へ戻って揺れを収める時間（s）。</summary>
    public const double RecoverTime = 0.30;

    /// <summary>最終姿勢を保持する時間（s）。転倒判定と歩行再開の前に姿勢を安定させる。</summary>
    public const double FinalHoldTime = 0.20;

    /// <summary>
    /// 右足で前方へ蹴るスロット列を返す（<see cref="KeyframeSkill"/> で再生し、完了まで中断しない）。
    /// 全スロットの角度は deg・内部表現で、タイプ 0〜4 の可動域内に収まる。
    /// </summary>
    /// <param name="robotType">NAO 異種タイプ（0〜4）。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="robotType"/> が 0〜4 の範囲外。</exception>
    public static IReadOnlyList<KeyframeSlot> BasicKick(int robotType)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(robotType);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(robotType, 4);

        var stance = StancePose(robotType);
        var (lean, kick) = FcpKick(robotType);

        // 蹴り出し後は支持脚を伸ばしたまま蹴り足だけを先に畳み、両足支持に戻してから中腰へ落とす。
        var retract = new Dictionary<string, double>
        {
            ["rlj1"] = 0.0, ["rlj2"] = 0.0,
            ["rlj3"] = 40.0, ["rlj4"] = -80.0, ["rlj5"] = 40.0,
            ["llj3"] = 20.0, ["llj4"] = -40.0, ["llj5"] = 20.0,
            ["raj2"] = stance["raj2"],
        };
        return
        [
            new KeyframeSlot(PrepareTime, stance),
            lean,
            kick,
            new KeyframeSlot(RetractTime, retract),
            new KeyframeSlot(RecoverTime, stance),
            new KeyframeSlot(FinalHoldTime, stance),
        ];
    }

    /// <summary>
    /// 両足支持の中腰姿勢（脚・腕・つま先の全関節、首は含めない）。歩行の基準姿勢（脚長の約 80% の中腰）に近い
    /// 股関節・膝・足首ピッチにして、歩行からの移行で胴体が大きく揺れないようにする。
    /// </summary>
    /// <param name="robotType">NAO 異種タイプ（0〜4）。タイプ 4 のみつま先関節を含める。</param>
    internal static Dictionary<string, double> StancePose(int robotType)
    {
        var pose = new Dictionary<string, double>
        {
            ["llj1"] = 0.0, ["rlj1"] = 0.0,
            ["llj2"] = 0.0, ["rlj2"] = 0.0,
            ["llj3"] = 30.0, ["rlj3"] = 30.0,
            ["llj4"] = -65.0, ["rlj4"] = -65.0,
            ["llj5"] = 35.0, ["rlj5"] = 35.0,
            ["llj6"] = 0.0, ["rlj6"] = 0.0,
            ["laj1"] = -80.0, ["raj1"] = -80.0,
            ["laj2"] = 15.0, ["raj2"] = 15.0,
            ["laj3"] = 90.0, ["raj3"] = 90.0,
            ["laj4"] = 15.0, ["raj4"] = 15.0,
        };
        if (robotType == 4)
        {
            pose["llj7"] = pose["rlj7"] = 0.0;
        }
        return pose;
    }

    /// <summary>FCP <c>Kick_Motion.xml</c> の踏み込み・蹴り出しスロットをタイプ別に作る（FCP 関節 ID → 知覚器名）。</summary>
    private static (KeyframeSlot Lean, KeyframeSlot Kick) FcpKick(int robotType)
    {
        // 共通値は r0。差分: r1/r2/r3 は踏み込みの右足首ピッチ、r3 は蹴り出しで右肩ロールを開く、
        // r4 は踏み込みが短く深く（左股関節ピッチは前姿勢を維持）、蹴り出しで右股関節を大きく振り上げる。
        var lean = new Dictionary<string, double>
        {
            [Id(5)] = robotType == 4 ? -5.0 : -10.0,
            [Id(7)] = 65.0,
            [Id(8)] = robotType == 4 ? -70.0 : -60.0,
            [Id(9)] = robotType == 4 ? -130.0 : -115.0,
            [Id(10)] = 60.0,
            [Id(11)] = robotType switch { 1 => 0.0, 2 => 25.0, 3 => -5.0, 4 => 30.0, _ => 10.0 },
        };
        if (robotType != 4)
        {
            lean[Id(6)] = 40.0;
        }

        var kick = new Dictionary<string, double>
        {
            [Id(3)] = -45.0,
            [Id(6)] = -25.0,
            [Id(7)] = robotType == 4 ? 100.0 : 80.0,
            [Id(8)] = 0.0,
            [Id(9)] = 0.0,
            [Id(10)] = 30.0,
        };
        if (robotType == 3)
        {
            kick[Id(17)] = 40.0;
        }
        if (robotType == 4)
        {
            kick[Id(11)] = 25.0;
        }

        return (
            new KeyframeSlot(robotType == 4 ? 0.18 : 0.22, lean),
            new KeyframeSlot(robotType == 4 ? 0.10 : 0.12, kick));
    }

    /// <summary>FCP の関節 ID（<c>Robot.MAP_PERCEPTOR_TO_INDEX</c>）を知覚器名へ変換する。</summary>
    private static string Id(int fcpIndex) => GetUpMotions.FcpJointOrder[fcpIndex];
}
