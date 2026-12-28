namespace Chat.Core;

/// <summary>The limits that protect the server. The tests use small values and short times.</summary>
public sealed record ChatServerOptions
{
    /// <summary>Lines waiting to be sent to one client; a client that falls further behind is disconnected.</summary>
    public int SendQueueCapacity { get; init; } = 512;

    /// <summary>A full message (500 characters) takes at most 2000 bytes in UTF-8.</summary>
    public int MaxLineBytes { get; init; } = 4096;

    /// <summary>Silence after which the server sends PING.</summary>
    public TimeSpan PingAfter { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Further silence after the PING after which the client is considered gone.</summary>
    public TimeSpan PongTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan NicknameTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Messages (or commands) a member can send at once.</summary>
    public int MessageBurst { get; init; } = 10;

    /// <summary>How fast that allowance comes back.</summary>
    public double MessagesPerSecond { get; init; } = 2;

    public int MaxClients { get; init; } = 200;

    /// <summary>Time to deliver the last lines before a connection is closed.</summary>
    public TimeSpan CloseTimeout { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan TlsHandshakeTimeout { get; init; } = TimeSpan.FromSeconds(10);
}
