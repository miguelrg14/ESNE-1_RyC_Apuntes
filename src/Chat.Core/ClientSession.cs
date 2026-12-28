using System.Net.Sockets;
using System.Threading.Channels;

namespace Chat.Core;

/// <summary>
/// The server's side of one connection. Sending only puts the line in a bounded queue that this
/// connection's own task writes to the network, so whoever sends never waits for a slow reader
/// (backpressure: when the queue is full the slow client is dropped instead of slowing down the rest).
/// </summary>
internal sealed class ClientSession
{
    private readonly TcpClient _client;
    private readonly LineConnection _connection;
    private readonly Channel<string> _outgoing;
    private readonly CancellationTokenSource _abort = new();
    private readonly Task _writer;
    private volatile bool _closing;

    public ClientSession(TcpClient client, Stream stream, ChatServerOptions options)
    {
        _client = client;
        _connection = new LineConnection(stream, options.MaxLineBytes);
        _outgoing = Channel.CreateBounded<string>(options.SendQueueCapacity);
        Aborted = _abort.Token;
        _writer = WriteQueuedAsync();
    }

    /// <summary>Cancelled when the connection has to be dropped: queue full or broken socket.</summary>
    public CancellationToken Aborted { get; }

    public ValueTask<string?> ReadLineAsync() => _connection.ReadLineAsync();

    public void Send(string line)
    {
        if (!_outgoing.Writer.TryWrite(line) && !_closing)
        {
            Abort();
        }
    }

    // CancelAsync so that the dropped client's cleanup does not run inside the sender's call.
    private void Abort() => _ = _abort.CancelAsync();

    private async Task WriteQueuedAsync()
    {
        try
        {
            await foreach (string line in _outgoing.Reader.ReadAllAsync(Aborted).ConfigureAwait(false))
            {
                await _connection.WriteLineAsync(line, Aborted).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            Abort(); // The connection is broken: end the read loop too.
        }
    }

    /// <summary>
    /// Delivers what is queued and ends the connection, within the time limit. The incoming bytes are
    /// drained until the client closes: closing with unread data resets the connection, and the client
    /// could lose the last lines (why it was disconnected).
    /// </summary>
    public async Task CloseAsync(TimeSpan timeout)
    {
        _closing = true;
        _outgoing.Writer.TryComplete();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Aborted);
        limit.CancelAfter(timeout);
        try
        {
            await _writer.WaitAsync(limit.Token).ConfigureAwait(false);
            _client.Client.Shutdown(SocketShutdown.Send);
            var discarded = new byte[4096];
            while (await _client.Client.ReceiveAsync(discarded, limit.Token).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            Abort(); // Too slow or already gone: the caller closes the socket.
        }
    }
}
