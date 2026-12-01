using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace Rcss3d.Agent.Communication;

/// <summary>rcssserver3d との TCP 接続。フレームは 4 バイトのビッグエンディアン長プレフィックス付き ASCII。</summary>
public sealed class ServerClient : IAsyncDisposable
{
    /// <summary>受信を許可する最大ペイロード長（バイト）。</summary>
    public const int MaxFrameBytes = 1024 * 1024;

    /// <summary>TCP クライアント（Nagle 無効）。</summary>
    private readonly TcpClient _tcp = new() { NoDelay = true };

    /// <summary>長さプレフィックス受信用バッファ。</summary>
    private readonly byte[] _header = new byte[4];

    /// <summary>接続後のネットワークストリーム。</summary>
    private NetworkStream? _stream;

    /// <summary>サーバーへ接続する。</summary>
    public async Task ConnectAsync(string host, int port, CancellationToken cancellationToken)
    {
        await _tcp.ConnectAsync(host, port, cancellationToken);
        _stream = _tcp.GetStream();
    }

    /// <summary>1 フレームを受信して文字列で返す。</summary>
    /// <exception cref="InvalidDataException">長さが負または <see cref="MaxFrameBytes"/> を超える。</exception>
    /// <exception cref="EndOfStreamException">フレームの途中で接続が切れた。</exception>
    public async Task<string> ReceiveFrameAsync(CancellationToken cancellationToken)
    {
        var stream = Stream;
        await stream.ReadExactlyAsync(_header, cancellationToken);
        var length = BinaryPrimitives.ReadInt32BigEndian(_header);
        if (length < 0 || length > MaxFrameBytes)
        {
            throw new InvalidDataException($"Invalid frame length {length}.");
        }
        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken);
        return Encoding.ASCII.GetString(payload);
    }

    /// <summary>S 式に長さプレフィックスを付けて 1 フレーム送信する。</summary>
    public async Task SendFrameAsync(string sexp, CancellationToken cancellationToken)
    {
        var payloadLength = Encoding.ASCII.GetByteCount(sexp);
        var buffer = new byte[4 + payloadLength];
        BinaryPrimitives.WriteInt32BigEndian(buffer, payloadLength);
        Encoding.ASCII.GetBytes(sexp, buffer.AsSpan(4));
        await Stream.WriteAsync(buffer, cancellationToken);
    }

    /// <summary>接続済みストリーム。未接続なら <see cref="InvalidOperationException"/>。</summary>
    private NetworkStream Stream => _stream ?? throw new InvalidOperationException("Not connected.");

    /// <summary>接続を閉じる。</summary>
    public ValueTask DisposeAsync()
    {
        _tcp.Dispose();
        return ValueTask.CompletedTask;
    }
}
