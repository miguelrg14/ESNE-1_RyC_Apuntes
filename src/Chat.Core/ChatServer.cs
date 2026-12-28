using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace Chat.Core;

/// <summary>
/// Group chat server. It accepts any number of clients; each one is served by its own asynchronous task,
/// and has its own outgoing queue, so a slow client never blocks the others.
/// </summary>
public sealed class ChatServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly Action<string> _log;
    private readonly List<Task> _clients = [];
    private readonly Lock _clientsGate = new();
    private readonly ChatServerOptions _options;
    private readonly X509Certificate2? _certificate;
    private int _admitted;

    /// <param name="port">0 lets the operating system choose a free port (used by the tests).</param>
    /// <param name="log">Where server events are written; the console app passes Console.WriteLine.</param>
    /// <param name="certificate">With a certificate (and its private key) every connection uses TLS.</param>
    public ChatServer(
        IPAddress address, int port, Action<string>? log = null, ChatRoom? room = null,
        ChatServerOptions? options = null, X509Certificate2? certificate = null)
    {
        _options = options ?? new ChatServerOptions();
        _certificate = certificate;
        _listener = new TcpListener(address, port);
        _log = log ?? (_ => { });
        Room = room ?? new ChatRoom();
    }

    public ChatRoom Room { get; }

    /// <summary>The port actually in use (useful when the server was created with port 0).</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Starts listening. Call before <see cref="RunAsync"/> so that <see cref="Port"/> is known.</summary>
    public void Start()
    {
        _listener.Start();
        _log($"Server listening on port {Port}. Press Ctrl+C to stop.");
    }

    /// <summary>Accepts clients until <paramref name="cancellationToken"/> is cancelled.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                    _log($"Connection from {client.Client.RemoteEndPoint}.");
                }
                catch (SocketException ex)
                {
                    // One client that leaves while it connects must not stop the server for everybody.
                    _log($"Could not accept a connection: {ex.Message}");
                    await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                // Only this loop adds to the count, so checking and then incrementing is safe.
                bool admitted = Volatile.Read(ref _admitted) < _options.MaxClients;
                if (admitted)
                {
                    Interlocked.Increment(ref _admitted);
                }

                Task task = ServeClientAsync(client, admitted, cancellationToken);
                lock (_clientsGate)
                {
                    _clients.RemoveAll(t => t.IsCompleted);
                    _clients.Add(task);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        finally
        {
            _listener.Stop();
            Task[] running;
            lock (_clientsGate)
            {
                running = [.. _clients];
            }

            await Task.WhenAll(running).ConfigureAwait(false);
            _log("Server stopped.");
        }
    }

    /// <summary>Stops listening. Cancel the token given to <see cref="RunAsync"/> to disconnect the clients.</summary>
    public ValueTask DisposeAsync()
    {
        _listener.Stop();
        _listener.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task ServeClientAsync(TcpClient client, bool admitted, CancellationToken cancellationToken)
    {
        using (client)
        {
            ClientSession? session = null;
            SslStream? tls = null;
            TcpMember? member = null;
            try
            {
                Stream stream = client.GetStream();
                if (_certificate is not null)
                {
                    stream = tls = new SslStream(stream);
                    await AuthenticateAsync(tls, cancellationToken).ConfigureAwait(false);
                }

                session = new ClientSession(client, stream, _options);
                if (!admitted)
                {
                    _log("Server full: connection refused.");
                    session.Send(ChatProtocol.ServerFullNotice);
                    return;
                }

                using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Aborted);
                member = await RegisterAsync(session, stop.Token).ConfigureAwait(false);
                if (member is null)
                {
                    return; // The client left, or took too long, before choosing a nickname.
                }

                await SendWelcomeAsync(member, stop.Token).ConfigureAwait(false);
                await Room.AnnounceAsync($"{member.Nickname} joined the chat", except: member, stop.Token).ConfigureAwait(false);
                await ChatLoopAsync(session, member, stop.Token).ConfigureAwait(false);
            }
            catch (LineTooLongException)
            {
                _log("Line too long: disconnecting.");
                session?.Send(ChatProtocol.LineTooLongNotice);
            }
            catch (TimeoutException)
            {
                _log($"{member?.Nickname} did not answer the heartbeat.");
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or AuthenticationException)
            {
                // Connection lost, handshake failed or server stopping: handled below like a normal goodbye.
            }
            finally
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    session?.Send(ChatProtocol.ShutdownNotice);
                }

                if (member is not null && Room.Leave(member))
                {
                    _log($"{member.Nickname} disconnected.");
                    await Room.AnnounceAsync($"{member.Nickname} left the chat", except: member, CancellationToken.None).ConfigureAwait(false);
                }

                if (admitted)
                {
                    Interlocked.Decrement(ref _admitted);
                }

                if (session is not null)
                {
                    await session.CloseAsync(_options.CloseTimeout).ConfigureAwait(false);
                }

                if (tls is not null)
                {
                    await tls.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
    }

    private async Task AuthenticateAsync(SslStream tls, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_options.TlsHandshakeTimeout);
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, limit.Token)
            .ConfigureAwait(false);
    }

    /// <summary>Asks for a nickname until the client sends a valid, free one, within a time limit.</summary>
    private async Task<TcpMember?> RegisterAsync(ClientSession session, CancellationToken cancellationToken)
    {
        session.Send(ChatProtocol.NicknamePrompt);
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            TimeSpan left = _options.NicknameTimeout - Stopwatch.GetElapsedTime(started);
            string? nickname;
            try
            {
                // WaitAsync gives up waiting without cancelling the socket read, so the notice can still be sent.
                nickname = await session.ReadLineAsync().AsTask()
                    .WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                session.Send(ChatProtocol.NicknameTimeoutNotice);
                return null;
            }

            if (nickname is null)
            {
                return null;
            }

            if (nickname == ChatProtocol.Pong)
            {
                continue;
            }

            var member = new TcpMember(nickname.Trim(), session);
            if (Room.TryJoin(member, out string? error))
            {
                _log($"{member.Nickname} joined.");
                return member;
            }

            session.Send($"{error} Try another one:");
        }
    }

    /// <summary>
    /// Heartbeat: a half-open connection (cable unplugged, machine asleep) never reports an error, so a
    /// silent client is asked for a sign of life. Any line counts. Throws TimeoutException if there is none.
    /// </summary>
    private async Task<string?> ReadAliveAsync(ClientSession session, CancellationToken cancellationToken)
    {
        Task<string?> read = session.ReadLineAsync().AsTask();
        try
        {
            return await read.WaitAsync(_options.PingAfter, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            session.Send(ChatProtocol.Ping);
            return await read.WaitAsync(_options.PongTimeout, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>New members see who is online and the recent messages, like opening a group in a messaging app.</summary>
    private async Task SendWelcomeAsync(TcpMember member, CancellationToken cancellationToken)
    {
        await member.SendAsync($"Hi {member.Nickname}! Online: {string.Join(", ", Room.Nicknames)}.", cancellationToken).ConfigureAwait(false);
        await member.SendAsync(ChatProtocol.HelpText, cancellationToken).ConfigureAwait(false);
        await SendHistoryAsync(member, cancellationToken).ConfigureAwait(false);
    }

    private Task SendHistoryAsync(TcpMember member, CancellationToken cancellationToken) =>
        SendListAsync(member, Room.Store.Recent(ChatProtocol.HistorySize), count => $"last {Messages(count)}", "(no messages yet)", cancellationToken);

    private Task SendSearchAsync(TcpMember member, string text, CancellationToken cancellationToken) =>
        text.Length == 0
            ? member.SendAsync($"Usage: {ChatProtocol.SearchCommand} <text>", cancellationToken)
            : SendListAsync(member, Room.Store.Search(text, ChatProtocol.HistorySize), count => $"{Messages(count)} containing \"{text}\"", $"No messages contain \"{text}\".", cancellationToken);

    private async Task SendStatsAsync(TcpMember member, CancellationToken cancellationToken)
    {
        IReadOnlyList<AuthorStats> stats = Room.Store.MessagesPerAuthor(limit: 10);
        await member.SendAsync(
            stats.Count == 0
                ? "Nobody has written anything yet."
                : $"Most active: {string.Join(", ", stats.Select(s => $"{s.Author} ({s.Messages})"))}",
            cancellationToken).ConfigureAwait(false);
    }

    private static string Messages(int count) => count == 1 ? "1 message" : $"{count} messages";

    /// <summary>Sends a header with the count, the messages with their time, and a closing line.</summary>
    private static async Task SendListAsync(
        TcpMember member, IReadOnlyList<ChatMessage> messages, Func<int, string> header, string emptyText, CancellationToken cancellationToken)
    {
        if (messages.Count == 0)
        {
            await member.SendAsync(emptyText, cancellationToken).ConfigureAwait(false);
            return;
        }

        await member.SendAsync($"--- {header(messages.Count)} ---", cancellationToken).ConfigureAwait(false);
        foreach (ChatMessage message in messages)
        {
            await member.SendAsync($"[{message.SentAt.ToLocalTime():HH:mm}] {message}", cancellationToken).ConfigureAwait(false);
        }

        await member.SendAsync("---", cancellationToken).ConfigureAwait(false);
    }

    private async Task ChatLoopAsync(ClientSession session, TcpMember member, CancellationToken cancellationToken)
    {
        var allowance = new TokenBucket(_options.MessageBurst, _options.MessagesPerSecond);
        while (await ReadAliveAsync(session, cancellationToken).ConfigureAwait(false) is string line)
        {
            // A client that keeps sending never reaches the waits above, so cancellation is checked here too.
            cancellationToken.ThrowIfCancellationRequested();

            string text = line.Trim();
            if (text.Length == 0 || line == ChatProtocol.Pong)
            {
                continue;
            }

            if (!text.Equals(ChatProtocol.QuitCommand, StringComparison.OrdinalIgnoreCase) && !allowance.TryTake())
            {
                session.Send(ChatProtocol.RateLimitNotice);
                continue;
            }

            switch (text.ToLowerInvariant())
            {
                case ChatProtocol.QuitCommand:
                    await member.SendAsync("Bye!", cancellationToken).ConfigureAwait(false);
                    return;
                case ChatProtocol.WhoCommand:
                    await member.SendAsync($"Online: {string.Join(", ", Room.Nicknames)}", cancellationToken).ConfigureAwait(false);
                    break;
                case ChatProtocol.HistoryCommand:
                    await SendHistoryAsync(member, cancellationToken).ConfigureAwait(false);
                    break;
                case ChatProtocol.HelpCommand:
                    await member.SendAsync(ChatProtocol.HelpText, cancellationToken).ConfigureAwait(false);
                    break;
                case ChatProtocol.StatsCommand:
                    await SendStatsAsync(member, cancellationToken).ConfigureAwait(false);
                    break;
                case var command when command == ChatProtocol.SearchCommand || command.StartsWith(ChatProtocol.SearchCommand + " ", StringComparison.Ordinal):
                    await SendSearchAsync(member, text[ChatProtocol.SearchCommand.Length..].Trim(), cancellationToken).ConfigureAwait(false);
                    break;
                default:
                    _log($"{member.Nickname}: {text}");
                    await Room.SendMessageAsync(member, text, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }
    }

    private sealed class TcpMember(string nickname, ClientSession session) : IChatMember
    {
        public string Nickname { get; } = nickname;

        public Task SendAsync(string line, CancellationToken cancellationToken = default)
        {
            session.Send(line);
            return Task.CompletedTask;
        }
    }
}
