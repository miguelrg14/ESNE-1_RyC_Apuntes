using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace Chat.Core;

/// <summary>Client side of the protocol: connect, send lines, and receive lines in the background.</summary>
public sealed class ChatClient : IAsyncDisposable
{
    private readonly TcpClient _tcp;
    private readonly LineConnection _connection;

    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);

    private readonly Stream _stream;

    private ChatClient(TcpClient tcp, Stream stream)
    {
        _tcp = tcp;
        _stream = stream;
        _connection = new LineConnection(stream);
    }

    /// <param name="tls">Encrypt the connection and check the server's certificate as usual.</param>
    /// <param name="trusted">
    /// Implies TLS and accepts this certificate and no other (compared byte by byte), for a self-signed server.
    /// </param>
    public static async Task<ChatClient> ConnectAsync(
        string host, int port, bool tls = false, X509Certificate2? trusted = null, CancellationToken cancellationToken = default)
    {
        var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            Stream stream = tcp.GetStream();
            if (tls || trusted is not null)
            {
                var secure = new SslStream(stream);
                stream = secure;
                var options = new SslClientAuthenticationOptions { TargetHost = host };
                if (trusted is not null)
                {
                    options.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                        certificate is not null && certificate.GetRawCertData().AsSpan().SequenceEqual(trusted.RawData);
                }

                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                limit.CancelAfter(HandshakeTimeout);
                await secure.AuthenticateAsClientAsync(options, limit.Token).ConfigureAwait(false);
            }

            return new ChatClient(tcp, stream);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    public Task SendAsync(string line, CancellationToken cancellationToken = default) =>
        _connection.WriteLineAsync(line, cancellationToken);

    /// <summary>
    /// The next line from the server, or null when the server closed the connection.
    /// The heartbeat is answered here and never reaches the caller.
    /// </summary>
    public async ValueTask<string?> ReceiveAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            string? line = await _connection.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line != ChatProtocol.Ping)
            {
                return line;
            }

            await SendAsync(ChatProtocol.Pong, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Calls <paramref name="onLine"/> for every line until the connection closes.</summary>
    public async Task ReceiveAllAsync(Action<string> onLine, CancellationToken cancellationToken = default)
    {
        try
        {
            while (await ReceiveAsync(cancellationToken).ConfigureAwait(false) is string line)
            {
                onLine(line);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // Connection closed: stop receiving.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync().ConfigureAwait(false);
        await _stream.DisposeAsync().ConfigureAwait(false);
        _tcp.Dispose();
    }
}
