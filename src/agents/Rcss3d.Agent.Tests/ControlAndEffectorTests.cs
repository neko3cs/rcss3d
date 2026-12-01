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

[TestClass]
public sealed class ControlAndEffectorTests
{
    [TestMethod]
    public void JointController_AppliesGainAndClampsVelocity()
    {
        var type = RobotType.Nao();
        var targets = new JointTargets { ["hj1"] = 10.0, ["hj2"] = 45.0 };
        var current = new Dictionary<string, double> { ["hj1"] = 0.0, ["hj2"] = -45.0 };

        var velocities = new JointController().ComputeVelocities(type, current, targets)
            .ToDictionary(v => v.Joint.Perceptor, v => v.Velocity);

        Assert.HasCount(22, velocities);
        Assert.AreEqual(1.2, velocities["hj1"], 1e-9);
        Assert.AreEqual(6.0, velocities["hj2"], 1e-9);
        Assert.AreEqual(0.0, velocities["llj1"]);
    }

    [TestMethod]
    public void JointController_ClampsTargetToInternalJointRange()
    {
        var type = RobotType.Nao();
        // raj2 server range is [-95, 1], so the internal range is [-1, 95].
        var velocities = new JointController(kp: 0.01).ComputeVelocities(
            type, new Dictionary<string, double> { ["raj2"] = 0.0 }, new JointTargets { ["raj2"] = 200.0 });

        Assert.AreEqual(0.95, velocities.Single(v => v.Joint.Perceptor == "raj2").Velocity, 1e-9);
    }

    [TestMethod]
    public void JointController_CommandsZeroForUnperceivedJoints()
    {
        var type = RobotType.Nao();
        var velocities = new JointController().ComputeVelocities(
            type, new Dictionary<string, double>(), new JointTargets { ["hj1"] = 45.0 });

        Assert.AreEqual(0.0, velocities.Single(v => v.Joint.Perceptor == "hj1").Velocity, 1e-9);
    }

