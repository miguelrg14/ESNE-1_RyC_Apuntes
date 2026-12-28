using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Chat.Core;

namespace Chat.LoadTest;

/// <param name="Latencies">Milliseconds from sending a message to each delivery, in ascending order.</param>
public sealed record LoadResult(int Sent, int Expected, IReadOnlyList<double> Latencies, int Refused)
{
    public int Received => Latencies.Count;
}

/// <summary>
/// Connects many real clients, makes each one send timestamped messages and measures how long the others
/// take to receive them. Sender and receivers are in this process, so they share one clock.
/// </summary>
public static class LoadRun
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public static async Task<LoadResult> RunAsync(string host, int port, int clients, int seconds, double rate)
    {
        // Tells this run's messages apart from the history of earlier runs.
        string run = Guid.NewGuid().ToString("N")[..8];
        var latencies = new ConcurrentQueue<double>();
        int sent = 0;
        int refused = 0;
        var connected = new List<ChatClient>();
        var receiving = new List<Task>();
        try
        {
            for (int i = 0; i < clients; i++)
            {
                ChatClient client = await ChatClient.ConnectAsync(host, port).WaitAsync(Timeout);
                connected.Add(client);
                await JoinAsync(client, $"load{run}-{i}");

                // Start reading at once: the join notices of the next clients are already arriving.
                receiving.Add(client.ReceiveAllAsync(line =>
                {
                    int mark = line.IndexOf($": {run} ", StringComparison.Ordinal);
                    if (mark >= 0 && !line.StartsWith('['))
                    {
                        long sentAt = long.Parse(line[(mark + run.Length + 3)..], CultureInfo.InvariantCulture);
                        latencies.Enqueue(Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds);
                    }
                    else if (line == ChatProtocol.RateLimitNotice)
                    {
                        Interlocked.Increment(ref refused);
                    }
                }));
            }

            var clock = Stopwatch.StartNew();
            await Task.WhenAll(connected.Select(async (client, i) =>
            {
                // The senders are spread over the interval instead of all writing at the same instant.
                for (double at = i / (rate * clients); at < seconds; at += 1 / rate)
                {
                    TimeSpan wait = TimeSpan.FromSeconds(at) - clock.Elapsed;
                    if (wait > TimeSpan.Zero)
                    {
                        await Task.Delay(wait);
                    }

                    await client.SendAsync($"{run} {Stopwatch.GetTimestamp()}").WaitAsync(Timeout);
                    Interlocked.Increment(ref sent);
                }
            }));

            // Wait for the last deliveries: until all arrived, or nothing new for a while.
            int expected = sent * (clients - 1);
            var quiet = Stopwatch.StartNew();
            for (int last = -1; latencies.Count < expected && quiet.Elapsed < TimeSpan.FromSeconds(3);)
            {
                if (latencies.Count != last)
                {
                    last = latencies.Count;
                    quiet.Restart();
                }

                await Task.Delay(50);
            }

            return new LoadResult(sent, expected, [.. latencies.Order()], refused);
        }
        finally
        {
            foreach (ChatClient client in connected)
            {
                await client.DisposeAsync();
            }

            await Task.WhenAll(receiving).WaitAsync(Timeout);
        }
    }

    private static async Task JoinAsync(ChatClient client, string nickname)
    {
        await ReadLineAsync(client); // The prompt, or why the server does not want us.
        await client.SendAsync(nickname);
        string line = await ReadLineAsync(client);
        if (!line.StartsWith("Hi ", StringComparison.Ordinal))
        {
            throw new IOException($"Could not join: {line}");
        }
    }

    private static async Task<string> ReadLineAsync(ChatClient client) =>
        await client.ReceiveAsync().AsTask().WaitAsync(Timeout) ?? throw new IOException("The server closed the connection.");
}
