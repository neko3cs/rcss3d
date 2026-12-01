using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Tests.Communication;

/// <summary>TCP 送受信（F-01, 仕様 §1.1）: 4 バイト Big-Endian 長プレフィックス付きフレーム。</summary>
public static class ServerClientTests
{
    public class 長さプレフィックス付きフレームを送受信する
    {
        [Fact]
        public async Task 送信するS式の前にBigEndianの4バイトでペイロード長を付ける()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            await using var connection = await LoopbackConnection.OpenAsync(cancellationToken);

            await connection.Client.SendFrameAsync("(syn)", cancellationToken);

            var header = new byte[4];
            await connection.ServerStream.ReadExactlyAsync(header, cancellationToken);
            BinaryPrimitives.ReadInt32BigEndian(header).ShouldBe(5);
            var payload = new byte[5];
            await connection.ServerStream.ReadExactlyAsync(payload, cancellationToken);
            Encoding.ASCII.GetString(payload).ShouldBe("(syn)");
        }

        [Fact]
        public async Task 長さヘッダが上限を超えるフレームを受信するとInvalidDataExceptionを投げる()
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            await using var connection = await LoopbackConnection.OpenAsync(cancellationToken);

            var oversized = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(oversized, ServerClient.MaxFrameBytes + 1);
            await connection.ServerStream.WriteAsync(oversized, cancellationToken);

            await Should.ThrowAsync<InvalidDataException>(() => connection.Client.ReceiveFrameAsync(cancellationToken));
        }
    }

    /// <summary>ループバック上で <see cref="ServerClient"/> と疑似サーバーを接続した組。</summary>
    private sealed class LoopbackConnection : IAsyncDisposable
    {
        /// <summary>疑似サーバー側の TCP リスナー。</summary>
        private readonly TcpListener _listener;

        /// <summary>疑似サーバー側が受理したクライアント接続。</summary>
        private readonly TcpClient _server;

        /// <summary>接続済みのリスナー・クライアント・疑似サーバーを束ねる。</summary>
        private LoopbackConnection(TcpListener listener, ServerClient client, TcpClient server)
        {
            _listener = listener;
            Client = client;
            _server = server;
            ServerStream = server.GetStream();
        }

        /// <summary>テスト対象の <see cref="ServerClient"/>。</summary>
        public ServerClient Client { get; }

        /// <summary>疑似サーバー側の送受信ストリーム。</summary>
        public NetworkStream ServerStream { get; }

        /// <summary>空きポートで疑似サーバーを起動し、クライアントを接続する。</summary>
        public static async Task<LoopbackConnection> OpenAsync(CancellationToken cancellationToken)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var client = new ServerClient();
            var acceptTask = listener.AcceptTcpClientAsync(cancellationToken);
            await client.ConnectAsync("127.0.0.1", port, cancellationToken);
            return new LoopbackConnection(listener, client, await acceptTask);
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await ServerStream.DisposeAsync();
            _server.Dispose();
            await Client.DisposeAsync();
            _listener.Dispose();
        }
    }
}
