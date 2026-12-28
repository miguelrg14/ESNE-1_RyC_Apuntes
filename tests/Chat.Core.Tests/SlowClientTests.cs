using System.Net;
using System.Net.Sockets;
using Chat.Core;

namespace Chat.Core.Tests;

/// <summary>Backpressure: one client that stops reading must not stop the chat.</summary>
public sealed class SlowClientTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task ClientThatNeverReads_DoesNotBlockTheOthers_AndIsDisconnected()
    {
        using var stop = new CancellationTokenSource();
        await using var server = new ChatServer(
            IPAddress.Loopback, port: 0, options: new ChatServerOptions { MessageBurst = 100_000, SendQueueCapacity = 64 });
        server.Start();
        Task running = server.RunAsync(stop.Token);

        using var slow = new TcpClient { ReceiveBufferSize = 1024 };
        await slow.ConnectAsync(IPAddress.Loopback, server.Port);
        await slow.GetStream().WriteAsync("slow\n"u8.ToArray()); // And never reads anything.
        await using ChatClient ana = await Join(server.Port, "ana");
        await using ChatClient ben = await Join(server.Port, "ben");

        bool slowLeft = false;
        string text = new('é', ChatProtocol.MaxMessageLength); // 1000 bytes: fills the socket buffers soon.
        for (int i = 0; i < 20_000 && !slowLeft; i++)
        {
            await ana.SendAsync(text).WaitAsync(Timeout);
            string line;
            do
            {
                line = await NextLine(ben);
                slowLeft |= line == "* slow left the chat *";
            }
            while (line != $"ana: {text}");
        }

        while (!slowLeft)
        {
            slowLeft = await NextLine(ben) == "* slow left the chat *";
        }

        Assert.Equal(new[] { "ana", "ben" }, server.Room.Nicknames);
        await stop.CancelAsync();
        await running.WaitAsync(Timeout);
    }

    private static async Task<ChatClient> Join(int port, string nickname)
    {
        ChatClient client = await ChatClient.ConnectAsync("127.0.0.1", port);
        await NextLine(client);
        await client.SendAsync(nickname);
        while (await NextLine(client) != ChatProtocol.HelpText)
        {
        }

        return client;
    }

    private static async Task<string> NextLine(ChatClient client) =>
        await client.ReceiveAsync().AsTask().WaitAsync(Timeout) ?? throw new IOException("The server closed the connection.");
}