    [TestMethod]
    public void RobotType_Type4HasToeJointsAndRejectsOutOfRange()
    {
        Assert.AreEqual(22, RobotType.Nao(0).JointCount);
        Assert.AreEqual(24, RobotType.Nao(4).JointCount);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RobotType.Nao(5));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RobotType.Nao(-1));
    }

    [TestMethod]
    public void EffectorBuilder_FlipsSymmetricJointsAndEndsWithSyn()
    {
        var type = RobotType.Nao();
        var message = new EffectorBuilder()
            .AddBeam(-2, 0, 0)
            .AddJointVelocity(type.FindJoint("laj4")!, 1.5)
            .AddJointVelocity(type.FindJoint("raj4")!, 1.5)
            .Build();

        Assert.AreEqual("(beam -2 0 0)(lae4 -1.5)(rae4 1.5)(syn)", message);
    }

    [TestMethod]
    public void Handshake_MessagesMatchProtocol()
    {
        Assert.AreEqual("(scene rsg/agent/nao/nao.rsg)", EffectorBuilder.Scene(null));
        Assert.AreEqual("(scene rsg/agent/nao/nao_hetero.rsg 3)", EffectorBuilder.Scene(3));
        Assert.AreEqual("(init (unum 2)(teamname WaveDemo))", EffectorBuilder.Init(2, "WaveDemo"));
    }

    [TestMethod]
    public void EffectorBuilder_SanitizesNonFiniteInputs()
    {
        var type = RobotType.Nao();
        var message = new EffectorBuilder()
            .AddBeam(double.NaN, double.PositiveInfinity, double.NegativeInfinity)
            .AddJointVelocity(type.FindJoint("hj1")!, double.NaN)
            .AddJointVelocity(type.FindJoint("hj2")!, double.PositiveInfinity)
            .Build();

        Assert.AreEqual("(beam 0 0 0)(he1 0)(he2 0)(syn)", message);
    }

    [TestMethod]
    public void AgentRuntime_WarnsWhenTeamSideRemainsUnknown()
    {
        using var log = new StringWriter();
        var runtime = new AgentRuntime(new AgentOptions(), new WaveDecisionMaker(), log);
        const string frameWithoutSide = "(time (now 0.02))(GS (t 0) (pm BeforeKickOff))(HJ (n hj1) (ax 0))";

        for (var i = 0; i <= 10; i++)
        {
            runtime.StepOnce(frameWithoutSide);
        }

        StringAssert.Contains(log.ToString(), "Warning: team side is still Unknown");
    }

    [TestMethod]
    public void WaveSkill_ProducesExpectedServerTargets()
    {
        const double t = 0.7;
        var targets = new WaveSkill().Execute(TestWorld(t), new BodyModel(RobotType.Nao()));

        // Convert symmetry-flipped joints back to server convention for verification.
        Assert.AreEqual(-45.0 - 25.0 * Math.Sin(3.0 * t), JointSymmetry.Apply("raj2", targets["raj2"]), 1e-9);
        Assert.AreEqual(-45.0 + 35.0 * Math.Cos(4.0 * t), JointSymmetry.Apply("laj4", targets["laj4"]), 1e-9);
        Assert.AreEqual(45.0 - 35.0 * Math.Cos(4.0 * t), JointSymmetry.Apply("raj4", targets["raj4"]), 1e-9);
        Assert.AreEqual(45.0 * Math.Sin(2.0 * t), targets["hj1"], 1e-9);
        Assert.HasCount(22, targets);
    }

    [TestMethod]
    public void AgentRuntime_BeamsOncePerBeamablePlayMode()
    {
        var runtime = new AgentRuntime(new AgentOptions(), new WaveDecisionMaker(), TextWriter.Null);
        const string beforeKickOff = "(time (now 0.02))(GS (t 0) (pm BeforeKickOff))(HJ (n hj1) (ax 0))";

        var first = runtime.StepOnce(beforeKickOff);
        var second = runtime.StepOnce(beforeKickOff);

        StringAssert.StartsWith(first, "(beam -2 0 0)(he1 ");
        Assert.DoesNotContain("beam", second);
        StringAssert.EndsWith(second, "(syn)");
        Assert.AreEqual(2, runtime.Cycles);
    }

    [TestMethod]
    public void AgentOptions_ParsesArguments()
    {
        var o = AgentOptions.Parse(["--host", "10.0.0.1", "--port", "3101", "--team", "Neko", "--unum", "7", "--type", "4", "--beam", "-5", "1.5", "90"]);

        Assert.AreEqual(new AgentOptions
        {
            Host = "10.0.0.1", Port = 3101, TeamName = "Neko", Unum = 7, RobotType = 4, BeamX = -5, BeamY = 1.5, BeamRotation = 90,
        }, o);
        Assert.ThrowsExactly<ArgumentException>(() => AgentOptions.Parse(["--unum", "12"]));
        Assert.ThrowsExactly<ArgumentException>(() => AgentOptions.Parse(["--team", "a b"]));
        Assert.ThrowsExactly<ArgumentException>(() => AgentOptions.Parse(["--beam", "1", "0", "0"]));
        Assert.ThrowsExactly<ArgumentException>(() => AgentOptions.Parse(["--beam", "nan", "0", "0"]));

        var drawOpts = AgentOptions.Parse(["--no-draw", "--draw-host", "10.0.0.2", "--draw-port", "40000", "--fall-test", "back"]);
        Assert.IsFalse(drawOpts.Draw);
        Assert.AreEqual("10.0.0.2", drawOpts.DrawHost);
        Assert.AreEqual(40000, drawOpts.DrawPort);
        Assert.AreEqual("back", drawOpts.FallTest);
        Assert.ThrowsExactly<ArgumentException>(() => AgentOptions.Parse(["--fall-test", "diagonal"]));
    }

    [TestMethod]
    public void JointController_RespectsJointTargetsGainOverrideAndFallback()
    {
        var type = RobotType.Nao();
        var current = new Dictionary<string, double> { ["hj1"] = 0.0 };

        var high = new JointController(kp: 0.12).ComputeVelocities(
            type, current, new JointTargets { Gain = 0.5, ["hj1"] = 10.0 })
            .Single(v => v.Joint.Perceptor == "hj1").Velocity;
        Assert.AreEqual(5.0, high, 1e-9);

        foreach (var invalid in new double?[] { null, 0.0, -0.5, double.NaN, double.PositiveInfinity })
        {
            var fallback = new JointController(kp: 0.12).ComputeVelocities(
                type, current, new JointTargets { Gain = invalid, ["hj1"] = 10.0 })
                .Single(v => v.Joint.Perceptor == "hj1").Velocity;
            Assert.AreEqual(1.2, fallback, 1e-9);
        }
    }

    [TestMethod]
    public void EffectorBuilder_ValidatesSayMessage()
    {
        Assert.AreEqual("(say hello)(syn)", new EffectorBuilder().AddSay("hello").Build());
        Assert.ThrowsExactly<ArgumentException>(() => new EffectorBuilder().AddSay(""));
        Assert.ThrowsExactly<ArgumentException>(() => new EffectorBuilder().AddSay(")(beam 0 0 0"));
        Assert.ThrowsExactly<ArgumentException>(() => new EffectorBuilder().AddSay(new string('a', 21)));
    }

    [TestMethod]
    public void SkillExecutor_HoldsNonInterruptibleSkillAndResetsOnSwitch()
    {
        var executor = new SkillExecutor();
        var world = new WorldModel();
        var body = new BodyModel(RobotType.Nao());
        var locked = new StubSkill("Locked", interruptible: false);
        var next = new StubSkill("Next", interruptible: true);

        executor.Execute(locked, world, body);
        Assert.AreEqual(1, locked.ResetCount);

        executor.Execute(next, world, body);
        Assert.AreSame(locked, executor.Current);
        Assert.AreEqual(0, next.ResetCount);

        locked.Finished = true;
        executor.Execute(next, world, body);
        Assert.AreSame(next, executor.Current);
        Assert.AreEqual(1, next.ResetCount);
    }

    [TestMethod]
    public void AgentRuntime_RebeamsOnPlayModeChangeAndWhenFallen()
    {
        var runtime = new AgentRuntime(new AgentOptions(), new WaveDecisionMaker(), TextWriter.Null);
        const string beforeKickOffUpright = "(time (now 0.02))(GS (t 0) (pm BeforeKickOff))(ACC (n torso) (a 0 0 9.81))";
        const string beforeKickOffFallen = "(time (now 0.02))(GS (t 0) (pm BeforeKickOff))(ACC (n torso) (a 9.8 0 0.5))";
        const string goalLeft = "(time (now 0.02))(GS (t 10) (pm Goal_Left))(ACC (n torso) (a 0 0 9.81))";

        StringAssert.StartsWith(runtime.StepOnce(beforeKickOffUpright), "(beam ");
        Assert.DoesNotContain("beam", runtime.StepOnce(beforeKickOffFallen)); // within cooldown

        for (var i = 0; i < 48; i++)
        {
            Assert.DoesNotContain("beam", runtime.StepOnce(beforeKickOffFallen));
        }
        StringAssert.StartsWith(runtime.StepOnce(beforeKickOffFallen), "(beam "); // cycle 50 cooldown elapsed

        StringAssert.StartsWith(runtime.StepOnce(goalLeft), "(beam "); // play mode changed
    }

    [TestMethod]
    public async Task ServerClient_RoundTripsFramesAndRejectsOversizedHeader()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        await using var client = new ServerClient();
        var acceptTask = listener.AcceptTcpClientAsync();
        await client.ConnectAsync("127.0.0.1", port, CancellationToken.None);
        using var server = await acceptTask;
        await using var serverStream = server.GetStream();

        await client.SendFrameAsync("(syn)", CancellationToken.None);
        var header = new byte[4];
        await serverStream.ReadExactlyAsync(header);
        Assert.AreEqual(5, BinaryPrimitives.ReadInt32BigEndian(header));
        var payload = new byte[5];
        await serverStream.ReadExactlyAsync(payload);
        Assert.AreEqual("(syn)", System.Text.Encoding.ASCII.GetString(payload));

        var oversized = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(oversized, ServerClient.MaxFrameBytes + 1);
        await serverStream.WriteAsync(oversized);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.ReceiveFrameAsync(CancellationToken.None));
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
