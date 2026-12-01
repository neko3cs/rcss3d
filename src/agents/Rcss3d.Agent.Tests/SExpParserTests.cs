using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Tests;

[TestClass]
public sealed class SExpParserTests
{
    private const string Frame =
        "(time (now 12.34))(GS (unum 2) (team left) (t 0.00) (pm BeforeKickOff))"
        + "(GYR (n torso) (rt 0.01 -0.02 0.03))(ACC (n torso) (a 0.00 0.10 9.81))"
        + "(HJ (n hj1) (ax -1.5))(HJ (n raj2) (ax -45.00))(HJ (n laj1) (ax nan))"
        + "(See (B (pol 3.1 -10.2 -5.0)) (L (pol nan 1 2) (pol 3 4 5)))"
        + "(FRP (n lf) (c 0.01 0.02 -0.02) (f 0.1 0.2 22.5))"
        + "(hear WaveDemo 12.30 self hello)(hear WaveDemo 12.32 -30.5 hi)(Unknown (x 1))";

    [TestMethod]
    public void Parse_ReadsTimeAndGameState()
    {
        var p = new SExpParser().Parse(Frame);

        Assert.AreEqual(12.34, p.ServerTime);
        Assert.IsNotNull(p.GameState);
        Assert.AreEqual("BeforeKickOff", p.GameState.PlayMode);
        Assert.AreEqual(TeamSide.Left, p.GameState.Side);
        Assert.AreEqual(2, p.GameState.Unum);
        Assert.IsNull(p.GameState.ScoreLeft);
    }

    [TestMethod]
    public void Parse_AppliesSymmetryFixAndDropsNanJoints()
    {
        var p = new SExpParser().Parse(Frame);

        Assert.HasCount(2, p.JointAngles);
        Assert.AreEqual(-1.5, p.JointAngles["hj1"]);
        Assert.AreEqual(45.0, p.JointAngles["raj2"]);
        Assert.IsFalse(p.JointAngles.ContainsKey("laj1"));
    }

    [TestMethod]
    public void Parse_ReadsInertialFootVisionAndHear()
    {
        var p = new SExpParser().Parse(Frame);

        Assert.AreEqual(9.81f, p.Accel!.Value.Z, 1e-5f);
        Assert.AreEqual(-0.02f, p.Gyro!.Value.Y, 1e-5f);
        Assert.HasCount(1, p.FootForces);
        Assert.AreEqual(22.5f, p.FootForces[0].Force.Z, 1e-5f);
        Assert.IsTrue(p.HasVision);
        Assert.HasCount(2, p.HeardMessages);
        Assert.IsNull(p.HeardMessages[0].Direction);
        Assert.AreEqual(-30.5, p.HeardMessages[1].Direction);
        Assert.AreEqual("hi", p.HeardMessages[1].Message);
    }

    [TestMethod]
    public void Parse_ToleratesTruncatedAndStrayParentheses()
    {
        var p = new SExpParser().Parse(")(time (now 1.0))(HJ (n hj1) (ax 2");

        Assert.AreEqual(1.0, p.ServerTime);
        Assert.IsEmpty(p.JointAngles);
    }

    [TestMethod]
    public void Parse_DropsNonFiniteValuesAcrossPerceptors()
    {
        const string frame =
            "(time (now nan))(GS (t Infinity) (pm PlayOn) (unum nan))"
            + "(GYR (n torso) (rt 0 Infinity 0))(ACC (n torso) (a nan 0 9.81))"
            + "(HJ (n hj1) (ax Infinity))(HJ (n hj2) (ax -Infinity))";

        var p = new SExpParser().Parse(frame);

        Assert.IsNull(p.ServerTime);
        Assert.IsNotNull(p.GameState);
        Assert.IsNull(p.GameState.GameTime);
        Assert.IsNull(p.GameState.Unum);
        Assert.AreEqual("PlayOn", p.GameState.PlayMode);
        Assert.IsNull(p.Gyro);
        Assert.IsNull(p.Accel);
        Assert.IsEmpty(p.JointAngles);
    }

    [TestMethod]
    public void Parse_DropsHearWithInvalidDirection()
    {
        var p = new SExpParser().Parse("(hear FC-neko3cs 12.30 bogus hi)(hear FC-neko3cs 12.32 self ok)");

        Assert.HasCount(1, p.HeardMessages);
        Assert.IsNull(p.HeardMessages[0].Direction);
        Assert.AreEqual("ok", p.HeardMessages[0].Message);
    }
}
