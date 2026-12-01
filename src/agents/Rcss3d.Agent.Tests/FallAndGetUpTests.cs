using System.Globalization;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Runtime;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Tests;

[TestClass]
public sealed class FallAndGetUpTests
{
    private static readonly SExpParser Parser = new();

    private static Perception Acc(double x, double y, double z) =>
        Parser.Parse(string.Create(CultureInfo.InvariantCulture, $"(ACC (n torso) (a {x} {y} {z}))"));

    private static BodyModel BodyAfter(int cycles, double x, double y, double z)
    {
        var body = new BodyModel(RobotType.Nao());
        for (var i = 0; i < cycles; i++)
        {
            body.Update(Acc(x, y, z));
        }
        return body;
    }

    private static WorldModel World(double serverTime, string playMode = "PlayOn") =>
        Update(new WorldModel(), serverTime, playMode);

    private static WorldModel Update(WorldModel world, double serverTime, string playMode = "PlayOn")
    {
        world.Update(
            Parser.Parse(string.Create(CultureInfo.InvariantCulture, $"(time (now {serverTime}))(GS (t 0) (pm {playMode}))")),
            new BodyModel(RobotType.Nao()));
        return world;
    }

    // ---- F-04 BodyModel ----

    [TestMethod]
    [DataRow(0.0, 0.0, 9.81, FallState.Upright)]
    [DataRow(0.0, -9.8, 0.3, FallState.FallenFront)]
    [DataRow(0.0, 9.8, 0.3, FallState.FallenBack)]
    [DataRow(9.8, 0.0, 0.3, FallState.FallenLeft)]
    [DataRow(-9.8, 0.0, 0.3, FallState.FallenRight)]
    public void BodyModel_ClassifiesPostureFromAccelerometer(double x, double y, double z, FallState expected)
    {
        var body = BodyAfter(20, x, y, z);

        Assert.AreEqual(expected, body.FallState);
        Assert.AreEqual(expected != FallState.Upright, body.FallState.IsFallen);
    }

    [TestMethod]
    public void BodyModel_StartsUnknownAndRequiresConsecutiveCycles()
    {
        var body = new BodyModel(RobotType.Nao());
        Assert.AreEqual(FallState.Unknown, body.FallState);
        Assert.IsFalse(body.FallState.IsFallen);

        for (var i = 1; i < BodyModel.ConfirmCycles; i++)
        {
            body.Update(Acc(0, 0, 9.81));
            Assert.AreEqual(FallState.Unknown, body.FallState, $"cycle {i}");
        }
        body.Update(Acc(0, 0, 9.81));
        Assert.AreEqual(FallState.Upright, body.FallState);
    }

    [TestMethod]
    public void BodyModel_IgnoresShortImpactSpikes()
    {
        var body = BodyAfter(20, 0, 0, 9.81);

        // A few cycles of a "lying on the back"-like reading (e.g. collision impact), then back to normal.
        for (var i = 0; i < 3; i++)
        {
            body.Update(Acc(0, 15, -3));
        }
        for (var i = 0; i < 20; i++)
        {
            body.Update(Acc(0, 0, 9.81));
            Assert.AreEqual(FallState.Upright, body.FallState);
        }
    }

    [TestMethod]
    public void BodyModel_IgnoresNonFiniteAccelAndKeepsState()
    {
        var body = BodyAfter(20, 0, -9.8, 0.3);
        body.Update(Acc(double.NaN, 0, 9.81));
        Assert.AreEqual(FallState.FallenFront, body.FallState);
    }

    [TestMethod]
    public void BodyModel_DetectsRecoveryAfterGettingUp()
    {
        var body = BodyAfter(20, 0, 9.8, 0.3);
        Assert.AreEqual(FallState.FallenBack, body.FallState);

        for (var i = 0; i < 20; i++)
        {
            body.Update(Acc(0, 0, 9.81));
        }
        Assert.AreEqual(FallState.Upright, body.FallState);
    }

    // ---- F-09 KeyframeSkill ----

