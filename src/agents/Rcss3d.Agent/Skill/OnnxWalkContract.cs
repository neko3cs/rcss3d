using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Skill;

/// <summary>
/// ONNX 歩行方策の観測・行動の契約（float32）。<c>src/tools/rl/spec.py</c> と 1 対 1 に一致させる
/// （一致は <c>src/tools/rl/contract.json</c> を読む単体テストで検証する）。
/// 関節角はすべて論理座標（内部表現・deg）で、5 関節の符号反転は通信層（<c>JointSymmetry</c>）だけが行う。
/// </summary>
/// <remarks>
/// 観測 45 次元: 関節角 22（<see cref="JointNames"/> の順、rad）・ジャイロ 3・加速度 3・左足 6（作用点 3 + 力 3）・右足 6・速度指令 3・
/// 歩行位相クロック 2（sin 2πφ, cos 2πφ。φ ∈ [0, 1) は 2 ステップ周期の位相で、前半が左支持・右遊脚）。
/// 行動 22 次元（各 [-1, 1]）: 通常は 目標角 = <see cref="NeutralDeg"/> + <see cref="ActionScaleDeg"/> × 行動、
/// 残差（ONNX メタデータ <c>base_mode = ik_walk</c>）は 目標角 = IK 歩行の目標角 + <see cref="ResidualActionScaleDeg"/> × 行動
/// （首は <see cref="ResidualHeadScaleDeg"/>）。いずれも可動範囲でクランプする。
/// </remarks>
public static class OnnxWalkContract
{
    /// <summary>ONNX 入力名。</summary>
    public const string InputName = "obs";

    /// <summary>ONNX 出力名。</summary>
    public const string OutputName = "action";

    /// <summary>ONNX メタデータ（<c>metadata_props</c>）の行動の基準を表すキー。</summary>
    public const string BaseModeKey = "base_mode";

    /// <summary>行動が中立姿勢基準であることを表す <see cref="BaseModeKey"/> の値（既定）。</summary>
    public const string NeutralBaseMode = "neutral";

    /// <summary>行動が解析的 IK 歩行（<see cref="WalkSkill"/>）への残差であることを表す <see cref="BaseModeKey"/> の値。</summary>
    public const string IkWalkBaseMode = "ik_walk";

    /// <summary>観測の次元。</summary>
    public const int ObservationDimension = 45;

    /// <summary>行動の次元（関節数）。</summary>
    public const int ActionDimension = 22;

    /// <summary>関節の並び（<see cref="Model.RobotType.Nao"/> の関節表と同じ）。</summary>
    public static IReadOnlyList<string> JointNames { get; } =
    [
        "hj1", "hj2",
        "laj1", "laj2", "laj3", "laj4",
        "raj1", "raj2", "raj3", "raj4",
        "llj1", "llj2", "llj3", "llj4", "llj5", "llj6",
        "rlj1", "rlj2", "rlj3", "rlj4", "rlj5", "rlj6",
    ];

    /// <summary>足圧の知覚器名（左, 右）。</summary>
    public static IReadOnlyList<string> FootNames { get; } = ["lf", "rf"];

    /// <summary>行動 0 のときの直立姿勢（deg）。脚は起き上がりの中間姿勢、腕は歩行の構え。</summary>
    public static IReadOnlyList<double> NeutralDeg { get; } =
    [
        0.0, 0.0,
        -80.0, 15.0, 90.0, 15.0,
        -80.0, 15.0, 90.0, 15.0,
        0.0, 0.0, 20.0, -35.0, 20.0, 0.0,
        0.0, 0.0, 20.0, -35.0, 20.0, 0.0,
    ];

    /// <summary>行動 ±1 に対応する偏差（deg）。</summary>
    public static IReadOnlyList<double> ActionScaleDeg { get; } =
    [
        20.0, 20.0,
        30.0, 30.0, 30.0, 30.0,
        30.0, 30.0, 30.0, 30.0,
        30.0, 30.0, 30.0, 30.0, 30.0, 30.0,
        30.0, 30.0, 30.0, 30.0, 30.0, 30.0,
    ];

    /// <summary>残差モードで行動 ±1 に対応する IK 歩行の目標角からの偏差（deg、首以外）。</summary>
    public const double ResidualActionScaleDeg = 15.0;

