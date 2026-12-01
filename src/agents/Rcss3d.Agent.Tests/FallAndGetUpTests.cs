using System.Globalization;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Runtime;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Tests;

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

    [Theory]
    [InlineData(0.0, 0.0, 9.81, FallState.Upright)]
    [InlineData(0.0, -9.8, 0.3, FallState.FallenFront)]
    [InlineData(0.0, 9.8, 0.3, FallState.FallenBack)]
    [InlineData(9.8, 0.0, 0.3, FallState.FallenLeft)]
    [InlineData(-9.8, 0.0, 0.3, FallState.FallenRight)]
    public void BodyModel_ClassifiesPostureFromAccelerometer(double x, double y, double z, FallState expected)
    {
        var body = BodyAfter(20, x, y, z);

        body.FallState.ShouldBe(expected);
        body.FallState.IsFallen.ShouldBe(expected != FallState.Upright);
    }

    [Fact]
    public void BodyModel_StartsUnknownAndRequiresConsecutiveCycles()
    {
        var body = new BodyModel(RobotType.Nao());
        body.FallState.ShouldBe(FallState.Unknown);
        body.FallState.IsFallen.ShouldBeFalse();

        for (var i = 1; i < BodyModel.ConfirmCycles; i++)
        {
            body.Update(Acc(0, 0, 9.81));
            body.FallState.ShouldBe(FallState.Unknown, $"cycle {i}");
        }
        body.Update(Acc(0, 0, 9.81));
        body.FallState.ShouldBe(FallState.Upright);
    }

    [Fact]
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
            body.FallState.ShouldBe(FallState.Upright);
        }
    }

    [Fact]
    public void BodyModel_IgnoresNonFiniteAccelAndKeepsState()
    {
        var body = BodyAfter(20, 0, -9.8, 0.3);
        body.Update(Acc(double.NaN, 0, 9.81));
        body.FallState.ShouldBe(FallState.FallenFront);
    }

    [Fact]
    public void BodyModel_DetectsRecoveryAfterGettingUp()
    {
        var body = BodyAfter(20, 0, 9.8, 0.3);
        body.FallState.ShouldBe(FallState.FallenBack);

        for (var i = 0; i < 20; i++)
        {
            body.Update(Acc(0, 0, 9.81));
        }
        body.FallState.ShouldBe(FallState.Upright);
    }

    // ---- F-09 KeyframeSkill ----

    private static KeyframeSkill TwoSlotSkill() => new(
        "Test",
        [
            new KeyframeSlot(0.1, new Dictionary<string, double> { ["hj1"] = 10.0, ["hj2"] = 20.0 }),
            new KeyframeSlot(0.2, new Dictionary<string, double> { ["hj1"] = -10.0 }),
        ]);

    [Fact]
    public void KeyframeSkill_IsNotInterruptible() =>
        TwoSlotSkill().Interruptible.ShouldBeFalse();

    [Fact]
    public void KeyframeSkill_InterpolatesFromCurrentAnglesAndAcrossSlots()
    {
        var skill = TwoSlotSkill();
        var body = new BodyModel(RobotType.Nao());
        body.Update(Parser.Parse("(HJ (n hj1) (ax 0))(HJ (n hj2) (ax 0))"));
        var world = World(1.0);
        skill.Reset();

        // Slot 0 (0.1 s): evaluated one step ahead → progress (0 + 0.02) / 0.1 = 0.2.
        var t0 = skill.Execute(world, body);
        t0["hj1"].ShouldBe(2.0, 1e-9);
        t0["hj2"].ShouldBe(4.0, 1e-9);
        t0.Gain.ShouldBe(KeyframeSkill.DefaultGain);

        var t1 = skill.Execute(Update(world, 1.04), body);
        t1["hj1"].ShouldBe(6.0, 1e-9); // (0.04 + 0.02) / 0.1 = 0.6
        skill.IsFinished().ShouldBeFalse();

        // Slot boundary: slot 1 starts from slot 0's targets; hj2 (not listed) holds its last target.
        var t2 = skill.Execute(Update(world, 1.10), body);
        skill.SlotIndex.ShouldBe(1);
        t2["hj1"].ShouldBe(10.0 + (-20.0 * 0.1), 1e-9); // (0 + 0.02) / 0.2 = 0.1
        t2["hj2"].ShouldBe(20.0, 1e-9);
        skill.IsFinished().ShouldBeFalse();
    }

    [Fact]
    public void KeyframeSkill_FinishesOnLastStepAndHoldsFinalPose()
    {
        var skill = TwoSlotSkill();
        var body = new BodyModel(RobotType.Nao());
        var world = World(0.0);

        skill.Execute(world, body);
        skill.Execute(Update(world, 0.1), body);   // enters slot 1
        skill.IsFinished().ShouldBeFalse();
        var last = skill.Execute(Update(world, 0.28), body); // (0.18 + 0.02) / 0.2 = 1
        skill.IsFinished().ShouldBeTrue();
        last["hj1"].ShouldBe(-10.0, 1e-9);

        var hold = skill.Execute(Update(world, 1.0), body);
        skill.IsFinished().ShouldBeTrue();
        hold["hj1"].ShouldBe(-10.0, 1e-9);
        hold["hj2"].ShouldBe(20.0, 1e-9);
    }

    [Fact]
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

        skill.Execute(world, body)["hj1"].ShouldBe(10.0, 1e-9);
        skill.Execute(Update(world, 1.0), body)["hj1"].ShouldBe(20.0, 1e-9); // late frame: no slot skipped
        skill.IsFinished().ShouldBeFalse();
        skill.Execute(Update(world, 2.0), body)["hj1"].ShouldBe(30.0, 1e-9);
        skill.IsFinished().ShouldBeTrue();
    }

    [Fact]
    public void KeyframeSkill_ResetRestartsFromCurrentAngles()
    {
        var skill = TwoSlotSkill();
        var body = new BodyModel(RobotType.Nao());
        var world = World(0.0);
        skill.Execute(world, body);
        skill.Execute(Update(world, 0.1), body);
        skill.Execute(Update(world, 0.3), body);
        skill.IsFinished().ShouldBeTrue();

        skill.Reset();
        skill.IsFinished().ShouldBeFalse();
        skill.SlotIndex.ShouldBe(0);
        body.Update(Parser.Parse("(HJ (n hj1) (ax 5))"));
        var restarted = skill.Execute(Update(world, 5.0), body);
        restarted["hj1"].ShouldBe(5.0 + (10.0 - 5.0) * 0.2, 1e-9);
    }

    [Fact]
    public void KeyframeSlot_RejectsInvalidDuration()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => new KeyframeSlot(0.0, new Dictionary<string, double>()));
        Should.Throw<ArgumentException>(() => new KeyframeSkill("Empty", [])).ShouldBeOfType<ArgumentException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void GetUpMotions_StartFromZeroPoseAndCoverAllBodyJoints(int type)
    {
        foreach (var motion in new[] { GetUpMotions.GetUpFront(type), GetUpMotions.GetUpBack(type), GetUpMotions.Flip() })
        {
            motion[0].Targets.ShouldBeSameAs(GetUpMotions.ZeroPose);
            motion[^1].Targets.Count.ShouldBe(22);
            foreach (var slot in motion)
            {
                foreach (var joint in slot.Targets.Keys)
                {
                    RobotType.Nao(type).FindJoint(joint).ShouldNotBeNull(joint);
                }
            }
        }
    }

    [Fact]
    public void GetUpMotions_UseFcpInternalConvention()
    {
        // FCP r0 Get_Up_Back.xml slot 1: id 16 (laj2) = id 17 (raj2) = -64.761406. Mirror joints carry the same
        // value because FCP angles are already symmetry-corrected; flipping happens only in JointSymmetry.
        var slot = GetUpMotions.GetUpBack(0)[2];
        slot.Targets["laj2"].ShouldBe(-64.761406, 1e-9);
        slot.Targets["raj2"].ShouldBe(-64.761406, 1e-9);
        slot.Duration.ShouldBe(0.02, 1e-12);
    }

    // ---- Decision ----

    [Theory]
    [InlineData(0.0, -9.8, 0.3, "GetUpFront")]
    [InlineData(0.0, 9.8, 0.3, "GetUpBack")]
    [InlineData(9.8, 0.0, 0.3, "GetUpSide")]
    [InlineData(-9.8, 0.0, 0.3, "GetUpSide")]
    [InlineData(0.0, 0.0, 9.81, "Wave")]
    public void BasicDecisionMaker_SelectsGetUpForFallDirection(double x, double y, double z, string expected)
    {
        var decision = new BasicDecisionMaker(RobotType.Nao());

        decision.SelectSkill(World(10.0), BodyAfter(20, x, y, z)).Name.ShouldBe(expected);
    }

    [Theory]
    [InlineData("BeforeKickOff")]
    [InlineData("Goal_Left")]
    [InlineData("Goal_Right")]
    public void BasicDecisionMaker_DoesNotGetUpInBeamableModes(string playMode)
    {
        var decision = new BasicDecisionMaker(RobotType.Nao());

        decision.SelectSkill(World(10.0, playMode), BodyAfter(20, 0, 9.8, 0.3)).ShouldBeSameAs(decision.Wave);
    }

    [Fact]
    public void BasicDecisionMaker_UsesWaveWhileFallStateUnknown()
    {
        var decision = new BasicDecisionMaker(RobotType.Nao());
        decision.SelectSkill(World(0.0), new BodyModel(RobotType.Nao())).ShouldBeSameAs(decision.Wave);
    }

    [Fact]
    public void SkillExecutor_KeepsGetUpUntilFinishedAndRestartsItIfStillFallen()
    {
        var decision = new BasicDecisionMaker(RobotType.Nao());
        var executor = new SkillExecutor();
        var fallen = BodyAfter(20, 0, 9.8, 0.3);
        var upright = BodyAfter(20, 0, 0, 9.81);
        var world = World(0.0);

        executor.Execute(decision.SelectSkill(world, fallen), world, fallen);
        executor.Current.ShouldBeSameAs(decision.GetUpBack);

        // Robot reports upright mid-motion: Wave is selected but the get-up keeps running.
        executor.Execute(decision.SelectSkill(Update(world, 0.5), upright), world, upright);
        executor.Current.ShouldBeSameAs(decision.GetUpBack);

        // Play through to the end, still fallen.
        for (var t = 0.52; !decision.GetUpBack.IsFinished(); t += 0.02)
        {
            t.ShouldBeLessThan(10.0, "get-up never finished");
            executor.Execute(decision.SelectSkill(Update(world, t), fallen), world, fallen);
        }

        // Selected again while still fallen → restarted from the beginning.
        executor.Execute(decision.SelectSkill(Update(world, 20.0), fallen), world, fallen);
        executor.Current.ShouldBeSameAs(decision.GetUpBack);
        decision.GetUpBack.IsFinished().ShouldBeFalse();
        ((KeyframeSkill)decision.GetUpBack).SlotIndex.ShouldBe(0);
    }

    [Fact]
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
        first["hj1"].ShouldBe(10.0, 1e-9);
        skill.SlotIndex.ShouldBe(0);

        // 12.34 - 12.32 = 0.019999999999999574 in IEEE-754 double; must still advance to slot 1.
        var second = skill.Execute(Update(world, 12.34), body);
        skill.SlotIndex.ShouldBe(1);
        second["hj1"].ShouldBe(20.0, 1e-9);
        skill.IsFinished().ShouldBeTrue();
    }

    [Fact]
    public void BasicDecisionMaker_RunsFallTestOnlyOnce()
    {
        var decision = new BasicDecisionMaker(RobotType.Nao(), fallTest: "back");
        var upright = BodyAfter(20, 0, 0, 9.81);
        var fallen = BodyAfter(20, 0, 9.8, 0.3);
        var world = World(10.0, "PlayOn");

        decision.SelectSkill(world, upright).Name.ShouldBe("FallTest(back)");
        decision.SelectSkill(world, fallen).ShouldBeSameAs(decision.GetUpBack);
        decision.SelectSkill(world, upright).ShouldBeSameAs(decision.Wave);
    }

    [Fact]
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
        log.ToString().ShouldContain("-> GetUpBack", Case.Sensitive);

        // Transition to Goal_Left triggers beam and must immediately switch back to Wave.
        var msg = runtime.StepOnce("(time (now 2.00))(GS (t 2) (pm Goal_Left))(ACC (n torso) (a 0 9.8 0.3))");
        msg.ShouldStartWith("(beam ", Case.Sensitive);
        log.ToString().ShouldContain("GetUpBack -> Wave", Case.Sensitive);
    }
}
