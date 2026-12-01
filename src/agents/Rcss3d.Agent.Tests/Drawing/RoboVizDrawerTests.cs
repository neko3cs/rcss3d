using System.Net;
using System.Net.Sockets;
using System.Numerics;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Drawing;
using static Rcss3d.Agent.Tests.Drawing.RoboVizPacketsTests;

namespace Rcss3d.Agent.Tests.Drawing;

/// <summary>RoboViz 描画クライアント（F-15）: UDP で描画パケットを送り、失敗しても制御ループを止めない。</summary>
public static class RoboVizDrawerTests
{
    /// <summary>描画テストで使用する代表色（赤）。</summary>
    private static readonly RgbColor Red = RgbColor.Red;

    public class 選手ごとの描画セット名を生成する
    {
        [Fact]
        public void 一桁の背番号はアンダースコアで二桁はハイフンで区切り前方一致の衝突を避ける()
        {
            RoboVizDrawer.PlayerSetPrefix(TeamSide.Left, 5).ShouldBe("l_5_");
            RoboVizDrawer.PlayerSetPrefix(TeamSide.Right, 10).ShouldBe("r-10_");
        }
    }

    public class UDPで描画パケットを送信する
    {
        [Fact]
        public async Task 描画とバッファ切り替えのパケットを順に送る()
        {
            using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var port = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port;
            using var drawer = new RoboVizDrawer("127.0.0.1", port);

            drawer.DrawPoint("s", new Vector3(1f, -2f, 0.5f), 3f, Red);
            drawer.SwapBuffers("s");

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            var point = await receiver.ReceiveAsync(cts.Token);
            var swap = await receiver.ReceiveAsync(cts.Token);
            point.Buffer.ShouldBe(RoboVizPackets.Point("s", new Vector3(1f, -2f, 0.5f), 3f, Red));
            swap.Buffer.ShouldBe(Bytes(0, 0, "s", 0));
        }

        [Fact]
        public void 送信エラーや不正な座標は例外にせず破棄数として数え破棄後の呼び出しも無視する()
        {
            // ポートを確保してすぐ解放し、誰も待ち受けていない宛先にする（ICMP port unreachable が起き得る）。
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
            drawer.DroppedPackets.ShouldBeGreaterThanOrEqualTo(1L);

            drawer.Dispose();
            Should.NotThrow(() => drawer.SwapBuffers("s"));
        }
    }
}
