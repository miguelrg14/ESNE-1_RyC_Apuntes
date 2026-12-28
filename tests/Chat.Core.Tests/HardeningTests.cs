using Chat.Core;

namespace Chat.Core.Tests;

public sealed class HardeningTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(300);

    [Fact]
    public async Task EndlessLine_IsToldAndClosed()
    {
        await using var test = new TestServer(new ChatServerOptions { MaxLineBytes = 100 });
        using RawClient client = await test.ConnectRawAsync();
        await client.NextAsync(); // Prompt.

        await client.SendAsync([.. Enumerable.Repeat((byte)'x', 100_000)]);

        Assert.Equal(ChatProtocol.LineTooLongNotice, await client.NextAsync());
        Assert.Null(await client.NextAsync());
    }

    [Fact]
    public async Task LineLimit_CountsBytes_AcrossPackets()
    {
        await using var test = new TestServer(new ChatServerOptions { MaxLineBytes = 20 });
        await using ChatClient ben = await test.JoinAsync("ben");
        using RawClient ana = await test.ConnectRawAsync();
        await ana.SendLineAsync("ana");

        // "¡añó!" sent one byte at a time, so every accent is split between two packets.
        foreach (byte b in ChatProtocol.Encoding.GetBytes("¡añó!\n"))
        {
            await ana.SendAsync([b]);
            await Task.Delay(5);
        }

        await TestServer.WaitForAsync(ben, "ana: ¡añó!");

        // 11 characters but 22 bytes, in two pieces.
        await ana.SendAsync(ChatProtocol.Encoding.GetBytes("ññññññ"));
        await ana.SendAsync(ChatProtocol.Encoding.GetBytes("ñññññ"));
        await TestServer.WaitForAsync(ben, "* ana left the chat *");
    }

    [Fact]
    public async Task SilentClient_GetsPing_AndIsDisconnected_WhileChatClientStays()
    {
        await using var test = new TestServer(new ChatServerOptions { PingAfter = Short, PongTimeout = Short });
        await using ChatClient ana = await test.JoinAsync("ana");
        var ghostLeft = new TaskCompletionSource();
        Task anaReading = ana.ReceiveAllAsync(line => // Reading all the time is what answers the PINGs.
        {
            if (line == "* ghost left the chat *")
            {
                ghostLeft.TrySetResult();
            }
        });
        using RawClient ghost = await test.ConnectRawAsync();
        await ghost.SendLineAsync("ghost");

        string? line;
        do
        {
            line = await ghost.NextAsync();
        }
        while (line is not null && line != ChatProtocol.Ping);

        Assert.Equal(ChatProtocol.Ping, line);
        await ghostLeft.Task.WaitAsync(TestServer.Timeout);
        await Task.Delay(Short * 3); // Several heartbeats later.
        Assert.Equal(new[] { "ana" }, test.Server.Room.Nicknames);
        await test.StopAsync();
        await anaReading.WaitAsync(TestServer.Timeout);
    }

    [Fact]
    public async Task PingAndPong_TypedByAUser_AreNormalMessages()
    {
        await using var test = new TestServer();
        await using ChatClient ana = await test.JoinAsync("ana");
        await using ChatClient ben = await test.JoinAsync("ben");

        await ana.SendAsync("PING");
        await ana.SendAsync("PONG");

        await TestServer.WaitForAsync(ben, "ana: PING");
        await TestServer.WaitForAsync(ben, "ana: PONG");
    }

    [Fact]
    public async Task NoNicknameInTime_IsToldAndClosed()
    {
        await using var test = new TestServer(new ChatServerOptions { NicknameTimeout = Short });
        using RawClient client = await test.ConnectRawAsync();
        await client.NextAsync();

        Assert.Equal(ChatProtocol.NicknameTimeoutNotice, await client.NextAsync());
        Assert.Null(await client.NextAsync());
    }

    [Fact]
    public async Task TooManyMessages_AreRefused_WithoutDisconnecting()
    {
        await using var test = new TestServer(new ChatServerOptions { MessageBurst = 2, MessagesPerSecond = 0.001 });
        await using ChatClient ana = await test.JoinAsync("ana");

        await ana.SendAsync("one");
        await ana.SendAsync("two");
        await ana.SendAsync("three");
        await TestServer.WaitForAsync(ana, ChatProtocol.RateLimitNotice);
        await ana.SendAsync(ChatProtocol.QuitCommand); // Never refused.
        await TestServer.WaitForAsync(ana, "Bye!");
        Assert.Null(await TestServer.NextAsync(ana));

        Assert.Equal(new[] { "one", "two" }, test.Server.Room.Store.Recent(10).Where(m => !m.IsNotice).Select(m => m.Text));
    }

    [Fact]
    public async Task FullServer_SaysSo_AndAcceptsAgainWhenSomeoneLeaves()
    {
        await using var test = new TestServer(new ChatServerOptions { MaxClients = 1 });
        ChatClient ana = await test.JoinAsync("ana");

        await using (ChatClient extra = await ChatClient.ConnectAsync("127.0.0.1", test.Port))
        {
            Assert.Equal(ChatProtocol.ServerFullNotice, await TestServer.NextAsync(extra));
            Assert.Null(await TestServer.NextAsync(extra));
        }

        await ana.SendAsync(ChatProtocol.QuitCommand);
        await TestServer.WaitForAsync(ana, "Bye!");
        Assert.Null(await TestServer.NextAsync(ana)); // The slot is free before the server closes.
        await ana.DisposeAsync();

        await using ChatClient ben = await test.JoinAsync("ben");
    }

    [Fact]
    public async Task Shutdown_TellsEveryone_ThenCloses()
    {
        await using var test = new TestServer();
        await using ChatClient ana = await test.JoinAsync("ana");
        using RawClient undecided = await test.ConnectRawAsync();
        await undecided.NextAsync(); // Still choosing a nickname.

        Task anaReads = ReadToTheNoticeAndEnd();
        Task stopping = test.StopAsync();

        Assert.Equal(ChatProtocol.ShutdownNotice, await undecided.NextAsync());
        Assert.Null(await undecided.NextAsync());
        await anaReads;
        await stopping;

        async Task ReadToTheNoticeAndEnd()
        {
            await TestServer.WaitForAsync(ana, ChatProtocol.ShutdownNotice);
            Assert.Null(await TestServer.NextAsync(ana));
            await ana.DisposeAsync();
        }
    }
}

public sealed class TokenBucketTests
{
    private sealed class ManualClock : TimeProvider
    {
        public long Milliseconds { get; set; }

        public override long TimestampFrequency => 1000;

        public override long GetTimestamp() => Milliseconds;
    }

    [Fact]
    public void AllowsABurst_ThenRefills_UpToTheCapacity()
    {
        var clock = new ManualClock();
        var bucket = new TokenBucket(capacity: 2, tokensPerSecond: 1, clock);

        Assert.True(bucket.TryTake());
        Assert.True(bucket.TryTake());
        Assert.False(bucket.TryTake());

        clock.Milliseconds += 500; // Half a token is not enough.
        Assert.False(bucket.TryTake());
        clock.Milliseconds += 500;
        Assert.True(bucket.TryTake());
        Assert.False(bucket.TryTake());

        clock.Milliseconds += 60_000; // A long pause does not save up more than the capacity.
        Assert.True(bucket.TryTake());
        Assert.True(bucket.TryTake());
        Assert.False(bucket.TryTake());
    }
}
