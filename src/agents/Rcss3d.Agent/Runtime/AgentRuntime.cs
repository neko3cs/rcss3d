using System.Globalization;
using System.Numerics;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Control;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Drawing;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Runtime;

/// <summary>
/// Sense → Think → Act ループ。受信 1 フレームにつき必ず 1 フレームを送信する。
/// サッカーモード（<see cref="AgentOptions.Soccer"/>）では自分の時分割枠でチーム内通信の <c>say</c>（F-14）を付け、
/// FatProxy モード（<see cref="AgentOptions.FatProxy"/>）では関節速度の代わりに <c>proxy</c> 指令（F-18）を送る。
/// </summary>
/// <param name="options">起動オプション。</param>
/// <param name="decisionMaker">毎サイクルのスキル選択器。</param>
/// <param name="log">ログ出力先。</param>
/// <param name="drawer">RoboViz 描画器（所有しない。破棄は呼び出し側）。<c>null</c> なら描画無効。</param>
public sealed class AgentRuntime(AgentOptions options, IDecisionMaker decisionMaker, TextWriter log, IRoboVizDrawer? drawer = null)
{
    /// <summary>状態ログの出力間隔（サイクル。50 Hz で 5 s）。</summary>
    private const int StatusIntervalCycles = 250;

    /// <summary>チームサイド未確定の警告を出すサイクル。</summary>
    private const int UnassignedSideWarnCycle = 10;

    /// <summary>RoboViz に描く自己位置の向きを示す線の長さ（m）。</summary>
    private const float HeadingLineLength = 0.5f;

    /// <summary>転倒時に再 beam するまでの最小間隔（サイクル。50 Hz で 1 s）。</summary>
    private const int FallRebeamCooldownCycles = 50;

    /// <summary>FatProxy のキックの仰角（deg、FCP <c>fat_proxy_kick</c> と同じ）。</summary>
    internal const double ProxyKickElevationDeg = 20.0;

    /// <summary>受信フレームのパーサ。</summary>
    private readonly SExpParser _parser = new();

    /// <summary>送信メッセージの組み立て器。</summary>
    private readonly EffectorBuilder _effectors = new();

    /// <summary>目標角を関節速度へ変換する P 制御器。</summary>
    private readonly JointController _controller = new();

    /// <summary>スキルの実行管理。</summary>
    private readonly SkillExecutor _executor = new();

    /// <summary>自機の身体状態。</summary>
    private readonly BodyModel _body = new(RobotType.Nao(options.RobotType ?? 0));

    /// <summary>試合・時刻などの世界状態。</summary>
    private readonly WorldModel _world = new(teamName: options.TeamName);

    /// <summary>首振り（F-10）。<see cref="AgentOptions.HeadTrack"/> 有効時にボディスキルの首目標を上書きする。</summary>
    private readonly HeadSkill _head = new();

    /// <summary>実際に使う描画器（未指定時は何もしない描画器）。</summary>
    private readonly IRoboVizDrawer _drawer = drawer ?? NullRoboVizDrawer.Instance;

    /// <summary>直近に beam したプレイモード（beam 不可モードに移ると <c>null</c>）。</summary>
    private string? _beamedPlayMode;

    /// <summary>直近に beam したサイクル。初回から再 beam できるよう負値で初期化。</summary>
    private long _lastBeamCycle = -FallRebeamCooldownCycles;

    /// <summary>前回送信したエージェント注釈（変化時のみ再送するため）。</summary>
    private string? _lastAgentAnnotation;

    /// <summary>前サイクルのスキル（遷移ログ用）。</summary>
    private ISkill? _lastSkill;

    /// <summary>FatProxy モードで今サイクルに選ばれたスキル（スキル実行器を使わないため別に保持する）。</summary>
    private ISkill? _proxySkill;

    /// <summary>前サイクルの転倒状態（遷移ログ用）。</summary>
    private FallState _lastFallState;

    /// <summary>処理済みサイクル数。</summary>
    public long Cycles { get; private set; }

    /// <summary>今サイクルに実行中のスキル（FatProxy モードでは意思決定器が選んだスキル）。</summary>
    private ISkill? CurrentSkill => options.FatProxy ? _proxySkill : _executor.Current;

    /// <summary>サーバーへ接続・スポーンし、キャンセルされるまで制御ループを回す。</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var client = new ServerClient();
        log.WriteLine($"Connecting to {options.Host}:{options.Port} ...");
        await client.ConnectAsync(options.Host, options.Port, cancellationToken);

