using System.Globalization;
using System.Numerics;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Control;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Drawing;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Runtime;

/// <summary>Sense → Think → Act loop: one received frame produces exactly one sent frame.</summary>
/// <param name="drawer">RoboViz drawer (not owned; the caller disposes it). <c>null</c> disables drawing.</param>
public sealed class AgentRuntime(AgentOptions options, IDecisionMaker decisionMaker, TextWriter log, IRoboVizDrawer? drawer = null)
{
    private const int StatusIntervalCycles = 250; // 5 s at 50 Hz
    private const int UnassignedSideWarnCycle = 10;
    private const int FallRebeamCooldownCycles = 50; // 1 s at 50 Hz

    private readonly SExpParser _parser = new();
    private readonly EffectorBuilder _effectors = new();
    private readonly JointController _controller = new();
    private readonly SkillExecutor _executor = new();
    private readonly BodyModel _body = new(RobotType.Nao(options.RobotType ?? 0));
    private readonly WorldModel _world = new();
    private readonly IRoboVizDrawer _drawer = drawer ?? NullRoboVizDrawer.Instance;

    private string? _beamedPlayMode;
    private long _lastBeamCycle = -FallRebeamCooldownCycles;
    private string? _lastAgentAnnotation;
    private ISkill? _lastSkill;
    private FallState _lastFallState;

    public long Cycles { get; private set; }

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

    /// <summary>Processes one perception frame and returns the effector message to send.</summary>
    internal string StepOnce(string raw)
    {
        var perception = _parser.Parse(raw);
        _body.Update(perception);
        _world.Update(perception, _body);

        // Beam on entry into a beamable play mode (BeforeKickOff / Goal_*), and re-beam if fallen (spec §1.5).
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
    /// Draws the agent status to RoboViz (F-15): an overhead agent annotation plus the beam home position with a
    /// status label, then swaps the player's buffer. Skipped until the team side is known (needed for set names
    /// and for mirroring own-team coordinates into absolute field coordinates).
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

        // beam coordinates are own-team relative (own goal at -x); RoboViz uses absolute field coordinates.
        var mirror = side == TeamSide.Right ? -1.0f : 1.0f;
        var home = new Vector2((float)options.BeamX * mirror, (float)options.BeamY * mirror);
        var set = RoboVizDrawer.PlayerSetPrefix(side, unum) + "status";
        _drawer.DrawCircle(set, home, 0.3f, 2.0f, color);
        _drawer.DrawAnnotation(set, new Vector3(home, 0.6f), FormattableString.Invariant(
            $"#{unum} {skillName} {fall} t={_world.ServerTime:F1}"), color);
        _drawer.SwapBuffers(set);
    }
}
