using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Skill;

/// <summary>
/// 解析的 IK 全方位歩行（F-11、<see cref="WalkSkill"/>）のパラメータ。位置は胴体座標系（x = 前, y = 左, z = 上、m）、
/// 角度は deg・内部表現。既定値は FCP <c>Step</c>（脚長の 80% の中腰・股関節幅の 1.15 倍の足幅）と
/// UT <c>utwalk</c>（重心横揺れ 20〜25 mm・遊脚高さ 20〜30 mm・ステップ 0.3〜0.38 s）を目安にした。
/// </summary>
public sealed record WalkParameters : ISkillParameters
{
    /// <summary>標準タイプ（0/2/4）の脚長（股関節→足首の上下距離、m）。歩幅のスケーリング基準。</summary>
    public const double StandardLegLength = 0.22;

    /// <summary>中腰姿勢で股関節中心→足首の上下距離が脚長に占める割合（FCP <c>Step</c> の <c>z_max = 0.8</c>）。</summary>
    public const double StanceLegRatio = 0.80;

    /// <summary>足リンク中心を股関節中心より前に置く距離（m）。胴体の重心（ほぼ胴体原点）の真下付近に足裏中心を合わせる。</summary>
    public const double FootCenterAheadOfHip = 0.02;

    /// <summary>中腰の基準姿勢での足首の z（m、胴体基準・負）。</summary>
    public double StanceAnkleZ { get; init; }

    /// <summary>基準姿勢での足首の x（m、左右股関節の中点基準。負なら股関節より後方）。</summary>
    public double FootXOffset { get; init; }

    /// <summary>基準姿勢での足首の左右距離（m、胴体中心から片足まで）。股関節の左右距離以上にして脚どうしの衝突を避ける。</summary>
    public double FootYOffset { get; init; }

    /// <summary>足首ピッチのバイアス（deg、<see cref="Kinematics.SolveLegIK"/> の <c>footPitchDeg</c>）。</summary>
    public double FootPitchDeg { get; init; }

    /// <summary>1 ステップ（片足 1 歩）の時間（s）。1 歩行周期は 2 ステップ。</summary>
    public double StepPeriod { get; init; }

    /// <summary>遊脚の最大持ち上げ高さ（m）。</summary>
    public double StepHeight { get; init; }

    /// <summary>重心の横揺れ振幅（m）。支持脚側へ胴体を寄せてから遊脚を上げる。</summary>
    public double SwayAmplitude { get; init; }

    /// <summary>1 ステップあたりの最大前後歩幅（m、遊脚が支持脚に対して進む距離）。</summary>
    public double MaxStepX { get; init; }

    /// <summary>1 歩行周期あたりの最大左右移動量（m）。</summary>
    public double MaxStepY { get; init; }

    /// <summary>1 歩行周期あたりの最大旋回角（deg）。</summary>
    public double MaxTurnDeg { get; init; }

    /// <summary>1 ステップあたりの指令（速度比）の最大変化量（加減速ランプ）。</summary>
    public double CommandRampPerStep { get; init; }

    /// <summary><see cref="WalkSkill.Reset"/> 後に中腰の基準姿勢へ移行する時間（s）。この間は足踏みしない。</summary>
    public double StartupDuration { get; init; }

    /// <summary>足踏み（横揺れ・遊脚高さ）を 0 から最大まで立ち上げる／立ち下げるステップ数。</summary>
    public int GaitRampSteps { get; init; }

    /// <summary>肩ピッチ（<c>laj1</c>/<c>raj1</c>）の基準角（deg。−90 で腕を真下に下ろす）。</summary>
    public double ArmPitchDeg { get; init; }

    /// <summary>肩ロール（<c>laj2</c>/<c>raj2</c>）の角度（deg、正で外側へ開く）。</summary>
    public double ArmRollDeg { get; init; }

    /// <summary>上腕ヨー（<c>laj3</c>/<c>raj3</c>）の角度（deg、FCP Zero 姿勢と同じ 90）。</summary>
    public double ArmYawDeg { get; init; }

    /// <summary>肘（<c>laj4</c>/<c>raj4</c>）の曲げ角（deg、正で曲げる）。</summary>
    public double ElbowDeg { get; init; }

    /// <summary>最大前後歩幅のときの腕振り振幅（deg）。脚と逆位相に振る。</summary>
    public double ArmSwingDeg { get; init; }

    /// <summary>関節追従の P ゲイン（(rad/s)/deg、<see cref="JointTargets.Gain"/>）。</summary>
    public double Gain { get; init; }

    /// <summary>NAO 異種タイプ 0〜4 のリンク長に合わせた歩行パラメータを返す。</summary>
    /// <param name="typeId">NAO 異種タイプ番号（0〜4）。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="typeId"/> が 0〜4 の範囲外。</exception>
    public static WalkParameters ForRobotType(int typeId)
    {
        var links = RobotLinkParams.Nao(typeId);
        var legLength = links.UpperLegHeight + links.LowerLegLength;
        var legScale = legLength / StandardLegLength;
        return new WalkParameters
        {
            StanceAnkleZ = links.TorsoToHipZ - (StanceLegRatio * legLength),
            FootXOffset = FootCenterAheadOfHip - links.AnkleToFootX,
            FootYOffset = links.HipOffsetY * 1.15,
            FootPitchDeg = 0.0,
            StepPeriod = typeId is 1 or 3 ? 0.32 : 0.30, // 脚の長いタイプは振り子周期が長い（50 Hz の 16/15 サイクル）
            StepHeight = 0.03,
            SwayAmplitude = 0.025 * links.HipOffsetY / 0.055,
            MaxStepX = 0.04 * legScale,
            MaxStepY = 0.03,
            MaxTurnDeg = 20.0,
            CommandRampPerStep = 0.2,
            StartupDuration = 0.6,
            GaitRampSteps = 2,
            ArmPitchDeg = -80.0,
            ArmRollDeg = 15.0,
            ArmYawDeg = 90.0,
            ElbowDeg = 15.0,
            ArmSwingDeg = 15.0,
            Gain = 0.40,
        };
    }
}
