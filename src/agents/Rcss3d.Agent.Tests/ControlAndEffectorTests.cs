using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Control;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Runtime;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Tests;

public sealed class ControlAndEffectorTests
{
    [Fact]
    public void JointController_AppliesGainAndClampsVelocity()
    {
        var type = RobotType.Nao();
        var targets = new JointTargets { ["hj1"] = 10.0, ["hj2"] = 45.0 };
        var current = new Dictionary<string, double> { ["hj1"] = 0.0, ["hj2"] = -45.0 };

        var velocities = new JointController().ComputeVelocities(type, current, targets)
            .ToDictionary(v => v.Joint.Perceptor, v => v.Velocity);

        velocities.Count.ShouldBe(22);
        velocities["hj1"].ShouldBe(1.2, 1e-9);
        velocities["hj2"].ShouldBe(6.0, 1e-9);
        velocities["llj1"].ShouldBe(0.0);
    }

    [Fact]
    public void JointController_ClampsTargetToInternalJointRange()
    {
        var type = RobotType.Nao();
        // raj2 server range is [-95, 1], so the internal range is [-1, 95].
        var velocities = new JointController(kp: 0.01).ComputeVelocities(
            type, new Dictionary<string, double> { ["raj2"] = 0.0 }, new JointTargets { ["raj2"] = 200.0 });

        velocities.Single(v => v.Joint.Perceptor == "raj2").Velocity.ShouldBe(0.95, 1e-9);
    }

    [Fact]
    public void JointController_CommandsZeroForUnperceivedJoints()
    {
        var type = RobotType.Nao();
        var velocities = new JointController().ComputeVelocities(
            type, new Dictionary<string, double>(), new JointTargets { ["hj1"] = 45.0 });

        velocities.Single(v => v.Joint.Perceptor == "hj1").Velocity.ShouldBe(0.0, 1e-9);
    }

    [Fact]
    public void RobotType_Type4HasToeJointsAndRejectsOutOfRange()
    {
        RobotType.Nao(0).JointCount.ShouldBe(22);
        RobotType.Nao(4).JointCount.ShouldBe(24);
        Should.Throw<ArgumentOutOfRangeException>(() => RobotType.Nao(5));
        Should.Throw<ArgumentOutOfRangeException>(() => RobotType.Nao(-1));
    }

    [Fact]
    public void EffectorBuilder_FlipsSymmetricJointsAndEndsWithSyn()
    {
        var type = RobotType.Nao();
        var message = new EffectorBuilder()
            .AddBeam(-2, 0, 0)
            .AddJointVelocity(type.FindJoint("laj4")!, 1.5)
            .AddJointVelocity(type.FindJoint("raj4")!, 1.5)
            .Build();

        message.ShouldBe("(beam -2 0 0)(lae4 -1.5)(rae4 1.5)(syn)");
    }

    [Fact]
    public void Handshake_MessagesMatchProtocol()
    {
        EffectorBuilder.Scene(null).ShouldBe("(scene rsg/agent/nao/nao.rsg)");
        EffectorBuilder.Scene(3).ShouldBe("(scene rsg/agent/nao/nao_hetero.rsg 3)");
        EffectorBuilder.Init(2, "WaveDemo").ShouldBe("(init (unum 2)(teamname WaveDemo))");
    }

    [Fact]
    public void EffectorBuilder_SanitizesNonFiniteInputs()
    {
        var type = RobotType.Nao();
        var message = new EffectorBuilder()
            .AddBeam(double.NaN, double.PositiveInfinity, double.NegativeInfinity)
            .AddJointVelocity(type.FindJoint("hj1")!, double.NaN)
            .AddJointVelocity(type.FindJoint("hj2")!, double.PositiveInfinity)
            .Build();

        message.ShouldBe("(beam 0 0 0)(he1 0)(he2 0)(syn)");
    }

    [Fact]
    public void AgentRuntime_WarnsWhenTeamSideRemainsUnknown()
    {
        using var log = new StringWriter();
        var runtime = new AgentRuntime(new AgentOptions(), new WaveDecisionMaker(), log);
        const string frameWithoutSide = "(time (now 0.02))(GS (t 0) (pm BeforeKickOff))(HJ (n hj1) (ax 0))";

        for (var i = 0; i <= 10; i++)
        {
            runtime.StepOnce(frameWithoutSide);
        }

        log.ToString().ShouldContain("Warning: team side is still Unknown", Case.Sensitive);
    }

