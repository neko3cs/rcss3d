using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Tests;

public sealed class SExpParserTests
{
    private const string Frame =
        "(time (now 12.34))(GS (unum 2) (team left) (t 0.00) (pm BeforeKickOff))"
        + "(GYR (n torso) (rt 0.01 -0.02 0.03))(ACC (n torso) (a 0.00 0.10 9.81))"
        + "(HJ (n hj1) (ax -1.5))(HJ (n raj2) (ax -45.00))(HJ (n laj1) (ax nan))"
        + "(See (B (pol 3.1 -10.2 -5.0)) (L (pol nan 1 2) (pol 3 4 5)))"
        + "(FRP (n lf) (c 0.01 0.02 -0.02) (f 0.1 0.2 22.5))"
        + "(hear WaveDemo 12.30 self hello)(hear WaveDemo 12.32 -30.5 hi)(Unknown (x 1))";

    [Fact]
    public void Parse_ReadsTimeAndGameState()
    {
        var p = new SExpParser().Parse(Frame);

        p.ServerTime.ShouldBe(12.34);
        var gameState = p.GameState.ShouldNotBeNull();
        gameState.PlayMode.ShouldBe("BeforeKickOff");
        gameState.Side.ShouldBe(TeamSide.Left);
        gameState.Unum.ShouldBe(2);
        gameState.ScoreLeft.ShouldBeNull();
    }

    [Fact]
    public void Parse_AppliesSymmetryFixAndDropsNanJoints()
    {
        var p = new SExpParser().Parse(Frame);

        p.JointAngles.Count.ShouldBe(2);
        p.JointAngles["hj1"].ShouldBe(-1.5);
        p.JointAngles["raj2"].ShouldBe(45.0);
        p.JointAngles.ContainsKey("laj1").ShouldBeFalse();
    }

    [Fact]
    public void Parse_ReadsInertialFootVisionAndHear()
    {
        var p = new SExpParser().Parse(Frame);

        p.Accel!.Value.Z.ShouldBe(9.81f, 1e-5f);
        p.Gyro!.Value.Y.ShouldBe(-0.02f, 1e-5f);
        p.FootForces.Count.ShouldBe(1);
        p.FootForces[0].Force.Z.ShouldBe(22.5f, 1e-5f);
        p.HasVision.ShouldBeTrue();
        p.HeardMessages.Count.ShouldBe(2);
        p.HeardMessages[0].Direction.ShouldBeNull();
        p.HeardMessages[1].Direction.ShouldBe(-30.5);
        p.HeardMessages[1].Message.ShouldBe("hi");
    }

    [Fact]
    public void Parse_ToleratesTruncatedAndStrayParentheses()
    {
        var p = new SExpParser().Parse(")(time (now 1.0))(HJ (n hj1) (ax 2");

        p.ServerTime.ShouldBe(1.0);
        p.JointAngles.ShouldBeEmpty();
    }

    [Fact]
    public void Parse_DropsNonFiniteValuesAcrossPerceptors()
    {
        const string frame =
            "(time (now nan))(GS (t Infinity) (pm PlayOn) (unum nan))"
            + "(GYR (n torso) (rt 0 Infinity 0))(ACC (n torso) (a nan 0 9.81))"
            + "(HJ (n hj1) (ax Infinity))(HJ (n hj2) (ax -Infinity))";

        var p = new SExpParser().Parse(frame);

        p.ServerTime.ShouldBeNull();
        var gameState = p.GameState.ShouldNotBeNull();
        gameState.GameTime.ShouldBeNull();
        gameState.Unum.ShouldBeNull();
        gameState.PlayMode.ShouldBe("PlayOn");
        p.Gyro.ShouldBeNull();
        p.Accel.ShouldBeNull();
        p.JointAngles.ShouldBeEmpty();
    }

    [Fact]
    public void Parse_DropsHearWithInvalidDirection()
    {
        var p = new SExpParser().Parse("(hear FC-neko3cs 12.30 bogus hi)(hear FC-neko3cs 12.32 self ok)");

        p.HeardMessages.Count.ShouldBe(1);
        p.HeardMessages[0].Direction.ShouldBeNull();
        p.HeardMessages[0].Message.ShouldBe("ok");
    }
}
