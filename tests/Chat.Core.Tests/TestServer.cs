using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Chat.Core;

namespace Chat.Core.Tests;

/// <summary>A server running on a free local port, stopped (with a time limit) when disposed.</summary>
internal sealed class TestServer : IAsyncDisposable
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly CancellationTokenSource _stop = new();
    private readonly Task _running;

    public TestServer(ChatServerOptions? options = null, X509Certificate2? certificate = null)
    {
        Server = new ChatServer(IPAddress.Loopback, port: 0, options: options, certificate: certificate);
        Server.Start();
        _running = Server.RunAsync(_stop.Token);
    }

    public ChatServer Server { get; }

    public int Port => Server.Port;

    public async Task StopAsync()
    {
        await _stop.CancelAsync();
        await _running.WaitAsync(Timeout);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        await Server.DisposeAsync();
        _stop.Dispose();
    }

    public async Task<ChatClient> JoinAsync(string nickname, X509Certificate2? trusted = null)
    {
        ChatClient client = await ChatClient.ConnectAsync("127.0.0.1", Port, trusted: trusted).WaitAsync(Timeout);
        await NextAsync(client);
        await client.SendAsync(nickname);
        await WaitForAsync(client, ChatProtocol.HelpText);
        return client;
    }

    public static async Task<string?> NextAsync(ChatClient client) =>
        await client.ReceiveAsync().AsTask().WaitAsync(Timeout);

    public static async Task WaitForAsync(ChatClient client, string expected)
    {
        using var limit = new CancellationTokenSource(Timeout);
        while (await client.ReceiveAsync(limit.Token) is string line)
        {
            if (line == expected)
            {
                return;
            }
        }

        throw new IOException($"Closed before \"{expected}\".");
    }

    /// <summary>A client without ChatClient's manners: it sends exactly what the test says.</summary>
    public async Task<RawClient> ConnectRawAsync()
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, Port);
        return new RawClient(tcp);
    }
}

internal sealed class RawClient(TcpClient tcp) : IDisposable
{
    private readonly LineConnection _lines = new(tcp.GetStream());

    public async Task<string?> NextAsync() => await _lines.ReadLineAsync().AsTask().WaitAsync(TestServer.Timeout);

    public async Task SendAsync(byte[] bytes) => await tcp.GetStream().WriteAsync(bytes).AsTask().WaitAsync(TestServer.Timeout);

    public Task SendLineAsync(string line) => SendAsync(ChatProtocol.Encoding.GetBytes(line + "\n"));

    public void Dispose() => tcp.Dispose();
}