    [Fact]
    public void WaveSkill_ProducesExpectedServerTargets()
    {
        const double t = 0.7;
        var targets = new WaveSkill().Execute(TestWorld(t), new BodyModel(RobotType.Nao()));

        // Convert symmetry-flipped joints back to server convention for verification.
        JointSymmetry.Apply("raj2", targets["raj2"]).ShouldBe(-45.0 - 25.0 * Math.Sin(3.0 * t), 1e-9);
        JointSymmetry.Apply("laj4", targets["laj4"]).ShouldBe(-45.0 + 35.0 * Math.Cos(4.0 * t), 1e-9);
        JointSymmetry.Apply("raj4", targets["raj4"]).ShouldBe(45.0 - 35.0 * Math.Cos(4.0 * t), 1e-9);
        targets["hj1"].ShouldBe(45.0 * Math.Sin(2.0 * t), 1e-9);
        targets.Count.ShouldBe(22);
    }

    [Fact]
    public void AgentRuntime_BeamsOncePerBeamablePlayMode()
    {
        var runtime = new AgentRuntime(new AgentOptions(), new WaveDecisionMaker(), TextWriter.Null);
        const string beforeKickOff = "(time (now 0.02))(GS (t 0) (pm BeforeKickOff))(HJ (n hj1) (ax 0))";

        var first = runtime.StepOnce(beforeKickOff);
        var second = runtime.StepOnce(beforeKickOff);

        first.ShouldStartWith("(beam -2 0 0)(he1 ", Case.Sensitive);
        second.ShouldNotContain("beam", Case.Sensitive);
        second.ShouldEndWith("(syn)", Case.Sensitive);
        runtime.Cycles.ShouldBe(2);
    }

    [Fact]
    public void AgentOptions_ParsesArguments()
    {
        var o = AgentOptions.Parse(["--host", "10.0.0.1", "--port", "3101", "--team", "Neko", "--unum", "7", "--type", "4", "--beam", "-5", "1.5", "90"]);

        o.ShouldBe(new AgentOptions
        {
            Host = "10.0.0.1", Port = 3101, TeamName = "Neko", Unum = 7, RobotType = 4, BeamX = -5, BeamY = 1.5, BeamRotation = 90,
        });
        Should.Throw<ArgumentException>(() => AgentOptions.Parse(["--unum", "12"])).ShouldBeOfType<ArgumentException>();
        Should.Throw<ArgumentException>(() => AgentOptions.Parse(["--team", "a b"])).ShouldBeOfType<ArgumentException>();
        Should.Throw<ArgumentException>(() => AgentOptions.Parse(["--beam", "1", "0", "0"])).ShouldBeOfType<ArgumentException>();
        Should.Throw<ArgumentException>(() => AgentOptions.Parse(["--beam", "nan", "0", "0"])).ShouldBeOfType<ArgumentException>();

        var drawOpts = AgentOptions.Parse(["--no-draw", "--draw-host", "10.0.0.2", "--draw-port", "40000", "--fall-test", "back"]);
        drawOpts.Draw.ShouldBeFalse();
        drawOpts.DrawHost.ShouldBe("10.0.0.2");
        drawOpts.DrawPort.ShouldBe(40000);
        drawOpts.FallTest.ShouldBe("back");
        Should.Throw<ArgumentException>(() => AgentOptions.Parse(["--fall-test", "diagonal"])).ShouldBeOfType<ArgumentException>();
    }

    [Fact]
    public void JointController_RespectsJointTargetsGainOverrideAndFallback()
    {
        var type = RobotType.Nao();
        var current = new Dictionary<string, double> { ["hj1"] = 0.0 };

        var high = new JointController(kp: 0.12).ComputeVelocities(
            type, current, new JointTargets { Gain = 0.5, ["hj1"] = 10.0 })
            .Single(v => v.Joint.Perceptor == "hj1").Velocity;
        high.ShouldBe(5.0, 1e-9);

        foreach (var invalid in new double?[] { null, 0.0, -0.5, double.NaN, double.PositiveInfinity })
        {
            var fallback = new JointController(kp: 0.12).ComputeVelocities(
                type, current, new JointTargets { Gain = invalid, ["hj1"] = 10.0 })
                .Single(v => v.Joint.Perceptor == "hj1").Velocity;
            fallback.ShouldBe(1.2, 1e-9);
        }
    }

