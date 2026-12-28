using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NetworkingBasics.Datagrams;

/// <summary>UDP keeps the edges of each datagram, but does not promise that any of them arrives.</summary>
public static class UdpDemo
{
    private const int Datagrams = 5;
    private const int Dropped = 3;

    public static void Run() => Run(Console.WriteLine);

    public static void Run(Action<string> output)
    {
        using var receiver = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        receiver.ReceiveTimeout = 500;
        using var sender = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

        output($"Sending {Datagrams} datagrams. Loopback rarely loses any, so this demo does not send number {Dropped}, on purpose,");
        output("to imitate a packet lost by the network.");
        for (int i = 1; i <= Datagrams; i++)
        {
            if (i != Dropped)
            {
                sender.SendTo(Encoding.UTF8.GetBytes($"datagram {i}"), receiver.LocalEndPoint!);
            }
        }

        var buffer = new byte[512]; // Room for all of them, yet each Receive returns exactly one.
        int received = 0;
        try
        {
            while (true)
            {
                int length = receiver.Receive(buffer);
                received++;
                output($"  one Receive got: \"{Encoding.UTF8.GetString(buffer, 0, length)}\"");
            }
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
        {
            output($"Nothing else arrives: {received} of {Datagrams}. UDP does not notice or resend; the program would have to.");
        }
    }
}
