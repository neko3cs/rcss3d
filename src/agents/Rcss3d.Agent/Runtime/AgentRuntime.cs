using System.Globalization;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Control;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Runtime;

/// <summary>Sense → Think → Act loop: one received frame produces exactly one sent frame.</summary>
public sealed class AgentRuntime(AgentOptions options, IDecisionMaker decisionMaker, TextWriter log)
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

    private string? _beamedPlayMode;
    private long _lastBeamCycle = -FallRebeamCooldownCycles;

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
            var fallenReset = _body.FallState == FallState.Fallen && Cycles - _lastBeamCycle >= FallRebeamCooldownCycles;
            if (enteredMode || fallenReset)
            {
                _effectors.AddBeam(options.BeamX, options.BeamY, options.BeamRotation);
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
}