        await client.SendFrameAsync(EffectorBuilder.Scene(options.RobotType), cancellationToken);
        await client.ReceiveFrameAsync(cancellationToken);
        await client.SendFrameAsync(EffectorBuilder.Init(options.Unum, options.TeamName), cancellationToken);
        log.WriteLine($"Connected and spawned NAO (team={options.TeamName}, unum={options.Unum}, type={options.RobotType?.ToString(CultureInfo.InvariantCulture) ?? "standard"}).");

        while (!cancellationToken.IsCancellationRequested)
        {
            var raw = await client.ReceiveFrameAsync(cancellationToken);
            var message = StepOnce(raw);
            await client.SendFrameAsync(message, cancellationToken);
        }
    }

    /// <summary>知覚フレームを 1 つ処理し、送信するエフェクタメッセージを返す。</summary>
    internal string StepOnce(string raw)
    {
        var perception = _parser.Parse(raw);
        _body.Update(perception);
        if (options.FatProxy)
        {
            _body.ForceUpright();
        }
        _world.Update(perception, _body);

        // beam 可能モード（BeforeKickOff / Goal_*）に入った時点で beam し、転倒中なら再 beam する（仕様 §1.5）。
        if (_world.IsBeamable)
        {
            var enteredMode = _beamedPlayMode != _world.PlayMode;
            var fallenReset = _body.FallState.IsFallen && Cycles - _lastBeamCycle >= FallRebeamCooldownCycles;
            if (enteredMode || fallenReset)
            {
                _effectors.AddBeam(options.BeamX, options.BeamY, options.BeamRotation);
                _executor.Reset();
                _world.ResetPose(options.BeamX, options.BeamY, options.BeamRotation, _body.Type.BeamHeight);
                _beamedPlayMode = _world.PlayMode;
                _lastBeamCycle = Cycles;
                log.WriteLine($"Beam to ({options.BeamX}, {options.BeamY}, {options.BeamRotation}) in {_world.PlayMode}.");
            }
        }
        else
        {
            _beamedPlayMode = null;
        }

        var skill = decisionMaker.SelectSkill(_world, _body);
        if (options.FatProxy)
        {
            _proxySkill = skill;
            AddProxyCommand(skill);
        }
        else
        {
            var targets = OverlayHead(_executor.Execute(skill, _world, _body));
            foreach (var (joint, velocity) in _controller.ComputeVelocities(_body.Type, _body.CurrentAngles, targets))
            {
                _effectors.AddJointVelocity(joint, velocity);
            }
        }
        AddTeamSay();
        LogTransitions();
        Draw();

        if (Cycles == 0)
        {
            log.WriteLine(FormattableString.Invariant(
                $"First perception received ({perception.JointAngles.Count} joints, t={_world.ServerTime:F2}s, pm={_world.PlayMode})."));
        }
        else if (Cycles == UnassignedSideWarnCycle && _world.Side == TeamSide.Unknown)
        {
            log.WriteLine("Warning: team side is still Unknown (server may have rejected init due to team/robot-type limits).");
        }
        else if (Cycles % StatusIntervalCycles == 0)
        {
            log.WriteLine(FormattableString.Invariant(
                $"cycle={Cycles} t={_world.ServerTime:F2}s pm={_world.PlayMode} side={_world.Side} fall={_body.FallState} skill={CurrentSkill?.Name}{FormatPoseAndBall()}"));
        }
        Cycles++;
        return _effectors.Build();
    }

    /// <summary>
    /// 定期ステータスログの追記部分: 自己位置が推定済みなら <c>pos=(x,y,yaw)</c>、ボールが新しく観測済みでフィールド座標があれば
    /// <c>ball=(bx,by)</c>（いずれも自チーム基準）、サッカーの意思決定器なら状態と歩行の目標指令 <c>state=… cmd=(forward,sideways,turn)</c>。
    /// いずれも無ければ空文字列。
    /// </summary>
    private string FormatPoseAndBall()
    {
        var text = string.Empty;
        var pose = _world.SelfPose;
        if (pose.HasEstimate)
        {
            text += FormattableString.Invariant($" pos=({pose.Position.X:F2},{pose.Position.Y:F2},{pose.YawDeg:F0})");
        }
        if (_world.IsBallFresh && _world.Ball.FieldPosition is { } ball)
        {
            text += FormattableString.Invariant($" ball=({ball.X:F2},{ball.Y:F2})");
        }
        if (decisionMaker is SoccerDecisionMaker soccer)
        {
            var cmd = soccer.Walk.TargetCommand;
            text += FormattableString.Invariant($" state={soccer.State} cmd=({cmd.Forward:F2},{cmd.Sideways:F2},{cmd.Turn:F2})");
            if (soccer.CurrentRole is { } role)
            {
                text += $" role={role.ToLabel()}";
            }
        }
        return text;
    }

    /// <summary>
    /// FatProxy（F-18）の指令を追加する。意思決定器がキックを選んでいれば胴体基準のキック方向とキックの種類に応じた強さ
    /// （<see cref="KickKindExtensions.ProxyPowerRatio"/>、種類が不明なら最大）で <c>(proxy kick ...)</c>、
    /// 歩行スキルなら歩行指令を <c>(proxy dash ...)</c>（前後・左右は百分率、旋回は最大 <see cref="EffectorBuilder.ProxyMaxTurnDeg"/> deg）に変換し、
    /// それ以外（待機・起き上がり等）は停止の <c>(proxy dash 0 0 0)</c> を送る。
    /// </summary>
    private void AddProxyCommand(ISkill skill)
    {
        if (decisionMaker is IKickIntent { KickDirectionDeg: { } kickDirection } intent && _world.SelfPose.HasEstimate)
        {
            var power = EffectorBuilder.ProxyMaxKickPower * (intent.CurrentKickKind?.ProxyPowerRatio() ?? 1.0);
            _effectors.AddProxyKick(power, kickDirection - _world.SelfPose.YawDeg, ProxyKickElevationDeg);
        }
        else if (skill is IWalkSkill walk)
        {
            var cmd = walk.TargetCommand;
            _effectors.AddProxyDash(
                cmd.Forward * EffectorBuilder.ProxyMaxDash,
                cmd.Sideways * EffectorBuilder.ProxyMaxDash,
                cmd.Turn * EffectorBuilder.ProxyMaxTurnDeg);
        }
        else
        {
            _effectors.AddProxyDash(0.0, 0.0, 0.0);
        }
    }

    /// <summary>
    /// サッカーモードで自分の時分割枠（<see cref="TeamComm.IsSendSlot"/>、サーバー時刻基準）のときだけ、自己位置・転倒・ボールを
    /// エンコードした <c>say</c> を追加する（F-14）。自己位置が未推定なら送らない。
    /// </summary>
    private void AddTeamSay()
    {
        var unum = _world.Unum ?? options.Unum;
        if (!options.Soccer || !TeamComm.IsSendSlot(_world.ServerTime, unum)
            || TeamComm.CreateMessage(_world, _body, unum) is not { } message)
        {
            return;
        }
        _effectors.AddSay(TeamComm.Encode(message));
    }

    /// <summary>
    /// 首振りが有効で、中断可能なボディスキルを直立中に実行しているときだけ、首の目標を <see cref="HeadSkill"/> で上書きする
    /// （起き上がりなど中断不可のモーションは首も含めてそのまま再生する）。スキルの返した辞書は変更しない。
    /// </summary>
    private JointTargets OverlayHead(JointTargets targets)
    {
        if (!options.HeadTrack || _executor.Current is not { Interruptible: true } || _body.FallState.IsFallen)
        {
            return targets;
        }
        var merged = new JointTargets { Gain = targets.Gain };
        foreach (var (joint, angle) in targets)
        {
            merged[joint] = angle;
        }
        foreach (var (joint, angle) in _head.Execute(_world, _body))
        {
            merged[joint] = angle;
        }
        return merged;
    }

    /// <summary>転倒状態・スキルの遷移をログに出力する。</summary>
    private void LogTransitions()
    {
        if (_body.FallState != _lastFallState)
        {
            log.WriteLine(FormattableString.Invariant($"t={_world.ServerTime:F2}s fall: {_lastFallState} -> {_body.FallState}"));
            _lastFallState = _body.FallState;
        }
        var current = CurrentSkill;
        if (!ReferenceEquals(current, _lastSkill))
        {
            log.WriteLine(FormattableString.Invariant($"t={_world.ServerTime:F2}s skill: {_lastSkill?.Name ?? "-"} -> {current?.Name}"));
            _lastSkill = current;
        }
    }

    /// <summary>
    /// エージェント状態を RoboViz に描画する（F-15）: 頭上注釈と、自己位置の円・向き・状態ラベル、見えているボールと視線、
    /// 味方から聞いたボール（マゼンタの点）、他選手（味方はシアン・相手は赤の点）、意思決定器が公開する目標地点と経路・
    /// 役割ラベルとフォーメーション目標（マゼンタの円、<see cref="IPathDebugInfo"/>）、チェイサーの攻撃意図
    /// （シュート・パス・ドリブルの線とラベル、<see cref="IBallActionDebugInfo"/>）を描いてバッファを切り替える。
    /// 自己位置が未推定なら beam 位置に描く。
    /// セット名と絶対座標への反転にチームサイドが必要なため、サイド確定までは描画しない。
    /// </summary>
    private void Draw()
    {
        var side = _world.Side;
        if (side == TeamSide.Unknown)
        {
            return;
        }
        var unum = _world.Unum ?? options.Unum;
        var skillName = CurrentSkill?.Name ?? "-";
        var fall = _body.FallState;
        var color = fall.IsFallen ? RgbColor.Red : fall == FallState.Upright ? RgbColor.Green : RgbColor.Yellow;
        var debug = decisionMaker as IPathDebugInfo;
        var roleLabel = debug?.CurrentRole is { } role ? role.ToLabel() + " " : string.Empty;

        var annotation = $"{roleLabel}{skillName} {fall}";
        if (annotation != _lastAgentAnnotation || Cycles % 50 == 0)
        {
            _drawer.DrawAgentAnnotation(side, unum, annotation, color);
            _lastAgentAnnotation = annotation;
        }

        // 自チーム基準の座標（自陣ゴールが -x）を RoboViz のフィールド絶対座標へ。右チームは 180° 反転する。
        var mirror = side == TeamSide.Right ? -1.0f : 1.0f;
        var set = RoboVizDrawer.PlayerSetPrefix(side, unum) + "status";
        var pose = _world.SelfPose;
        if (pose.HasEstimate)
        {
            var self = pose.Position2D * mirror;
            var (sin, cos) = MathF.SinCos((float)double.DegreesToRadians(pose.YawDeg));
            var heading = new Vector2(cos, sin) * mirror * HeadingLineLength;
            _drawer.DrawCircle(set, self, 0.3f, 2.0f, color);
            _drawer.DrawLine(set, new Vector3(self, 0.0f), new Vector3(self + heading, 0.0f), 2.0f, color);
            _drawer.DrawAnnotation(set, new Vector3(self, 0.6f), FormattableString.Invariant(
                $"#{unum} {roleLabel}{skillName} {fall} t={_world.ServerTime:F1} conf={pose.Confidence:F2}"), color);
            if (_world.IsBallFresh && _world.Ball.FieldPosition is { } ball)
            {
                var ballAbs = new Vector3(ball.X * mirror, ball.Y * mirror, ball.Z);
                _drawer.DrawPoint(set, ballAbs, 8.0f, RgbColor.Orange);
                _drawer.DrawLine(set, new Vector3(self, pose.Position.Z), ballAbs, 1.0f, RgbColor.Yellow);
            }
            else if (_world.IsBallFromTeam && _world.TeamBallPosition is { } teamBall)
            {
                _drawer.DrawPoint(set, new Vector3(teamBall * mirror, 0.0f), 8.0f, RgbColor.Magenta);
            }
            foreach (var player in _world.OtherPlayers)
            {
                _drawer.DrawPoint(set, new Vector3(player.Position2D * mirror, 0.0f), 8.0f, player.IsTeammate ? RgbColor.Cyan : RgbColor.Red);
            }
            if (debug is { FormationTarget: { } formation })
            {
                _drawer.DrawCircle(set, formation * mirror, 0.25f, 2.0f, RgbColor.Magenta);
            }
            if (debug is { CurrentTarget: { } target } path)
            {
                var targetAbs = target * mirror;
                var waypointAbs = (path.CurrentWaypoint ?? target) * mirror;
                _drawer.DrawCircle(set, targetAbs, 0.1f, 2.0f, RgbColor.Blue);
                _drawer.DrawLine(set, new Vector3(self, 0.0f), new Vector3(waypointAbs, 0.0f), 1.0f, RgbColor.Blue);
                if (waypointAbs != targetAbs)
                {
                    _drawer.DrawLine(set, new Vector3(waypointAbs, 0.0f), new Vector3(targetAbs, 0.0f), 1.0f, RgbColor.White);
                }
            }
            if (decisionMaker is IBallActionDebugInfo { CurrentBallAction: { } action })
            {
                BallActionVisualizer.Draw(_drawer, set, action, mirror);
            }
        }
        else
        {
            var home = new Vector2((float)options.BeamX * mirror, (float)options.BeamY * mirror);
            _drawer.DrawCircle(set, home, 0.3f, 2.0f, color);
            _drawer.DrawAnnotation(set, new Vector3(home, 0.6f), FormattableString.Invariant(
                $"#{unum} {skillName} {fall} t={_world.ServerTime:F1}"), color);
        }
        _drawer.SwapBuffers(set);
    }
}
