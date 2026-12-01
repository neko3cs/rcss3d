using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Text;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Drawing;
using Rcss3d.Agent.Runtime;

namespace Rcss3d.Agent.Tests;

[TestClass]
public sealed class RoboVizDrawerTests
{
    private static readonly RgbColor Red = RgbColor.Red;

    private static byte[] Bytes(params object[] parts)
    {
        var result = new List<byte>();
        foreach (var part in parts)
        {
            switch (part)
            {
                case string s:
                    result.AddRange(Encoding.ASCII.GetBytes(s));
                    break;
                case byte[] b:
                    result.AddRange(b);
                    break;
                case int i:
                    result.Add((byte)i);
                    break;
                default:
                    throw new ArgumentException(part.GetType().Name);
            }
        }
        return [.. result];
    }

    [TestMethod]
    [DataRow(1.5f, "1.5000")]
    [DataRow(-1.5f, "-1.500")]
    [DataRow(0f, "0.0000")]
    [DataRow(12.3456789f, "12.345")]
    [DataRow(-14.99f, "-14.99")]
    public void FormatFloat_MatchesSprintfSixCharacters(float value, string expected) =>
        Assert.AreEqual(expected, RoboVizPackets.FormatFloat(value));

    [TestMethod]
    public void BufferSwap_IsTwoZeroBytesAndSetName() =>
        CollectionAssert.AreEqual(Bytes(0, 0, "l_2_status", 0), RoboVizPackets.BufferSwap("l_2_status"));

    [TestMethod]
    public void Point_EncodesPositionSizeColorAndSet() =>
        CollectionAssert.AreEqual(
            Bytes(1, 2, "1.0000", "-2.000", "0.5000", "3.0000", 0xFF, 0, 0, "s", 0),
            RoboVizPackets.Point("s", new Vector3(1f, -2f, 0.5f), 3f, Red));

    [TestMethod]
    public void Line_EncodesBothEndsThicknessColorAndSet() =>
        CollectionAssert.AreEqual(
            Bytes(1, 1, "0.0000", "0.0000", "0.0000", "1.0000", "2.0000", "3.0000", "2.0000", 0, 0xFF, 0, "s", 0),
            RoboVizPackets.Line("s", Vector3.Zero, new Vector3(1f, 2f, 3f), 2f, RgbColor.Green));

    [TestMethod]
    public void Circle_EncodesCenterRadiusThicknessColorAndSet() =>
        CollectionAssert.AreEqual(
            Bytes(1, 0, "-2.000", "0.0000", "0.3000", "2.0000", 0, 0, 0xFF, "s", 0),
            RoboVizPackets.Circle("s", new Vector2(-2f, 0f), 0.3f, 2f, RgbColor.Blue));

    [TestMethod]
    public void Annotation_EncodesPositionColorTextAndSet() =>
        CollectionAssert.AreEqual(
            Bytes(2, 0, "1.0000", "2.0000", "0.6000", 0xFF, 0, 0, "Hi", 0, "s", 0),
            RoboVizPackets.Annotation("s", new Vector3(1f, 2f, 0.6f), "Hi", Red));

    [TestMethod]
    public void AgentAnnotation_EncodesTeamAgentByte()
    {
        CollectionAssert.AreEqual(Bytes(2, 1, 4, 0xFF, 0, 0, "Wave", 0), RoboVizPackets.AgentAnnotation(TeamSide.Left, 5, "Wave", Red));
        CollectionAssert.AreEqual(Bytes(2, 1, 137, 0xFF, 0, 0, "x", 0), RoboVizPackets.AgentAnnotation(TeamSide.Right, 10, "x", Red));
        CollectionAssert.AreEqual(Bytes(2, 2, 0), RoboVizPackets.AgentAnnotation(TeamSide.Left, 1, null, Red));
        Assert.ThrowsExactly<ArgumentException>(() => RoboVizPackets.AgentAnnotation(TeamSide.Unknown, 1, "x", Red));
    }

