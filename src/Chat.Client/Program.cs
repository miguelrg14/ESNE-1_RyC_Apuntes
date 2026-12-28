using System.Globalization;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Chat.Core;

namespace Chat.Client;

public static class Program
{
    private const string Usage = "Usage: Chat.Client [host] [port] [--tls] [--trust <file.cer>]";

    /// <summary>Defaults: localhost, 12000, no TLS. --trust accepts exactly that certificate (and implies --tls).</summary>
    public static async Task<int> Main(string[] args)
    {
        var positional = new List<string>();
        bool tls = false;
        string? trustFile = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--tls")
            {
                tls = true;
            }
            else if (args[i] == "--trust" && i + 1 < args.Length)
            {
                trustFile = args[++i];
            }
            else if (!args[i].StartsWith('-') && positional.Count < 2)
            {
                positional.Add(args[i]);
            }
            else
            {
                Console.Error.WriteLine(Usage);
                return 1;
            }
        }

        string host = positional.Count > 0 ? positional[0] : "localhost";
        int port = ChatProtocol.DefaultPort;
        if (positional.Count > 1 && (!int.TryParse(positional[1], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535))
        {
            Console.Error.WriteLine(Usage);
            return 1;
        }

        X509Certificate2? trusted = null;
        try
        {
            if (trustFile is not null)
            {
                trusted = X509CertificateLoader.LoadCertificateFromFile(trustFile);
            }
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Cannot load the certificate {trustFile}: {ex.Message}");
            return 1;
        }

        ChatClient client;
        try
        {
            Console.WriteLine($"Connecting to {host}:{port}...");
            client = await ChatClient.ConnectAsync(host, port, tls, trusted);
        }
        catch (SocketException ex)
        {
            Console.Error.WriteLine($"Could not connect: {ex.Message}. Is Chat.Server running?");
            return 1;
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException or OperationCanceledException)
        {
            Console.Error.WriteLine($"Could not set up TLS: {ex.Message}");
            return 1;
        }

        await using (client)
        {
            // Messages from other people can arrive at any moment, so they are received in the background
            // while the main flow waits for what the user types.
            Task receiving = client.ReceiveAllAsync(Console.WriteLine);

            while (!receiving.IsCompleted && Console.ReadLine() is string line)
            {
                try
                {
                    await client.SendAsync(line);
                }
                catch (IOException)
                {
                    break; // The server closed the connection (full, shutting down...).
                }

                if (line.Trim().Equals(ChatProtocol.QuitCommand, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
            }

            // Wait (briefly) for the server's goodbye, then close.
            await Task.WhenAny(receiving, Task.Delay(TimeSpan.FromSeconds(2)));
        }

        Console.WriteLine("Disconnected.");
        return 0;
    }
}
