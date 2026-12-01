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
            type, new Dictionary<string, double>(), new JointTargets { ["raj2"] = 200.0 });

        Assert.AreEqual(0.95, velocities.Single(v => v.Joint.Perceptor == "raj2").Velocity, 1e-9);
    }

    [TestMethod]
    public void RobotType_Type4HasToeJoints()
    {
        Assert.AreEqual(22, RobotType.Nao(0).JointCount);
        Assert.AreEqual(24, RobotType.Nao(4).JointCount);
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
    }

    private static WorldModel TestWorld(double serverTime)
    {
        var world = new WorldModel();
        world.Update(new SExpParser().Parse($"(time (now {serverTime.ToString(System.Globalization.CultureInfo.InvariantCulture)}))"), new BodyModel(RobotType.Nao()));
        return world;
    }
}