    [Fact]
    public void EffectorBuilder_ValidatesSayMessage()
    {
        new EffectorBuilder().AddSay("hello").Build().ShouldBe("(say hello)(syn)");
        Should.Throw<ArgumentException>(() => new EffectorBuilder().AddSay("")).ShouldBeOfType<ArgumentException>();
        Should.Throw<ArgumentException>(() => new EffectorBuilder().AddSay(")(beam 0 0 0")).ShouldBeOfType<ArgumentException>();
        Should.Throw<ArgumentException>(() => new EffectorBuilder().AddSay(new string('a', 21))).ShouldBeOfType<ArgumentException>();
    }

    [Fact]
    public void SkillExecutor_HoldsNonInterruptibleSkillAndResetsOnSwitch()
    {
        var executor = new SkillExecutor();
        var world = new WorldModel();
        var body = new BodyModel(RobotType.Nao());
        var locked = new StubSkill("Locked", interruptible: false);
        var next = new StubSkill("Next", interruptible: true);

        executor.Execute(locked, world, body);
        locked.ResetCount.ShouldBe(1);

        executor.Execute(next, world, body);
        executor.Current.ShouldBeSameAs(locked);
        next.ResetCount.ShouldBe(0);

        locked.Finished = true;
        executor.Execute(next, world, body);
        executor.Current.ShouldBeSameAs(next);
        next.ResetCount.ShouldBe(1);
    }

    [Fact]
    public void AgentRuntime_RebeamsOnPlayModeChangeAndWhenFallen()
    {
        var runtime = new AgentRuntime(new AgentOptions(), new WaveDecisionMaker(), TextWriter.Null);
        const string beforeKickOffUpright = "(time (now 0.02))(GS (t 0) (pm BeforeKickOff))(ACC (n torso) (a 0 0 9.81))";
        const string beforeKickOffFallen = "(time (now 0.02))(GS (t 0) (pm BeforeKickOff))(ACC (n torso) (a 9.8 0 0.5))";
        const string goalLeft = "(time (now 0.02))(GS (t 10) (pm Goal_Left))(ACC (n torso) (a 0 0 9.81))";

        runtime.StepOnce(beforeKickOffUpright).ShouldStartWith("(beam ", Case.Sensitive);
        runtime.StepOnce(beforeKickOffFallen).ShouldNotContain("beam", Case.Sensitive); // within cooldown

        for (var i = 0; i < 48; i++)
        {
            runtime.StepOnce(beforeKickOffFallen).ShouldNotContain("beam", Case.Sensitive);
        }
        runtime.StepOnce(beforeKickOffFallen).ShouldStartWith("(beam ", Case.Sensitive); // cycle 50 cooldown elapsed

        runtime.StepOnce(goalLeft).ShouldStartWith("(beam ", Case.Sensitive); // play mode changed
    }

    [Fact]
    public async Task ServerClient_RoundTripsFramesAndRejectsOversizedHeader()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        await using var client = new ServerClient();
        var acceptTask = listener.AcceptTcpClientAsync(cancellationToken);
        await client.ConnectAsync("127.0.0.1", port, cancellationToken);
        using var server = await acceptTask;
        await using var serverStream = server.GetStream();

        await client.SendFrameAsync("(syn)", cancellationToken);
        var header = new byte[4];
        await serverStream.ReadExactlyAsync(header, cancellationToken);
        BinaryPrimitives.ReadInt32BigEndian(header).ShouldBe(5);
        var payload = new byte[5];
        await serverStream.ReadExactlyAsync(payload, cancellationToken);
        System.Text.Encoding.ASCII.GetString(payload).ShouldBe("(syn)");

        var oversized = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(oversized, ServerClient.MaxFrameBytes + 1);
        await serverStream.WriteAsync(oversized, cancellationToken);

        await Should.ThrowAsync<InvalidDataException>(() => client.ReceiveFrameAsync(cancellationToken));
    }

    private sealed class StubSkill(string name, bool interruptible) : ISkill
    {
        public string Name => name;

        public bool Interruptible => interruptible;

        public bool Finished { get; set; }

        public int ResetCount { get; private set; }

        public bool IsReady(WorldModel world, BodyModel body) => true;

        public JointTargets Execute(WorldModel world, BodyModel body) => [];

        public bool IsFinished() => Finished;

        public void Reset() => ResetCount++;
    }

    private static WorldModel TestWorld(double serverTime)
    {
        var world = new WorldModel();
        world.Update(new SExpParser().Parse($"(time (now {serverTime.ToString(System.Globalization.CultureInfo.InvariantCulture)}))"), new BodyModel(RobotType.Nao()));
        return world;
    }
}
