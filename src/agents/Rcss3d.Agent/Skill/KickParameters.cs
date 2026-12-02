namespace Rcss3d.Agent.Skill;

/// <summary>
/// キック（<see cref="KickMotions.BasicKick"/>）の連続パラメータ。時間は s、角度は deg・内部表現。
/// 既定値は FCP <c>Kick_Motion.xml</c> のタイプ別の値と、前後に足した準備・復帰スロットの時間に等しい。
/// </summary>
public sealed record KickParameters : ISkillParameters
{
    /// <summary>準備（中腰）姿勢へ移行する時間（s）。</summary>
    public double PrepareTime { get; init; }

    /// <summary>踏み込み（Lean）スロットの時間（s）。</summary>
    public double LeanTime { get; init; }

    /// <summary>蹴り出し（Swing）スロットの時間（s）。</summary>
    public double SwingTime { get; init; }

    /// <summary>蹴り足を中腰の位置へ引き戻す時間（s）。</summary>
    public double RetractTime { get; init; }

    /// <summary>中腰姿勢へ戻って揺れを収める時間（s）。</summary>
    public double RecoverTime { get; init; }

    /// <summary>最終姿勢を保持する時間（s）。</summary>
    public double FinalHoldTime { get; init; }

    /// <summary>踏み込みの蹴り足股関節ロール（<c>rlj2</c>）。</summary>
    public double LeanKickHipRollDeg { get; init; }

    /// <summary>踏み込みの蹴り足股関節ピッチ（<c>rlj3</c>）。</summary>
    public double LeanKickHipPitchDeg { get; init; }

    /// <summary>踏み込みの蹴り足膝（<c>rlj4</c>）。</summary>
    public double LeanKickKneeDeg { get; init; }

    /// <summary>踏み込みの蹴り足足首ピッチ（<c>rlj5</c>）。</summary>
    public double LeanKickAnklePitchDeg { get; init; }

    /// <summary>踏み込みの支持脚股関節ピッチ（<c>llj3</c>）。</summary>
    public double LeanSupportHipPitchDeg { get; init; }

    /// <summary>踏み込みの支持脚膝（<c>llj4</c>）。</summary>
    public double LeanSupportKneeDeg { get; init; }

    /// <summary>踏み込みの支持脚足首ピッチ（<c>llj5</c>）。</summary>
    public double LeanSupportAnklePitchDeg { get; init; }

    /// <summary>蹴り出しの蹴り足股関節ヨー（<c>rlj1</c>）。</summary>
    public double SwingHipYawDeg { get; init; }

    /// <summary>蹴り出しの蹴り足股関節ピッチ（<c>rlj3</c>）。</summary>
    public double SwingHipPitchDeg { get; init; }

    /// <summary>蹴り出しの蹴り足膝（<c>rlj4</c>）。</summary>
    public double SwingKneeDeg { get; init; }

    /// <summary>蹴り出しの蹴り足足首ピッチ（<c>rlj5</c>）。</summary>
    public double SwingAnklePitchDeg { get; init; }

    /// <summary>蹴り出しの支持脚股関節ピッチ（<c>llj3</c>）。</summary>
    public double SwingSupportHipPitchDeg { get; init; }

    /// <summary>蹴り出しの支持脚足首ピッチ（<c>llj5</c>）。</summary>
    public double SwingSupportAnklePitchDeg { get; init; }

    /// <summary>蹴り出しの右肩ロール（<c>raj2</c>）。</summary>
    public double SwingArmRollDeg { get; init; }

    /// <summary>引き戻しの蹴り足股関節ピッチ（<c>rlj3</c>）。</summary>
    public double RetractHipPitchDeg { get; init; }

    /// <summary>引き戻しの蹴り足膝（<c>rlj4</c>）。</summary>
    public double RetractKneeDeg { get; init; }

    /// <summary>引き戻しの蹴り足足首ピッチ（<c>rlj5</c>）。</summary>
    public double RetractAnklePitchDeg { get; init; }

    /// <summary>キーフレーム追従の P ゲイン（(rad/s)/deg）。</summary>
    public double Gain { get; init; }

    /// <summary>NAO 異種タイプ 0〜4 の既定のキックパラメータを返す（<see cref="KickMotions"/> の従来の定数と同値）。</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="robotType"/> が 0〜4 の範囲外。</exception>
    public static KickParameters ForRobotType(int robotType)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(robotType);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(robotType, 4);
        var t4 = robotType == 4;
        return new KickParameters
        {
            PrepareTime = KickMotions.PrepareTime,
            LeanTime = t4 ? 0.18 : 0.22,
            SwingTime = t4 ? 0.10 : 0.12,
            RetractTime = KickMotions.RetractTime,
            RecoverTime = KickMotions.RecoverTime,
            FinalHoldTime = KickMotions.FinalHoldTime,
            LeanKickHipRollDeg = t4 ? -5.0 : -10.0,
            LeanKickHipPitchDeg = 65.0,
            LeanKickKneeDeg = t4 ? -130.0 : -115.0,
            LeanKickAnklePitchDeg = robotType switch { 1 => 0.0, 2 => 25.0, 3 => -5.0, 4 => 30.0, _ => 10.0 },
            LeanSupportHipPitchDeg = t4 ? 30.0 : 40.0, // タイプ 4 は準備姿勢（30）を維持
            LeanSupportKneeDeg = t4 ? -70.0 : -60.0,
            LeanSupportAnklePitchDeg = 60.0,
            SwingHipYawDeg = -45.0,
            SwingHipPitchDeg = t4 ? 100.0 : 80.0,
            SwingKneeDeg = 0.0,
            SwingAnklePitchDeg = robotType switch { 0 => 10.0, 1 => 0.0, 2 => 25.0, 3 => -5.0, _ => 25.0 }, // タイプ 0〜3 は踏み込みの値を維持
            SwingSupportHipPitchDeg = -25.0,
            SwingSupportAnklePitchDeg = 30.0,
            SwingArmRollDeg = robotType == 3 ? 40.0 : 15.0, // タイプ 3 以外は準備姿勢（15）を維持
            RetractHipPitchDeg = 40.0,
            RetractKneeDeg = -80.0,
            RetractAnklePitchDeg = 40.0,
            Gain = KeyframeSkill.DefaultGain,
        };
    }
}