    private static KeyframeSkill TwoSlotSkill() => new(
        "Test",
        [
            new KeyframeSlot(0.1, new Dictionary<string, double> { ["hj1"] = 10.0, ["hj2"] = 20.0 }),
            new KeyframeSlot(0.2, new Dictionary<string, double> { ["hj1"] = -10.0 }),
        ]);

    [TestMethod]
    public void KeyframeSkill_IsNotInterruptible() =>
        Assert.IsFalse(TwoSlotSkill().Interruptible);

    [TestMethod]
    public void KeyframeSkill_InterpolatesFromCurrentAnglesAndAcrossSlots()
    {
        var skill = TwoSlotSkill();
        var body = new BodyModel(RobotType.Nao());
        body.Update(Parser.Parse("(HJ (n hj1) (ax 0))(HJ (n hj2) (ax 0))"));
        var world = World(1.0);
        skill.Reset();

        // Slot 0 (0.1 s): evaluated one step ahead → progress (0 + 0.02) / 0.1 = 0.2.
        var t0 = skill.Execute(world, body);
        Assert.AreEqual(2.0, t0["hj1"], 1e-9);
        Assert.AreEqual(4.0, t0["hj2"], 1e-9);
        Assert.AreEqual(KeyframeSkill.DefaultGain, t0.Gain);

        var t1 = skill.Execute(Update(world, 1.04), body);
        Assert.AreEqual(6.0, t1["hj1"], 1e-9); // (0.04 + 0.02) / 0.1 = 0.6
        Assert.IsFalse(skill.IsFinished());

        // Slot boundary: slot 1 starts from slot 0's targets; hj2 (not listed) holds its last target.
        var t2 = skill.Execute(Update(world, 1.10), body);
        Assert.AreEqual(1, skill.SlotIndex);
        Assert.AreEqual(10.0 + (-20.0 * 0.1), t2["hj1"], 1e-9); // (0 + 0.02) / 0.2 = 0.1
        Assert.AreEqual(20.0, t2["hj2"], 1e-9);
        Assert.IsFalse(skill.IsFinished());
    }

    [TestMethod]
    public void KeyframeSkill_FinishesOnLastStepAndHoldsFinalPose()
    {
        var skill = TwoSlotSkill();
        var body = new BodyModel(RobotType.Nao());
        var world = World(0.0);

        skill.Execute(world, body);
        skill.Execute(Update(world, 0.1), body);   // enters slot 1
        Assert.IsFalse(skill.IsFinished());
        var last = skill.Execute(Update(world, 0.28), body); // (0.18 + 0.02) / 0.2 = 1
        Assert.IsTrue(skill.IsFinished());
        Assert.AreEqual(-10.0, last["hj1"], 1e-9);

        var hold = skill.Execute(Update(world, 1.0), body);
        Assert.IsTrue(skill.IsFinished());
        Assert.AreEqual(-10.0, hold["hj1"], 1e-9);
        Assert.AreEqual(20.0, hold["hj2"], 1e-9);
    }

    [TestMethod]
    public void KeyframeSkill_AdvancesAtMostOneSlotPerCycle()
    {
        var skill = new KeyframeSkill(
            "Short",
            [
                new KeyframeSlot(0.02, new Dictionary<string, double> { ["hj1"] = 10.0 }),
                new KeyframeSlot(0.02, new Dictionary<string, double> { ["hj1"] = 20.0 }),
                new KeyframeSlot(0.02, new Dictionary<string, double> { ["hj1"] = 30.0 }),
            ]);
        var body = new BodyModel(RobotType.Nao());
        var world = World(0.0);

        Assert.AreEqual(10.0, skill.Execute(world, body)["hj1"], 1e-9);
        Assert.AreEqual(20.0, skill.Execute(Update(world, 1.0), body)["hj1"], 1e-9); // late frame: no slot skipped
        Assert.IsFalse(skill.IsFinished());
        Assert.AreEqual(30.0, skill.Execute(Update(world, 2.0), body)["hj1"], 1e-9);
        Assert.IsTrue(skill.IsFinished());
    }

