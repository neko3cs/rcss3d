using System.Net;
using System.Net.Sockets;
using System.Numerics;
using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Drawing;

/// <summary>
/// Sends RoboViz draw commands over UDP (default <c>127.0.0.1:32769</c>). The socket is non-blocking and every
/// send error (RoboViz not running, buffer full, invalid value, ...) is swallowed so drawing can never stall or
/// crash the control loop.
/// </summary>
public sealed class RoboVizDrawer : IRoboVizDrawer
{
    public const string DefaultHost = "127.0.0.1";
    public const int DefaultPort = 32769;

    private readonly Socket _socket;
    private bool _disposed;

    /// <exception cref="SocketException">The host could not be resolved.</exception>
    public RoboVizDrawer(string host = DefaultHost, int port = DefaultPort)
    {
        var address = ResolveAddress(host);
        _socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
        try
        {
            _socket.Connect(new IPEndPoint(address, port));
        }
        catch
        {
            _socket.Dispose();
            throw;
        }
    }

    private static IPAddress ResolveAddress(string host)
    {
        if (IPAddress.TryParse(host, out var parsed))
        {
            return parsed;
        }
        var addresses = Dns.GetHostAddresses(host);
        var ipv4 = Array.Find(addresses, a => a.AddressFamily == AddressFamily.InterNetwork);
        if (ipv4 is not null)
        {
            return ipv4;
        }
        return addresses.Length > 0
            ? addresses[0]
            : throw new SocketException((int)SocketError.HostNotFound);
    }

    /// <summary>Number of packets dropped because of a send error.</summary>
    public long DroppedPackets { get; private set; }

    /// <summary>Builds the set-name prefix for a player (FCP <c>Draw.set_team_side</c>: <c>l_5_</c>, <c>r-10_</c>).</summary>
    /// <remarks>RoboViz swaps every set starting with the given name, so 2-digit numbers use '-' to keep <c>l_1</c> from matching <c>l_10</c>.</remarks>
    public static string PlayerSetPrefix(TeamSide side, int unum) =>
        $"{(side == TeamSide.Right ? 'r' : 'l')}{(unum < 10 ? '_' : '-')}{unum}_";

    public void DrawPoint(string set, Vector3 position, float size, RgbColor color) =>
        Send(() => RoboVizPackets.Point(set, position, size, color));

    public void DrawLine(string set, Vector3 from, Vector3 to, float thickness, RgbColor color) =>
        Send(() => RoboVizPackets.Line(set, from, to, thickness, color));

    public void DrawCircle(string set, Vector2 center, float radius, float thickness, RgbColor color) =>
        Send(() => RoboVizPackets.Circle(set, center, radius, thickness, color));

    public void DrawAnnotation(string set, Vector3 position, string text, RgbColor color) =>
        Send(() => RoboVizPackets.Annotation(set, position, text, color));

    public void DrawAgentAnnotation(TeamSide side, int unum, string? text, RgbColor color) =>
        Send(() => RoboVizPackets.AgentAnnotation(side, unum, text, color));

    public void SwapBuffers(string set) => Send(() => RoboVizPackets.BufferSwap(set));

    public void Dispose()
    {
        _disposed = true;
        _socket.Dispose();
    }

    private void Send(Func<byte[]> build)
    {
        if (_disposed)
        {
            return;
        }
        try
        {
            _socket.Send(build());
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException or ObjectDisposedException)
        {
            // ICMP "port unreachable" (RoboViz not running), would-block, or a non-finite coordinate.
            DroppedPackets++;
        }
    }
}
