using System.Net;
using System.Net.Sockets;
using System.Numerics;
using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Drawing;

/// <summary>
/// RoboViz 描画コマンドを UDP で送信する描画器（既定 <c>127.0.0.1:32769</c>）。ソケットは非ブロッキングで、
/// 送信エラー（RoboViz 未起動、バッファ満杯、不正値など）はすべて握りつぶし、制御ループを止めない。
/// </summary>
public sealed class RoboVizDrawer : IRoboVizDrawer
{
    /// <summary>既定の送信先ホスト。</summary>
    public const string DefaultHost = "127.0.0.1";

    /// <summary>既定の送信先 UDP ポート。</summary>
    public const int DefaultPort = 32769;

    /// <summary>送信用 UDP ソケット（接続済み）。</summary>
    private readonly Socket _socket;

    /// <summary>破棄済みなら <c>true</c>。以降の送信は無視する。</summary>
    private bool _disposed;

    /// <summary>送信先へ接続した非ブロッキング UDP ソケットを作成する。</summary>
    /// <exception cref="SocketException">ホスト名を解決できない。</exception>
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

    /// <summary>ホスト名を IP アドレスへ解決する。</summary>
    /// <exception cref="SocketException">アドレスが 1 件も得られない。</exception>
    private static IPAddress ResolveAddress(string host)
    {
        if (IPAddress.TryParse(host, out var parsed))
        {
            return parsed;
        }
        var addresses = Dns.GetHostAddresses(host);
        // IPv4 を優先（localhost が ::1 に解決されると RoboViz に届かない場合があるため）。
        var ipv4 = Array.Find(addresses, a => a.AddressFamily == AddressFamily.InterNetwork);
        if (ipv4 is not null)
        {
            return ipv4;
        }
        return addresses.Length > 0
            ? addresses[0]
            : throw new SocketException((int)SocketError.HostNotFound);
    }

    /// <summary>送信エラーで破棄したパケット数。</summary>
    public long DroppedPackets { get; private set; }

    /// <summary>プレイヤー用のセット名接頭辞を作る（FCP <c>Draw.set_team_side</c> 準拠: <c>l_5_</c>、<c>r-10_</c>）。</summary>
    /// <remarks>RoboViz は名前の前方一致でセットを切り替えるため、2 桁の背番号は <c>-</c> を使い <c>l_1</c> が <c>l_10</c> に一致しないようにする。</remarks>
    public static string PlayerSetPrefix(TeamSide side, int unum) =>
        $"{(side == TeamSide.Right ? 'r' : 'l')}{(unum < 10 ? '_' : '-')}{unum}_";

    /// <summary>点を送信する。座標は m。</summary>
    public void DrawPoint(string set, Vector3 position, float size, RgbColor color) =>
        Send(() => RoboVizPackets.Point(set, position, size, color));

    /// <summary>線分を送信する。座標は m。</summary>
    public void DrawLine(string set, Vector3 from, Vector3 to, float thickness, RgbColor color) =>
        Send(() => RoboVizPackets.Line(set, from, to, thickness, color));

    /// <summary>地面（z = 0）上の円を送信する。座標・半径は m。</summary>
    public void DrawCircle(string set, Vector2 center, float radius, float thickness, RgbColor color) =>
        Send(() => RoboVizPackets.Circle(set, center, radius, thickness, color));

    /// <summary>テキスト注釈を送信する。座標は m。</summary>
    public void DrawAnnotation(string set, Vector3 position, string text, RgbColor color) =>
        Send(() => RoboVizPackets.Annotation(set, position, text, color));

    /// <summary>エージェント頭上注釈を送信する（<paramref name="text"/> が <c>null</c> なら消去）。</summary>
    public void DrawAgentAnnotation(TeamSide side, int unum, string? text, RgbColor color) =>
        Send(() => RoboVizPackets.AgentAnnotation(side, unum, text, color));

    /// <summary>名前が <paramref name="set"/> で始まるセットのバッファ切替を送信する。</summary>
    public void SwapBuffers(string set) => Send(() => RoboVizPackets.BufferSwap(set));

    /// <summary>ソケットを閉じ、以降の送信を無効にする。</summary>
    public void Dispose()
    {
        _disposed = true;
        _socket.Dispose();
    }

    /// <summary>パケットを生成・送信する。失敗時は例外を投げず <see cref="DroppedPackets"/> を加算する。</summary>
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
            // ICMP port unreachable（RoboViz 未起動）、would-block、非有限座標などを想定。
            DroppedPackets++;
        }
    }
}
