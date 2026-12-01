using System.Numerics;
using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Model;

/// <summary>加速度から判定したロボットの姿勢（転倒状態）。</summary>
public enum FallState
{
    /// <summary>未判定（加速度未受信）。</summary>
    Unknown,

    /// <summary>直立。</summary>
    Upright,

    /// <summary>うつ伏せ。</summary>
    FallenFront,

    /// <summary>仰向け。</summary>
    FallenBack,

    /// <summary>左側を下にした横倒し。</summary>
    FallenLeft,

    /// <summary>右側を下にした横倒し。</summary>
    FallenRight,
}

/// <summary><see cref="FallState"/> の拡張メンバー。</summary>
public static class FallStateExtensions
{
    extension(FallState state)
    {
        /// <summary>いずれかの方向に倒れているか。</summary>
        public bool IsFallen => state is FallState.FallenFront or FallState.FallenBack or FallState.FallenLeft or FallState.FallenRight;
    }
}

/// <summary>自機の固有受容状態（関節角・IMU・転倒状態）。FK/IK は今後ここに追加する（F-05）。</summary>
/// <param name="type">ロボットタイプ。</param>
public sealed class BodyModel(RobotType type)
{
    /// <summary>加速度 EMA における新サンプルの重み（UT <c>parser.cc</c> は 0.1）。</summary>
    public const float AccelSmoothing = 0.25f;

    /// <summary>新しい姿勢を確定するのに必要な連続判定サイクル数。</summary>
    public const int ConfirmCycles = 5;

    /// <summary>平滑化した胴体 z 加速度（m/s²）がこれ未満なら横たわっている。</summary>
    public const float LyingAccelZ = 5.0f;

    /// <summary>平滑化した胴体 z 加速度（m/s²）がこれを超えると直立（<see cref="LyingAccelZ"/> とのヒステリシス）。</summary>
    public const float UprightAccelZ = 7.5f;

    /// <summary>転倒方向の判定に必要な水平重力成分の最小値（m/s²、FCP <c>Get_Up.py</c> は 4）。</summary>
    public const float DirectionAccel = 4.0f;

    /// <summary>関節名 → 最新の関節角（deg・内部表現）。</summary>
    private readonly Dictionary<string, double> _angles = [];

    /// <summary>加速度を一度でも受信したか（EMA 初期化用）。</summary>
    private bool _hasAccel;

    /// <summary>確定待ちの姿勢候補。</summary>
    private FallState? _pending;

    /// <summary>候補が連続して判定されたサイクル数。</summary>
    private int _pendingCount;

    /// <summary>ロボットタイプ。</summary>
    public RobotType Type { get; } = type;

    /// <summary>現在の関節角（deg・内部表現）。</summary>
    public IReadOnlyDictionary<string, double> CurrentAngles => _angles;

    /// <summary>胴体の角速度（deg/s）。</summary>
    public Vector3 Gyro { get; private set; }

    /// <summary>直近フレームの生加速度（m/s²、サーバー胴体座標系: x = 右, y = 前, z = 上）。</summary>
    public Vector3 Accel { get; private set; }

    /// <summary>姿勢判定に使う指数平滑化した <see cref="Accel"/>（m/s²）。</summary>
    public Vector3 FilteredAccel { get; private set; }

    /// <summary>確定済みの転倒状態。</summary>
    public FallState FallState { get; private set; }

    /// <summary>知覚情報で関節角・IMU・転倒状態を更新する。非有限な加速度は無視する。</summary>
    public void Update(Perception perception)
    {
        foreach (var (name, angle) in perception.JointAngles)
        {
            _angles[name] = angle;
        }
        if (perception.Gyro is { } gyro)
        {
            Gyro = gyro;
        }
        if (perception.Accel is { } accel && float.IsFinite(accel.X) && float.IsFinite(accel.Y) && float.IsFinite(accel.Z))
        {
            Accel = accel;
            FilteredAccel = _hasAccel ? Vector3.Lerp(FilteredAccel, accel, AccelSmoothing) : accel;
            _hasAccel = true;
            UpdateFallState(Classify(FilteredAccel));
        }
    }

    /// <summary>
    /// 胴体座標系の重力反力から姿勢を分類する。サーバーの <c>ACC</c> は x = 右(+), y = 前(+), z = 上(+)
    /// （FCP <c>World_Parser.py</c>、UT <c>parser.cc</c>）で、うつ伏せは −y、仰向けは +y、右横倒しは −x、左横倒しは +x に反力が出る
    /// （UT <c>checkfall.cc</c>、FCP <c>Get_Up.py</c> と整合）。
    /// </summary>
    /// <returns>判定結果。落下途中やヒステリシス帯など曖昧な場合は <c>null</c>。</returns>
    internal static FallState? Classify(Vector3 accel)
    {
        if (accel.Z > UprightAccelZ)
        {
            return FallState.Upright;
        }
        if (accel.Z >= LyingAccelZ || Math.Max(Math.Abs(accel.X), Math.Abs(accel.Y)) < DirectionAccel)
        {
            return null;
        }
        return Math.Abs(accel.Y) >= Math.Abs(accel.X)
            ? accel.Y < 0 ? FallState.FallenFront : FallState.FallenBack
            : accel.X < 0 ? FallState.FallenRight : FallState.FallenLeft;
    }

    /// <summary>候補が <see cref="ConfirmCycles"/> 回連続したときだけ転倒状態を更新する（チャタリング防止）。</summary>
    private void UpdateFallState(FallState? candidate)
    {
        if (candidate is null || candidate == FallState)
        {
            _pending = null;
            _pendingCount = 0;
            return;
        }
        if (candidate != _pending)
        {
            _pending = candidate;
            _pendingCount = 0;
        }
        if (++_pendingCount >= ConfirmCycles)
        {
            FallState = candidate.Value;
            _pending = null;
            _pendingCount = 0;
        }
    }
}
