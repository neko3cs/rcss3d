using System.Numerics;
using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Skill;

/// <summary>歩行スキルが 1 サイクルで決めた片足の目標。</summary>
/// <param name="Ankle">足首関節の目標位置（m、胴体基準）。</param>
/// <param name="YawDeg">足先の yaw（deg、左回り正）。</param>
public readonly record struct WalkFootTarget(Vector3 Ankle, double YawDeg);

/// <summary>
/// 学習なしの解析的 IK 全方位歩行（F-11）。<see cref="WorldModel.ServerTime"/> から歩行位相を作り、
/// 支持脚／遊脚の足首軌道と重心横揺れを胴体座標系で生成して <see cref="BodyModel.SolveLegIK"/> で脚関節角へ変換する。
/// 1 歩行周期 = 2 ステップ（偶数ステップ: 左支持・右遊脚、奇数ステップ: 右支持・左遊脚）。
/// 関節角は内部表現のまま出力し、<c>JointSymmetry</c> による反転は通信層だけが行う。
/// </summary>
public sealed class WalkSkill : IWalkSkill
{
    /// <summary>起動時の足首高さの下限を決める脚の伸展率（IK が膝伸び切りでクランプしない範囲）。</summary>
    private const double StartupMaxExtension = 0.96;

    /// <summary>起動時の足首高さの上限を決める脚の伸展率（深いしゃがみから始めない）。</summary>
    private const double StartupMinExtension = 0.60;

    /// <summary>遊脚が水平移動を始める位相（それまでは離地中で水平に動かさない）。</summary>
    private const double SwingMoveStart = 0.1;

    /// <summary>遊脚が水平移動を終える位相（以降は着地まで水平に動かさない）。</summary>
    private const double SwingMoveEnd = 0.9;

    /// <summary>タイプ 4 のつま先関節（存在するタイプでは 0° に固定する）。</summary>
    private static readonly string[] ToeJoints = ["llj7", "rlj7"];

    /// <summary>歩行パラメータ。</summary>
    private readonly WalkParameters _p;

    /// <summary>外部から与えられた目標指令（正規化済み）。</summary>
    private WalkCommand _target;

    /// <summary><see cref="Reset"/> 後最初の実行時のサーバー時刻（未実行なら <c>null</c>）。</summary>
    private double? _startTime;

    /// <summary>起動時の足首の z（m、胴体基準）。ここから <see cref="WalkParameters.StanceAnkleZ"/> へ移す。</summary>
    private double _startAnkleZ;

    /// <summary>現在のステップ番号（足踏み開始前は −1）。</summary>
    private long _stepIndex = -1;

    /// <summary>現在のステップ開始時の左足オフセット。</summary>
    private FootOffset _leftStart;

    /// <summary>現在のステップ開始時の右足オフセット。</summary>
    private FootOffset _rightStart;

    /// <summary>現在のステップ終了時の左足オフセット。</summary>
    private FootOffset _leftEnd;

    /// <summary>現在のステップ終了時の右足オフセット。</summary>
    private FootOffset _rightEnd;