    /// <summary>残差モードで行動 ±1 に対応する首（<c>hj1</c>/<c>hj2</c>）の偏差（deg）。</summary>
    public const double ResidualHeadScaleDeg = 10.0;

    /// <summary>中立姿勢基準のモードで使う位相クロックの周期（s、1 歩行周期 = 2 ステップ）。</summary>
    public const double NeutralPhasePeriod = 0.52;

    /// <summary>目標角→速度の P ゲイン（(rad/s)/deg）。<see cref="JointTargets.Gain"/> として渡す。</summary>
    public const double ActionGain = 0.4;

    /// <summary>関節角 deg → 観測（rad）の係数。</summary>
    public const double JointObsScale = Math.PI / 180.0;

    /// <summary>ジャイロ deg/s → 観測の係数。</summary>
    public const double GyroObsScale = 0.01;

    /// <summary>加速度 m/s² → 観測の係数。</summary>
    public const double AccelObsScale = 0.1;

    /// <summary>足圧の作用点 m → 観測の係数。</summary>
    public const double FootPointObsScale = 10.0;

    /// <summary>足圧の力 N → 観測の係数。</summary>
    public const double FootForceObsScale = 0.02;

    /// <summary>ジャイロの先頭位置。</summary>
    public const int GyroOffset = 22;

    /// <summary>加速度の先頭位置。</summary>
    public const int AccelOffset = 25;

    /// <summary>左足の先頭位置。</summary>
    public const int LeftFootOffset = 28;

    /// <summary>右足の先頭位置。</summary>
    public const int RightFootOffset = 34;

    /// <summary>速度指令の先頭位置。</summary>
    public const int TargetOffset = 40;

    /// <summary>歩行位相クロック (sin, cos) の先頭位置。</summary>
    public const int PhaseOffset = 43;

    /// <summary>足 1 本あたりの次元（作用点 3 + 力 3）。</summary>
    public const int FootDimension = 6;

    /// <summary>可動範囲の参照に使う関節表（契約の 22 関節の範囲は全タイプ共通）。</summary>
    private static readonly RobotType LimitsType = RobotType.Nao();

    /// <summary>
    /// 行動（各 [-1, 1] にクランプ、非有限値は 0）を論理座標の目標角（deg、<see cref="JointNames"/> の順、可動範囲内）へ変換する。
    /// </summary>
    /// <param name="action">長さ <see cref="ActionDimension"/> の行動。</param>
    /// <param name="basePose">行動 0 に対応する基準姿勢（deg）。<c>null</c> や欠けた関節は <see cref="NeutralDeg"/>。</param>
    /// <param name="residual"><c>true</c> なら残差の倍率（<see cref="ResidualActionScaleDeg"/>）、<c>false</c> なら <see cref="ActionScaleDeg"/>。</param>
    /// <exception cref="ArgumentException"><paramref name="action"/> の長さが <see cref="ActionDimension"/> でない。</exception>
    public static double[] ToTargets(ReadOnlySpan<float> action, IReadOnlyDictionary<string, double>? basePose, bool residual)
    {
        if (action.Length != ActionDimension)
        {
            throw new ArgumentException($"action must have {ActionDimension} components (got {action.Length}).", nameof(action));
        }
        var targets = new double[ActionDimension];
        for (var i = 0; i < ActionDimension; i++)
        {
            var name = JointNames[i];
            var a = float.IsFinite(action[i]) ? Math.Clamp(action[i], -1f, 1f) : 0f;
            var scale = residual ? ResidualScaleDeg(name) : ActionScaleDeg[i];
            var origin = basePose is not null && basePose.TryGetValue(name, out var value) && double.IsFinite(value) ? value : NeutralDeg[i];
            var degrees = origin + (scale * a);
            targets[i] = LimitsType.FindJoint(name)?.Clamp(degrees) ?? degrees;
        }
        return targets;
    }

    /// <summary>関節ごとの残差の倍率（deg）。首は <see cref="ResidualHeadScaleDeg"/>、それ以外は <see cref="ResidualActionScaleDeg"/>。</summary>
    public static double ResidualScaleDeg(string joint) =>
        joint.StartsWith("hj", StringComparison.Ordinal) ? ResidualHeadScaleDeg : ResidualActionScaleDeg;
}
