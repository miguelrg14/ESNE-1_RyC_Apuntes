using System.Net;
using System.Net.Sockets;
using System.Text;
using NetworkingBasics.Echo;

namespace NetworkingBasics.Framing;

/// <summary>TCP delivers a stream of bytes: it does not remember where each Send started or ended.</summary>
public static class FramingDemo
{
    public static void Run() => Run(Console.WriteLine);

    public static void Run(Action<string> output)
    {
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(1);
        using var sender = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        sender.Connect(listener.LocalEndPoint!);
        using Socket receiver = listener.Accept();
        receiver.ReceiveTimeout = 5000;

        output("Two messages are sent with two calls to Send. The receiver treats one Receive as one message:");
        SocketLineReader.SendLine(sender, "attack");
        SocketLineReader.SendLine(sender, "retreat");
        output($"  one Receive got: {Show(ReceiveOnce(receiver, "attack\nretreat\n".Length))}");

        output("Half a message is sent, and the rest later:");
        sender.Send("meet at "u8.ToArray());
        output($"  one Receive got: {Show(ReceiveOnce(receiver, "meet at ".Length))}");
        sender.Send("noon\n"u8.ToArray());
        output($"  one Receive got: {Show(ReceiveOnce(receiver, "noon\n".Length))}");

        output("The same bytes read with SocketLineReader, which cuts at each newline:");
        SocketLineReader.SendLine(sender, "attack");
        SocketLineReader.SendLine(sender, "retreat");
        sender.Send("meet at "u8.ToArray());
        sender.Send("noon\n"u8.ToArray());
        var reader = new SocketLineReader(receiver);
        for (int i = 0; i < 3; i++)
        {
            output($"  message: {Show(reader.ReadLine()!)}");
        }
    }

    // Waits for the bytes to be there first, so the demo shows the same thing every time.
    private static string ReceiveOnce(Socket receiver, int expected)
    {
        SpinWait.SpinUntil(() => receiver.Available >= expected, TimeSpan.FromSeconds(5));
        var buffer = new byte[512];
        return Encoding.UTF8.GetString(buffer, 0, receiver.Receive(buffer));
    }

    private static string Show(string text) => $"\"{text.Replace("\n", "\\n")}\"";
}
