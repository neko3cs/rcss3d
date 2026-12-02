namespace Rcss3d.Agent.Skill;

/// <summary>
/// 起き上がり（<see cref="GetUpMotions"/>）の連続パラメータ。時間は s、角度は deg・内部表現。FCP 由来の本体モーション
/// （うつ伏せ・仰向け・Flip の各スロット）は <see cref="MotionTimeScale"/> で時間だけを伸縮し、
/// 直立までの立ち上がり 3 姿勢（Crouch / Mid / Zero）と待ち時間をパラメータ化する。既定値は従来の定数と同値。
/// </summary>
public sealed record GetUpParameters : ISkillParameters
{
    /// <summary>Zero 姿勢へ移行する時間（s）。</summary>
    public double ZeroMoveTime { get; init; } = GetUpMotions.ZeroMoveTime;

    /// <summary>モーション前に Zero 姿勢を保持する時間（s）。</summary>
    public double ZeroSettleTime { get; init; } = GetUpMotions.ZeroSettleTime;

    /// <summary>最終姿勢を保持する時間（s）。</summary>
    public double FinalHoldTime { get; init; } = GetUpMotions.FinalHoldTime;

    /// <summary>FCP 本体モーション（各スロット）の所要時間に掛ける倍率。1 で FCP 原典どおり。</summary>
    public double MotionTimeScale { get; init; } = 1.0;

    /// <summary>前傾しゃがみ姿勢へ移る時間（s）。</summary>
    public double CrouchTime { get; init; } = 0.35;

    /// <summary>中間の立ち上がり姿勢へ移る時間（s）。</summary>
    public double MidStandTime { get; init; } = 0.40;

    /// <summary>Zero 姿勢（直立）へ移る時間（s）。</summary>
    public double StandTime { get; init; } = 0.40;

    /// <summary>前傾しゃがみ姿勢の股関節ピッチ。</summary>
    public double CrouchHipPitchDeg { get; init; } = 55.0;

    /// <summary>前傾しゃがみ姿勢の膝。</summary>
    public double CrouchKneeDeg { get; init; } = -90.0;

    /// <summary>前傾しゃがみ姿勢の足首ピッチ。</summary>
    public double CrouchAnklePitchDeg { get; init; } = 48.0;

    /// <summary>前傾しゃがみ姿勢の肩ピッチ。</summary>
    public double CrouchArmPitchDeg { get; init; } = 60.0;

    /// <summary>中間姿勢の股関節ピッチ。</summary>
    public double MidHipPitchDeg { get; init; } = 20.0;

    /// <summary>中間姿勢の膝。</summary>
    public double MidKneeDeg { get; init; } = -35.0;

    /// <summary>中間姿勢の足首ピッチ。</summary>
    public double MidAnklePitchDeg { get; init; } = 20.0;

    /// <summary>中間姿勢の肩ピッチ。</summary>
    public double MidArmPitchDeg { get; init; } = 20.0;

    /// <summary>キーフレーム追従の P ゲイン（(rad/s)/deg）。</summary>
    public double Gain { get; init; } = KeyframeSkill.DefaultGain;
}
