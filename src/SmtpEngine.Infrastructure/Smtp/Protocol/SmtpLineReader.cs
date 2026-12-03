using System.Buffers;
using System.Text;
using SmtpEngine.Application.Smtp;

namespace SmtpEngine.Infrastructure.Smtp.Protocol;

/// <summary>
/// Buffered CRLF line reader over the current transport stream.
/// When the stream is swapped for TLS (STARTTLS) the buffer must be empty: any plaintext bytes received after
/// the 220 reply would otherwise be treated as if they came over TLS (STARTTLS response injection, CVE-2011-0411 class).
/// </summary>
public sealed class SmtpLineReader : ISmtpLineSource
{
    private const int BufferSize = 8192;

    private readonly byte[] _buffer = new byte[BufferSize];
    private readonly int _maxLineLength;
    private Stream _stream;
    private int _start;
    private int _end;

    public SmtpLineReader(Stream stream, int maxLineLength)
    {
        _stream = stream;
        _maxLineLength = maxLineLength;
    }

    public bool HasBufferedData => _end > _start;

    public void SwitchStream(Stream stream)
    {
        if (HasBufferedData)
        {
            throw new SmtpSessionException(SmtpFailureKind.ProtocolViolation, "The server sent data after the STARTTLS reply and before the TLS handshake; possible injection attack.");
        }

        _stream = stream;
        _start = 0;
        _end = 0;
    }

    public async Task<string> ReadLineAsync(CancellationToken cancellationToken)
    {
        var pending = new ArrayBufferWriter<byte>();
        while (true)
        {
            if (TryTakeLine(pending, out var line))
            {
                return line;
            }

            if (pending.WrittenCount > _maxLineLength)
            {
                throw new SmtpSessionException(SmtpFailureKind.ProtocolViolation, $"Server reply line exceeds {_maxLineLength} bytes.");
            }

            var read = await _stream.ReadAsync(_buffer.AsMemory(), cancellationToken);
            if (read == 0)
            {
                throw new SmtpSessionException(SmtpFailureKind.ConnectionLost, "The server closed the connection.");
            }

            _start = 0;
            _end = read;
        }
    }

    /// <summary>Moves buffered bytes into <paramref name="pending"/>; returns true once a full line is available.</summary>
    private bool TryTakeLine(ArrayBufferWriter<byte> pending, out string line)
    {
        var available = _buffer.AsSpan(_start, _end - _start);
        var newline = available.IndexOf(SmtpWire.LineFeed);
        if (newline >= 0)
        {
            pending.Write(available[..newline]);
            _start += newline + 1;
            line = Decode(pending.WrittenSpan);
            return true;
        }

        pending.Write(available);
        _start = _end = 0;
        line = string.Empty;
        return false;
    }

    private static string Decode(ReadOnlySpan<byte> line)
    {
        if (!line.IsEmpty && line[^1] == SmtpWire.CarriageReturn)
        {
            line = line[..^1];
        }

        return Encoding.UTF8.GetString(line);
    }
}
