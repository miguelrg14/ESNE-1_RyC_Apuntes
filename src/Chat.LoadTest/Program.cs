using System.Globalization;
using System.Net.Sockets;
using Chat.Core;

namespace Chat.LoadTest;

public static class Program
{
    private const string Usage =
        "Usage: Chat.LoadTest [--host 127.0.0.1] [--port 12000] [--clients 100] [--seconds 10] [--rate 1]\n" +
        "  --rate  messages per second and client (the server refuses a sustained rate above its limit, 2 by default)";

    /// <summary>Exit code 0 when every expected delivery arrived, 1 otherwise.</summary>
    public static async Task<int> Main(string[] args)
    {
        string host = "127.0.0.1"; // Not "localhost": Windows tries ::1 first and loses seconds per client.
        int port = ChatProtocol.DefaultPort;
        int clients = 100;
        int seconds = 10;
        double rate = 1;
        for (int i = 0; i < args.Length; i += 2)
        {
            string value = i + 1 < args.Length ? args[i + 1] : "";
            bool valid = args[i] switch
            {
                "--host" => (host = value).Length > 0,
                "--port" => int.TryParse(value, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535,
                "--clients" => int.TryParse(value, CultureInfo.InvariantCulture, out clients) && clients >= 2,
                "--seconds" => int.TryParse(value, CultureInfo.InvariantCulture, out seconds) && seconds >= 1,
                "--rate" => double.TryParse(value, CultureInfo.InvariantCulture, out rate) && rate > 0 && double.IsFinite(rate),
                _ => false,
            };
            if (!valid)
            {
                Console.Error.WriteLine(Usage);
                return 1;
            }
        }

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture, $"{clients} clients, {rate} messages per second each, {seconds} s, {host}:{port}"));
        LoadResult result;
        try
        {
            result = await LoadRun.RunAsync(host, port, clients, seconds, rate);
        }
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException)
        {
            Console.Error.WriteLine($"Load test failed: {ex.Message}");
            return 1;
        }

        Console.WriteLine($"Messages sent:       {result.Sent}");
        Console.WriteLine($"Deliveries received: {result.Received} of {result.Expected} expected");
        if (result.Refused > 0)
        {
            Console.WriteLine($"Refused by the rate limit: {result.Refused}");
        }

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Latency: p50 {Percentiles.Of(result.Latencies, 50):F1} ms, p95 {Percentiles.Of(result.Latencies, 95):F1} ms, p99 {Percentiles.Of(result.Latencies, 99):F1} ms"));
        return result.Received < result.Expected ? 1 : 0;
    }
}