    [TestMethod]
    public void KeyframeSkill_ResetRestartsFromCurrentAngles()
    {
        var skill = TwoSlotSkill();
        var body = new BodyModel(RobotType.Nao());
        var world = World(0.0);
        skill.Execute(world, body);
        skill.Execute(Update(world, 0.1), body);
        skill.Execute(Update(world, 0.3), body);
        Assert.IsTrue(skill.IsFinished());

        skill.Reset();
        Assert.IsFalse(skill.IsFinished());
        Assert.AreEqual(0, skill.SlotIndex);
        body.Update(Parser.Parse("(HJ (n hj1) (ax 5))"));
        var restarted = skill.Execute(Update(world, 5.0), body);
        Assert.AreEqual(5.0 + (10.0 - 5.0) * 0.2, restarted["hj1"], 1e-9);
    }

    [TestMethod]
    public void KeyframeSlot_RejectsInvalidDuration()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new KeyframeSlot(0.0, new Dictionary<string, double>()));
        Assert.ThrowsExactly<ArgumentException>(() => new KeyframeSkill("Empty", []));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    public void GetUpMotions_StartFromZeroPoseAndCoverAllBodyJoints(int type)
    {
        foreach (var motion in new[] { GetUpMotions.GetUpFront(type), GetUpMotions.GetUpBack(type), GetUpMotions.Flip() })
        {
            Assert.AreSame(GetUpMotions.ZeroPose, motion[0].Targets);
            Assert.HasCount(22, motion[^1].Targets);
            foreach (var slot in motion)
            {
                foreach (var joint in slot.Targets.Keys)
                {
                    Assert.IsNotNull(RobotType.Nao(type).FindJoint(joint), joint);
                }
            }
        }
    }

    [TestMethod]
    public void GetUpMotions_UseFcpInternalConvention()
    {
        // FCP r0 Get_Up_Back.xml slot 1: id 16 (laj2) = id 17 (raj2) = -64.761406. Mirror joints carry the same
        // value because FCP angles are already symmetry-corrected; flipping happens only in JointSymmetry.
        var slot = GetUpMotions.GetUpBack(0)[2];
        Assert.AreEqual(-64.761406, slot.Targets["laj2"], 1e-9);
        Assert.AreEqual(-64.761406, slot.Targets["raj2"], 1e-9);
        Assert.AreEqual(0.02, slot.Duration, 1e-12);
    }

    // ---- Decision ----

    [TestMethod]
    [DataRow(0.0, -9.8, 0.3, "GetUpFront")]
    [DataRow(0.0, 9.8, 0.3, "GetUpBack")]
    [DataRow(9.8, 0.0, 0.3, "GetUpSide")]
    [DataRow(-9.8, 0.0, 0.3, "GetUpSide")]
    [DataRow(0.0, 0.0, 9.81, "Wave")]
    public void BasicDecisionMaker_SelectsGetUpForFallDirection(double x, double y, double z, string expected)
    {
        var decision = new BasicDecisionMaker(RobotType.Nao());

        Assert.AreEqual(expected, decision.SelectSkill(World(10.0), BodyAfter(20, x, y, z)).Name);
    }

    [TestMethod]
    [DataRow("BeforeKickOff")]
    [DataRow("Goal_Left")]
    [DataRow("Goal_Right")]
    public void BasicDecisionMaker_DoesNotGetUpInBeamableModes(string playMode)
    {
        var decision = new BasicDecisionMaker(RobotType.Nao());

        Assert.AreSame(decision.Wave, decision.SelectSkill(World(10.0, playMode), BodyAfter(20, 0, 9.8, 0.3)));
    }

    [TestMethod]
    public void BasicDecisionMaker_UsesWaveWhileFallStateUnknown()
    {
        var decision = new BasicDecisionMaker(RobotType.Nao());
        Assert.AreSame(decision.Wave, decision.SelectSkill(World(0.0), new BodyModel(RobotType.Nao())));
    }

    [TestMethod]
    public void SkillExecutor_KeepsGetUpUntilFinishedAndRestartsItIfStillFallen()
    {
        var decision = new BasicDecisionMaker(RobotType.Nao());
        var executor = new SkillExecutor();
        var fallen = BodyAfter(20, 0, 9.8, 0.3);
        var upright = BodyAfter(20, 0, 0, 9.81);
        var world = World(0.0);

        executor.Execute(decision.SelectSkill(world, fallen), world, fallen);
        Assert.AreSame(decision.GetUpBack, executor.Current);

        // Robot reports upright mid-motion: Wave is selected but the get-up keeps running.
        executor.Execute(decision.SelectSkill(Update(world, 0.5), upright), world, upright);
        Assert.AreSame(decision.GetUpBack, executor.Current);

        // Play through to the end, still fallen.
        for (var t = 0.52; !decision.GetUpBack.IsFinished(); t += 0.02)
        {
            Assert.IsLessThan(10.0, t, "get-up never finished");
            executor.Execute(decision.SelectSkill(Update(world, t), fallen), world, fallen);
        }

        // Selected again while still fallen → restarted from the beginning.
        executor.Execute(decision.SelectSkill(Update(world, 20.0), fallen), world, fallen);
        Assert.AreSame(decision.GetUpBack, executor.Current);
        Assert.IsFalse(decision.GetUpBack.IsFinished());
        Assert.AreEqual(0, ((KeyframeSkill)decision.GetUpBack).SlotIndex);
    }

    [TestMethod]
    public void KeyframeSkill_AdvancesSlotAcrossFloatingPointTimeBoundary()
    {
        var skill = new KeyframeSkill("TwoStep",
        [
            new KeyframeSlot(0.02, new Dictionary<string, double> { ["hj1"] = 10.0 }),
            new KeyframeSlot(0.02, new Dictionary<string, double> { ["hj1"] = 20.0 }),
        ]);
        var body = new BodyModel(RobotType.Nao());
        body.Update(Parser.Parse("(HJ (n hj1) (ax 0))"));
        var world = World(12.32);

        var first = skill.Execute(world, body);
        Assert.AreEqual(10.0, first["hj1"], 1e-9);
        Assert.AreEqual(0, skill.SlotIndex);

        // 12.34 - 12.32 = 0.019999999999999574 in IEEE-754 double; must still advance to slot 1.
        var second = skill.Execute(Update(world, 12.34), body);
        Assert.AreEqual(1, skill.SlotIndex);
        Assert.AreEqual(20.0, second["hj1"], 1e-9);
        Assert.IsTrue(skill.IsFinished());
    }

    [TestMethod]
    public void BasicDecisionMaker_RunsFallTestOnlyOnce()
    {
        var decision = new BasicDecisionMaker(RobotType.Nao(), fallTest: "back");
        var upright = BodyAfter(20, 0, 0, 9.81);
        var fallen = BodyAfter(20, 0, 9.8, 0.3);
        var world = World(10.0, "PlayOn");

        Assert.AreEqual("FallTest(back)", decision.SelectSkill(world, upright).Name);
        Assert.AreSame(decision.GetUpBack, decision.SelectSkill(world, fallen));
        Assert.AreSame(decision.Wave, decision.SelectSkill(world, upright));
    }

    [TestMethod]
    public void AgentRuntime_BeamInterruptsActiveGetUp()
    {
        using var log = new StringWriter();
        var decision = new BasicDecisionMaker(RobotType.Nao());
        var runtime = new AgentRuntime(new AgentOptions { Draw = false }, decision, log);

        // Confirm FallenBack during PlayOn so GetUpBack starts.
        for (var i = 0; i < 10; i++)
        {
            runtime.StepOnce($"(time (now {1.0 + i * 0.02:F2}))(GS (t 1) (pm PlayOn))(ACC (n torso) (a 0 9.8 0.3))");
        }
        StringAssert.Contains(log.ToString(), "-> GetUpBack");

        // Transition to Goal_Left triggers beam and must immediately switch back to Wave.
        var msg = runtime.StepOnce("(time (now 2.00))(GS (t 2) (pm Goal_Left))(ACC (n torso) (a 0 9.8 0.3))");
        StringAssert.StartsWith(msg, "(beam ");
        StringAssert.Contains(log.ToString(), "GetUpBack -> Wave");
    }
}