    /// <summary>指定パラメータで歩行スキルを作成する。</summary>
    /// <param name="parameters">歩行パラメータ。</param>
    /// <exception cref="ArgumentOutOfRangeException">ステップ周期・起動時間が非有限または範囲外、ランプステップ数が不正。</exception>
    public WalkSkill(WalkParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (!double.IsFinite(parameters.StepPeriod) || parameters.StepPeriod <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(parameters), parameters.StepPeriod, "StepPeriod must be finite and positive.");
        }
        if (!double.IsFinite(parameters.StartupDuration) || parameters.StartupDuration < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(parameters), parameters.StartupDuration, "StartupDuration must be finite and non-negative.");
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(parameters.GaitRampSteps, nameof(parameters));
        _p = parameters;
    }

    /// <summary>ロボットタイプに合わせた既定パラメータ（<see cref="WalkParameters.ForRobotType"/>）で作成する。</summary>
    /// <param name="type">ロボットタイプ。</param>
    public WalkSkill(RobotType type)
        : this(WalkParameters.ForRobotType(type.TypeId))
    {
    }

    /// <summary>歩行パラメータ。</summary>
    public WalkParameters Parameters => _p;

    /// <summary>スキル名。</summary>
    public string Name => "Walk";

    /// <summary>常に中断可能。</summary>
    public bool Interruptible => true;

    /// <summary>目標の歩行指令。設定時に非有限値の除去と [-1, 1] へのクランプを行う。</summary>
    public WalkCommand TargetCommand
    {
        get => _target;
        set => _target = value.Normalize();
    }

    /// <summary>加減速ランプ後の実際の歩行指令（ステップ境界でのみ更新）。</summary>
    public WalkCommand CurrentCommand { get; private set; }

    /// <summary>足踏みの強さ（0〜1）。横揺れと遊脚高さに掛ける。</summary>
    public double GaitScale { get; private set; }

    /// <summary>現在のステップ番号（足踏み開始前は −1）。</summary>
    public long StepIndex => _stepIndex;

    /// <summary>現在のステップ内の位相（0〜1）。起動中は 0。</summary>
    public double StepPhase { get; private set; }

    /// <summary>
    /// 2 ステップ（1 歩行周期）を [0, 1) に正規化した位相。前半 [0, 0.5) は左支持・右遊脚、後半 [0.5, 1) は右支持・左遊脚。
    /// 足踏み開始前（起動中）は 0。ONNX 歩行方策の位相クロック（観測 43..45）に使う。
    /// </summary>
    public double CurrentCyclePhase { get; private set; }

    /// <summary>現在の遊脚。起動中（中腰への移行中）は <c>null</c>。</summary>
    public LegSide? SwingLeg { get; private set; }

    /// <summary>直近の実行で決めた左足の目標。</summary>
    public WalkFootTarget LeftFoot { get; private set; }

    /// <summary>直近の実行で決めた右足の目標。</summary>
    public WalkFootTarget RightFoot { get; private set; }

    /// <summary>常に実行可能。</summary>
    public bool IsReady(WorldModel world, BodyModel body) => true;

    /// <summary>終了しない（常に <c>false</c>）。</summary>
    public bool IsFinished() => false;

    /// <summary>歩行状態を初期化する。次の実行から中腰への移行・足踏みの立ち上げをやり直す（目標指令は保持）。</summary>
    public void Reset()
    {
        _startTime = null;
        _stepIndex = -1;
        _leftStart = _rightStart = _leftEnd = _rightEnd = default;
        CurrentCommand = WalkCommand.Stop;
        GaitScale = 0.0;
        StepPhase = 0.0;
        CurrentCyclePhase = 0.0;
        SwingLeg = null;
    }

    /// <summary>現在のサーバー時刻に対応する全関節の目標角を計算する。</summary>
    public JointTargets Execute(WorldModel world, BodyModel body)
    {
        var links = body.Type.Links;
        var now = double.IsFinite(world.ServerTime) ? world.ServerTime : _startTime ?? 0.0;
        if (_startTime is null)
        {
            _startTime = now;
            _startAnkleZ = InitialAnkleZ(body);
        }
        var elapsed = Math.Max(0.0, now - _startTime.Value);

        FootOffset left;
        FootOffset right;
        double ankleZ;
        double leftLift = 0.0;
        double rightLift = 0.0;
        double sway = 0.0;
        if (elapsed < _p.StartupDuration)
        {
            // 起動: 足踏みせず、現在の脚の高さから中腰の基準姿勢へ滑らかに腰を落とす。
            ankleZ = _startAnkleZ + ((_p.StanceAnkleZ - _startAnkleZ) * CosineBlend(elapsed / _p.StartupDuration));
            left = right = default;
            StepPhase = 0.0;
            CurrentCyclePhase = 0.0;
            SwingLeg = null;
        }
        else
        {
            var stepTime = (elapsed - _p.StartupDuration) / _p.StepPeriod;
            var index = (long)Math.Floor(stepTime);
            if (index > _stepIndex)
            {
                BeginStep(index);
            }
            var phase = index == _stepIndex ? Math.Clamp(stepTime - index, 0.0, 1.0) : StepPhase; // 時刻の巻き戻りでは位相を保持
            StepPhase = phase;
            CurrentCyclePhase = (((_stepIndex % 2) + phase) / 2.0) % 1.0;
            ankleZ = _p.StanceAnkleZ;

            var swingBlend = CosineBlend((phase - SwingMoveStart) / (SwingMoveEnd - SwingMoveStart));
            var swingLeft = SwingLeg == LegSide.Left;
            left = FootOffset.Lerp(_leftStart, _leftEnd, swingLeft ? swingBlend : phase);
            right = FootOffset.Lerp(_rightStart, _rightEnd, swingLeft ? phase : swingBlend);

            var sinPhase = Math.Sin(Math.PI * phase);
            var lift = _p.StepHeight * GaitScale * sinPhase * sinPhase; // sin² で離地・着地の上下速度を 0 にする
            leftLift = swingLeft ? lift : 0.0;
            rightLift = swingLeft ? 0.0 : lift;
            // 支持脚側へ胴体を寄せる（= 両足を胴体座標で逆側へずらす）。ステップ中央で最大、境界で 0。
            sway = _p.SwayAmplitude * GaitScale * sinPhase * (swingLeft ? -1.0 : 1.0);
        }

        var hip = Kinematics.HipCenter(links);
        var baseX = hip.X + _p.FootXOffset;
        LeftFoot = new WalkFootTarget(
            new Vector3((float)(baseX + left.X), (float)(_p.FootYOffset + left.Y - sway), (float)(ankleZ + leftLift)),
            left.YawDeg);
        RightFoot = new WalkFootTarget(
            new Vector3((float)(baseX + right.X), (float)(-_p.FootYOffset + right.Y - sway), (float)(ankleZ + rightLift)),
            right.YawDeg);

        var targets = new JointTargets { Gain = _p.Gain, ["hj1"] = 0.0, ["hj2"] = 0.0 };
        AddLeg(targets, body, LegSide.Left, LeftFoot);
        AddLeg(targets, body, LegSide.Right, RightFoot);
        AddArms(targets, left.X, right.X);
        foreach (var toe in ToeJoints)
        {
            if (body.Type.FindJoint(toe) is not null)
            {
                targets[toe] = 0.0;
            }
        }
        return targets;
    }

    /// <summary>
    /// 新しいステップを開始する。前ステップの終了位置を開始位置に引き継ぎ、指令と足踏みの強さをランプで更新して
    /// 遊脚・支持脚の着地目標を決める。左右移動と旋回は進行方向側の足が遊脚のステップで開き、反対側が遊脚のステップで閉じる。
    /// </summary>
    private void BeginStep(long index)
    {
        _leftStart = _leftEnd;
        _rightStart = _rightEnd;
        UpdateCommandAndGait();

        var swing = index % 2 == 0 ? LegSide.Right : LegSide.Left;
        var swingSign = swing == LegSide.Left ? 1.0 : -1.0;
        var stepX = CurrentCommand.Forward * _p.MaxStepX;
        var stepY = CurrentCommand.Sideways * _p.MaxStepY;
        var turn = CurrentCommand.Turn * _p.MaxTurnDeg;
        var openY = stepY * swingSign > 0.0 ? stepY / 2.0 : 0.0;
        var openYaw = turn * swingSign > 0.0 ? turn / 2.0 : 0.0;

        var swingEnd = new FootOffset(stepX / 2.0, openY, openYaw);
        var supportEnd = new FootOffset(-stepX / 2.0, -openY, -openYaw);
        (_leftEnd, _rightEnd) = swing == LegSide.Left ? (swingEnd, supportEnd) : (supportEnd, swingEnd);
        _stepIndex = index;
        SwingLeg = swing;
    }

    /// <summary>
    /// 足踏みの強さと実指令をランプで更新する。移動を始めるときは足踏みを立ち上げきってから加速し、
    /// 止めるときは減速しきってから足踏みを立ち下げる。
    /// </summary>
    private void UpdateCommandAndGait()
    {
        var gaitDelta = 1.0 / _p.GaitRampSteps;
        var moving = !_target.IsStop || !CurrentCommand.IsStop;
        if (!moving)
        {
            GaitScale = Math.Max(0.0, GaitScale - gaitDelta);
        }
        else if (GaitScale < 1.0)
        {
            GaitScale = Math.Min(1.0, GaitScale + gaitDelta);
        }
        else
        {
            CurrentCommand = CurrentCommand.MoveTowards(_target, _p.CommandRampPerStep);
        }
    }

    /// <summary>脚の IK を解いて目標角へ加える。</summary>
    private void AddLeg(JointTargets targets, BodyModel body, LegSide side, WalkFootTarget foot)
    {
        var ik = body.SolveLegIK(side, foot.Ankle, foot.YawDeg, _p.FootPitchDeg);
        foreach (var (joint, angle) in ik.Angles)
        {
            targets[joint] = angle;
        }
    }

    /// <summary>腕の目標角を加える。肩ピッチは同じ側の足の前後位置と逆向きに振る（右足が前なら左腕が前）。</summary>
    private void AddArms(JointTargets targets, double leftFootX, double rightFootX)
    {
        var halfStep = _p.MaxStepX / 2.0;
        double Swing(double footX) => halfStep > 0.0 ? _p.ArmSwingDeg * Math.Clamp(footX / halfStep, -1.0, 1.0) : 0.0;
        targets["laj1"] = _p.ArmPitchDeg - Swing(leftFootX);
        targets["raj1"] = _p.ArmPitchDeg - Swing(rightFootX);
        targets["laj2"] = targets["raj2"] = _p.ArmRollDeg;
        targets["laj3"] = targets["raj3"] = _p.ArmYawDeg;
        targets["laj4"] = targets["raj4"] = _p.ElbowDeg;
    }

    /// <summary>
    /// 起動時の足首の z（m）。現在の関節角の順運動学（左右平均）を、IK が解ける伸展率の範囲に制限して返す。
    /// </summary>
    private static double InitialAnkleZ(BodyModel body)
    {
        var links = body.Type.Links;
        var reach = links.UpperLegLength + links.LowerLegLength;
        var hipZ = links.TorsoToHipZ;
        var measured = (body.ComputeLegFrames(LegSide.Left).AnklePosition.Z + body.ComputeLegFrames(LegSide.Right).AnklePosition.Z) / 2.0;
        var lowest = hipZ - (StartupMaxExtension * reach);
        var highest = hipZ - (StartupMinExtension * reach);
        return double.IsFinite(measured) ? Math.Clamp(measured, lowest, highest) : lowest;
    }

    /// <summary>[0, 1] を余弦補間（両端で速度 0）した値。範囲外は端にクランプする。</summary>
    private static double CosineBlend(double s) => (1.0 - Math.Cos(Math.PI * Math.Clamp(s, 0.0, 1.0))) / 2.0;

    /// <summary>基準姿勢からの片足のずれ（m・deg）。</summary>
    /// <param name="X">前後のずれ（前が正）。</param>
    /// <param name="Y">左右のずれ（左が正）。</param>
    /// <param name="YawDeg">足先 yaw（左回り正）。</param>
    private readonly record struct FootOffset(double X, double Y, double YawDeg)
    {
        /// <summary><paramref name="from"/> から <paramref name="to"/> への線形補間。</summary>
        public static FootOffset Lerp(FootOffset from, FootOffset to, double t) => new(
            from.X + ((to.X - from.X) * t),
            from.Y + ((to.Y - from.Y) * t),
            from.YawDeg + ((to.YawDeg - from.YawDeg) * t));
    }
}
