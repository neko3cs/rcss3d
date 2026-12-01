using System.Globalization;
using System.Numerics;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Control;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Drawing;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Runtime;

/// <summary>Sense → Think → Act ループ。受信 1 フレームにつき必ず 1 フレームを送信する。</summary>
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

    /// <summary>転倒時に再 beam するまでの最小間隔（サイクル。50 Hz で 1 s）。</summary>
    private const int FallRebeamCooldownCycles = 50;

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
    private readonly WorldModel _world = new();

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

    /// <summary>前サイクルの転倒状態（遷移ログ用）。</summary>
    private FallState _lastFallState;

    /// <summary>処理済みサイクル数。</summary>
    public long Cycles { get; private set; }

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
        var targets = _executor.Execute(skill, _world, _body);
        foreach (var (joint, velocity) in _controller.ComputeVelocities(_body.Type, _body.CurrentAngles, targets))
        {
            _effectors.AddJointVelocity(joint, velocity);
        }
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
                $"cycle={Cycles} t={_world.ServerTime:F2}s pm={_world.PlayMode} side={_world.Side} fall={_body.FallState} skill={_executor.Current?.Name}"));
        }
        Cycles++;
        return _effectors.Build();
    }

    /// <summary>転倒状態・スキルの遷移をログに出力する。</summary>
    private void LogTransitions()
    {
        if (_body.FallState != _lastFallState)
        {
            log.WriteLine(FormattableString.Invariant($"t={_world.ServerTime:F2}s fall: {_lastFallState} -> {_body.FallState}"));
            _lastFallState = _body.FallState;
        }
        if (!ReferenceEquals(_executor.Current, _lastSkill))
        {
            log.WriteLine(FormattableString.Invariant($"t={_world.ServerTime:F2}s skill: {_lastSkill?.Name ?? "-"} -> {_executor.Current?.Name}"));
            _lastSkill = _executor.Current;
        }
    }

    /// <summary>
    /// エージェント状態を RoboViz に描画する（F-15）: 頭上注釈と、beam 位置の円・状態ラベルを描いてバッファを切り替える。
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
        var skillName = _executor.Current?.Name ?? "-";
        var fall = _body.FallState;
        var color = fall.IsFallen ? RgbColor.Red : fall == FallState.Upright ? RgbColor.Green : RgbColor.Yellow;

        var annotation = $"{skillName} {fall}";
        if (annotation != _lastAgentAnnotation || Cycles % 50 == 0)
        {
            _drawer.DrawAgentAnnotation(side, unum, annotation, color);
            _lastAgentAnnotation = annotation;
        }

        // beam 座標は自チーム基準（自ゴールが -x）。RoboViz はフィールド絶対座標なので右チームは反転する。
        var mirror = side == TeamSide.Right ? -1.0f : 1.0f;
        var home = new Vector2((float)options.BeamX * mirror, (float)options.BeamY * mirror);
        var set = RoboVizDrawer.PlayerSetPrefix(side, unum) + "status";
        _drawer.DrawCircle(set, home, 0.3f, 2.0f, color);
        _drawer.DrawAnnotation(set, new Vector3(home, 0.6f), FormattableString.Invariant(
            $"#{unum} {skillName} {fall} t={_world.ServerTime:F1}"), color);
        _drawer.SwapBuffers(set);
    }
}
