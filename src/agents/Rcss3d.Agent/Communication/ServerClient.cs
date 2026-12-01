using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace Rcss3d.Agent.Communication;

/// <summary>TCP connection to rcssserver3d using 4-byte big-endian length-prefixed ASCII frames.</summary>
public sealed class ServerClient : IAsyncDisposable
{
    public const int MaxFrameBytes = 1024 * 1024;

    private readonly TcpClient _tcp = new() { NoDelay = true };
    private readonly byte[] _header = new byte[4];
    private NetworkStream? _stream;

    public async Task ConnectAsync(string host, int port, CancellationToken cancellationToken)
    {
        await _tcp.ConnectAsync(host, port, cancellationToken);
        _stream = _tcp.GetStream();
    }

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

    public async Task SendFrameAsync(string sexp, CancellationToken cancellationToken)
    {
        var payloadLength = Encoding.ASCII.GetByteCount(sexp);
        var buffer = new byte[4 + payloadLength];
        BinaryPrimitives.WriteInt32BigEndian(buffer, payloadLength);
        Encoding.ASCII.GetBytes(sexp, buffer.AsSpan(4));
        await Stream.WriteAsync(buffer, cancellationToken);
    }

    private NetworkStream Stream => _stream ?? throw new InvalidOperationException("Not connected.");

    public ValueTask DisposeAsync()
    {
        _tcp.Dispose();
        return ValueTask.CompletedTask;
    }
}
