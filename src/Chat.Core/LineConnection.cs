using System.Buffers;

namespace Chat.Core;

/// <summary>The other side sent more bytes without a newline than a line is allowed to have.</summary>
public sealed class LineTooLongException() : IOException("The line is too long.");

/// <summary>
/// Reads and writes whole lines of text over a network stream. Writes are serialized with a semaphore:
/// several tasks may write to the same connection at the same time, and their bytes must not get mixed up.
/// </summary>
/// <param name="maxLineBytes">
/// Longest line accepted. The limit is checked while reading, so a sender that never ends its line
/// cannot make this side buffer more and more memory.
/// </param>
public sealed class LineConnection(Stream stream, int maxLineBytes = int.MaxValue) : IAsyncDisposable
{
    private readonly byte[] _received = new byte[4096];
    private readonly ArrayBufferWriter<byte> _line = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private int _start;
    private int _end;

    /// <summary>Returns the next line, or null when the other side closed the connection.</summary>
    public async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            int newline = _received.AsSpan(_start, _end - _start).IndexOf((byte)'\n');
            int take = newline < 0 ? _end - _start : newline;
            if (take > maxLineBytes - _line.WrittenCount)
            {
                throw new LineTooLongException();
            }

            _line.Write(_received.AsSpan(_start, take));
            if (newline >= 0)
            {
                _start += newline + 1;
                return TakeLine();
            }

            _start = _end = 0;
            _end = await stream.ReadAsync(_received, cancellationToken).ConfigureAwait(false);
            if (_end == 0)
            {
                return _line.WrittenCount > 0 ? TakeLine() : null;
            }
        }
    }

    // Decoded only when the line is complete, so a character split between two packets arrives whole.
    private string TakeLine()
    {
        string line = ChatProtocol.Encoding.GetString(_line.WrittenSpan).TrimEnd('\r');
        _line.ResetWrittenCount();
        return line;
    }

    public async Task WriteLineAsync(string line, CancellationToken cancellationToken = default)
    {
        byte[] bytes = ChatProtocol.Encoding.GetBytes(line + "\n");
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        _writeGate.Dispose();
        return ValueTask.CompletedTask;
    }
}