    [TestMethod]
    public void PlayerSetPrefix_AvoidsPrefixCollisionForTwoDigitNumbers()
    {
        Assert.AreEqual("l_5_", RoboVizDrawer.PlayerSetPrefix(TeamSide.Left, 5));
        Assert.AreEqual("r-10_", RoboVizDrawer.PlayerSetPrefix(TeamSide.Right, 10));
    }

    [TestMethod]
    public async Task RoboVizDrawer_SendsPacketsOverUdp()
    {
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port;
        using var drawer = new RoboVizDrawer("127.0.0.1", port);

        drawer.DrawPoint("s", new Vector3(1f, -2f, 0.5f), 3f, Red);
        drawer.SwapBuffers("s");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var point = await receiver.ReceiveAsync(cts.Token);
        var swap = await receiver.ReceiveAsync(cts.Token);
        CollectionAssert.AreEqual(RoboVizPackets.Point("s", new Vector3(1f, -2f, 0.5f), 3f, Red), point.Buffer);
        CollectionAssert.AreEqual(Bytes(0, 0, "s", 0), swap.Buffer);
    }

    [TestMethod]
    public void RoboVizDrawer_SwallowsSendErrorsAndInvalidValues()
    {
        // Bind and release a port so nothing listens there: sends may trigger ICMP port-unreachable errors.
        int port;
        using (var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        {
            port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
        }
        using var drawer = new RoboVizDrawer("127.0.0.1", port);

        for (var i = 0; i < 20; i++)
        {
            drawer.DrawLine("s", Vector3.Zero, Vector3.One, 1f, Red);
            drawer.SwapBuffers("s");
        }
        drawer.DrawPoint("s", new Vector3(float.NaN, 0f, 0f), 1f, Red);
        Assert.IsGreaterThanOrEqualTo(1L, drawer.DroppedPackets);

        drawer.Dispose();
        drawer.SwapBuffers("s"); // no-op after dispose
    }

    [TestMethod]
    public void AgentRuntime_DrawsStatusAndSwapsPlayerBufferOnceSideIsKnown()
    {
        var drawer = new RecordingDrawer();
        var runtime = new AgentRuntime(new AgentOptions { Unum = 10 }, new WaveDecisionMaker(), TextWriter.Null, drawer);

        runtime.StepOnce("(time (now 0.02))(GS (t 0) (pm PlayOn))");
        Assert.IsEmpty(drawer.Calls); // side unknown

        runtime.StepOnce("(time (now 0.04))(GS (unum 10) (team right) (t 0) (pm PlayOn))(ACC (n torso) (a 0 0 9.81))");
        runtime.StepOnce("(time (now 0.06))(GS (t 0) (pm PlayOn))(ACC (n torso) (a 0 0 9.81))");

        CollectionAssert.AreEqual(
            new[]
            {
                "agent Right 10 Wave Unknown",
                "circle r-10_status <2, -0>",
                "annotation r-10_status",
                "swap r-10_status",
                "circle r-10_status <2, -0>",
                "annotation r-10_status",
                "swap r-10_status",
            },
            drawer.Calls);
    }

    private sealed class RecordingDrawer : IRoboVizDrawer
    {
        public List<string> Calls { get; } = [];

        public void DrawPoint(string set, Vector3 position, float size, RgbColor color) => Calls.Add($"point {set}");

        public void DrawLine(string set, Vector3 from, Vector3 to, float thickness, RgbColor color) => Calls.Add($"line {set}");

        public void DrawCircle(string set, Vector2 center, float radius, float thickness, RgbColor color) =>
            Calls.Add($"circle {set} {center.ToString("0", System.Globalization.CultureInfo.InvariantCulture)}");

        public void DrawAnnotation(string set, Vector3 position, string text, RgbColor color) => Calls.Add($"annotation {set}");

        public void DrawAgentAnnotation(TeamSide side, int unum, string? text, RgbColor color) => Calls.Add($"agent {side} {unum} {text}");

        public void SwapBuffers(string set) => Calls.Add($"swap {set}");

        public void Dispose()
        {
        }
    }
}
