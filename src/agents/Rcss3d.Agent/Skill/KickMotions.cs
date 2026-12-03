using Rcss3d.Agent.Model;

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
    /// <param name="parameters">キックのパラメータ。<c>null</c> ならタイプ別の既定値（<see cref="KickParameters.ForRobotType"/>）。</param>
    public static IReadOnlyList<KeyframeSlot> BasicKick(int robotType, KickParameters? parameters = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(robotType);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(robotType, 4);

        var p = parameters ?? KickParameters.ForRobotType(robotType);
        var stance = StancePose(robotType);
        var (lean, kick) = FcpKick(robotType, p);

        // 蹴り出し後は支持脚を伸ばしたまま蹴り足だけを先に畳み、両足支持に戻してから中腰へ落とす。
        var retract = new Dictionary<string, double>
        {
            ["rlj1"] = 0.0, ["rlj2"] = 0.0,
            ["rlj3"] = p.RetractHipPitchDeg, ["rlj4"] = p.RetractKneeDeg, ["rlj5"] = p.RetractAnklePitchDeg,
            ["llj3"] = 20.0, ["llj4"] = -40.0, ["llj5"] = 20.0,
            ["raj2"] = stance["raj2"],
        };
        return
        [
            new KeyframeSlot(p.PrepareTime, stance),
            lean,
            kick,
            new KeyframeSlot(p.RetractTime, retract),
            new KeyframeSlot(p.RecoverTime, stance),
            new KeyframeSlot(p.FinalHoldTime, stance),
        ];
    }

    /// <summary>
    /// <paramref name="kind"/> のキックのスロット列を返す。<see cref="KickKind.Basic"/> は <see cref="BasicKick"/> と同一で、
    /// それ以外は同じ <see cref="KickParameters"/>（CMA-ES の最適化対象）から導出するため、基本キックの調整が全種類に反映される。
    /// </summary>
    /// <param name="kind">キックの種類。</param>
    /// <param name="robotType">NAO 異種タイプ（0〜4）。</param>
    /// <param name="parameters">基準のキックパラメータ。<c>null</c> ならタイプ別の既定値。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="robotType"/> が 0〜4 の範囲外、または未定義の <paramref name="kind"/>。</exception>
    public static IReadOnlyList<KeyframeSlot> Create(KickKind kind, int robotType, KickParameters? parameters = null) => kind switch
    {
        KickKind.Basic => BasicKick(robotType, parameters),
        KickKind.PowerShot => PowerShot(robotType, parameters),
        KickKind.Pass => Pass(robotType, parameters),
        KickKind.SideLeft => SideKickLeft(robotType, parameters),
        KickKind.SideRight => SideKickRight(robotType, parameters),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kick kind."),
    };

    /// <summary>
    /// 右足の強いシュート。<see cref="BasicKick"/> より踏み込み（後方への引き）を深く長く取り（股関節を引き、膝を深く曲げる）、
    /// 蹴り出しを速く高く振り抜く。角度はタイプの可動域へクランプする。
    /// </summary>
    /// <param name="robotType">NAO 異種タイプ（0〜4）。</param>
    /// <param name="parameters">基準のキックパラメータ。<c>null</c> ならタイプ別の既定値。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="robotType"/> が 0〜4 の範囲外。</exception>
    public static IReadOnlyList<KeyframeSlot> PowerShot(int robotType, KickParameters? parameters = null)
    {
        var p = BaseParameters(robotType, parameters);
        return ClampToRange(robotType, BasicKick(robotType, p with
        {
            LeanTime = p.LeanTime * 1.3,
            LeanKickHipPitchDeg = p.LeanKickHipPitchDeg - 15.0,
            LeanKickKneeDeg = p.LeanKickKneeDeg - 10.0,
            SwingTime = p.SwingTime * 0.85,
            SwingHipPitchDeg = p.SwingHipPitchDeg + 10.0,
        }));
    }

    /// <summary>
    /// 右足の短・中距離パス。<see cref="BasicKick"/> より準備・踏み込み・復帰を短くし、膝の畳みと振り上げを小さく、
    /// 蹴り出しをゆっくりにして穏やかに蹴る（全体の時間は <see cref="PowerShot"/> より短い）。
    /// </summary>
    /// <param name="robotType">NAO 異種タイプ（0〜4）。</param>
    /// <param name="parameters">基準のキックパラメータ。<c>null</c> ならタイプ別の既定値。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="robotType"/> が 0〜4 の範囲外。</exception>
    public static IReadOnlyList<KeyframeSlot> Pass(int robotType, KickParameters? parameters = null)
    {
        var p = BaseParameters(robotType, parameters);
        return ClampToRange(robotType, BasicKick(robotType, p with
        {
            PrepareTime = p.PrepareTime * 0.8,
            LeanTime = p.LeanTime * 0.8,
            LeanKickKneeDeg = p.LeanKickKneeDeg + 25.0,
            SwingTime = p.SwingTime * 1.2,
            SwingHipPitchDeg = p.SwingHipPitchDeg - 20.0,
            RetractTime = p.RetractTime * 0.8,
            RecoverTime = p.RecoverTime * 0.8,
            FinalHoldTime = p.FinalHoldTime * 0.75,
        }));
    }

    /// <summary>
    /// 右足の横蹴り: 踏み込みで右脚を外へ開いて引き上げ、蹴り出しで股関節ロールを内側へ振ってボールを胴体の左斜め前
    /// （<see cref="KickKindExtensions.SideKickAngleDeg"/>）へ押し出す。ボールに対して斜めに立ったまま蹴れるため回り込みを減らせる。
    /// 支持脚・時間・腕は <see cref="KickParameters"/> の値を使い、角度はタイプの可動域へクランプする。
    /// </summary>
    /// <param name="robotType">NAO 異種タイプ（0〜4）。</param>
    /// <param name="parameters">基準のキックパラメータ。<c>null</c> ならタイプ別の既定値。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="robotType"/> が 0〜4 の範囲外。</exception>
    public static IReadOnlyList<KeyframeSlot> SideKickLeft(int robotType, KickParameters? parameters = null)
    {
        var p = BaseParameters(robotType, parameters);
        var stance = StancePose(robotType);
        var lean = new Dictionary<string, double>
        {
            ["rlj2"] = SideLeanHipRollDeg,
            ["rlj3"] = p.LeanKickHipPitchDeg - 25.0,
            ["rlj4"] = p.LeanKickKneeDeg + 35.0,
            ["rlj5"] = p.LeanKickAnklePitchDeg,
            ["llj3"] = p.LeanSupportHipPitchDeg,
            ["llj4"] = p.LeanSupportKneeDeg,
            ["llj5"] = p.LeanSupportAnklePitchDeg,
        };
        var sweep = new Dictionary<string, double>
        {
            ["rlj1"] = p.SwingHipYawDeg * 0.5,
            ["rlj2"] = SideSwingHipRollDeg,
            ["rlj3"] = p.LeanKickHipPitchDeg - 20.0,
            ["rlj4"] = -15.0,
            ["rlj5"] = p.SwingAnklePitchDeg,
            ["llj3"] = p.SwingSupportHipPitchDeg,
            ["llj4"] = 0.0,
            ["llj5"] = p.SwingSupportAnklePitchDeg,
            ["raj2"] = p.SwingArmRollDeg,
        };
        var retract = new Dictionary<string, double>
        {
            ["rlj1"] = 0.0, ["rlj2"] = 0.0,
            ["rlj3"] = p.RetractHipPitchDeg, ["rlj4"] = p.RetractKneeDeg, ["rlj5"] = p.RetractAnklePitchDeg,
            ["llj3"] = 20.0, ["llj4"] = -40.0, ["llj5"] = 20.0,
            ["raj2"] = stance["raj2"],
        };
        return ClampToRange(robotType,
        [
            new KeyframeSlot(p.PrepareTime, stance),
            new KeyframeSlot(p.LeanTime, lean),
            new KeyframeSlot(p.SwingTime * 1.2, sweep),
            new KeyframeSlot(p.RetractTime, retract),
            new KeyframeSlot(p.RecoverTime, stance),
            new KeyframeSlot(p.FinalHoldTime, stance),
        ]);
    }

    /// <summary>
    /// <see cref="SideKickLeft"/> の左右鏡像: 左足を内側へ振り、ボールを胴体の右斜め前へ押し出す。内部表現は対称補正済みのため、
    /// 関節名の左右を入れ替えるだけで鏡像になる（符号反転は <c>JointSymmetry</c> でだけ行う）。
    /// </summary>
    /// <param name="robotType">NAO 異種タイプ（0〜4）。</param>
    /// <param name="parameters">基準のキックパラメータ。<c>null</c> ならタイプ別の既定値。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="robotType"/> が 0〜4 の範囲外。</exception>
    public static IReadOnlyList<KeyframeSlot> SideKickRight(int robotType, KickParameters? parameters = null) =>
        [.. SideKickLeft(robotType, parameters).Select(GoalkeeperMotions.Mirror)];

    /// <summary>横蹴りの踏み込みで蹴り足を外へ開く股関節ロール（deg、内部表現。正が外転）。</summary>
    internal const double SideLeanHipRollDeg = 15.0;

    /// <summary>横蹴りの蹴り出しで蹴り足を内へ振る股関節ロール（deg、内部表現。負が内転）。</summary>
    internal const double SideSwingHipRollDeg = -20.0;

    /// <summary>ロボットタイプを検証し、基準のパラメータ（未指定ならタイプ別の既定値）を返す。</summary>
    private static KickParameters BaseParameters(int robotType, KickParameters? parameters)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(robotType);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(robotType, 4);
        return parameters ?? KickParameters.ForRobotType(robotType);
    }

    /// <summary>全スロットの角度をタイプの可動域へクランプする（導出したキックが可動域を超えないようにする）。</summary>
    private static IReadOnlyList<KeyframeSlot> ClampToRange(int robotType, IReadOnlyList<KeyframeSlot> slots)
    {
        var robot = RobotType.Nao(robotType);
        return
        [
            .. slots.Select(slot => new KeyframeSlot(
                slot.Duration,
                slot.Targets.ToDictionary(kv => kv.Key, kv => robot.FindJoint(kv.Key) is { } info ? info.Clamp(kv.Value) : kv.Value))),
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

    /// <summary>FCP <c>Kick_Motion.xml</c> の踏み込み・蹴り出しスロットをパラメータから作る（FCP 関節 ID → 知覚器名）。</summary>
    private static (KeyframeSlot Lean, KeyframeSlot Kick) FcpKick(int robotType, KickParameters p)
    {
        var lean = new Dictionary<string, double>
        {
            [Id(5)] = p.LeanKickHipRollDeg,
            [Id(7)] = p.LeanKickHipPitchDeg,
            [Id(8)] = p.LeanSupportKneeDeg,
            [Id(9)] = p.LeanKickKneeDeg,
            [Id(10)] = p.LeanSupportAnklePitchDeg,
            [Id(11)] = p.LeanKickAnklePitchDeg,
            [Id(6)] = p.LeanSupportHipPitchDeg,
        };

        var kick = new Dictionary<string, double>
        {
            [Id(3)] = p.SwingHipYawDeg,
            [Id(6)] = p.SwingSupportHipPitchDeg,
            [Id(7)] = p.SwingHipPitchDeg,
            [Id(8)] = 0.0,
            [Id(9)] = p.SwingKneeDeg,
            [Id(10)] = p.SwingSupportAnklePitchDeg,
            [Id(11)] = p.SwingAnklePitchDeg,
            [Id(17)] = p.SwingArmRollDeg,
        };

        return (new KeyframeSlot(p.LeanTime, lean), new KeyframeSlot(p.SwingTime, kick));
    }

    /// <summary>FCP の関節 ID（<c>Robot.MAP_PERCEPTOR_TO_INDEX</c>）を知覚器名へ変換する。</summary>
    private static string Id(int fcpIndex) => GetUpMotions.FcpJointOrder[fcpIndex];
}
