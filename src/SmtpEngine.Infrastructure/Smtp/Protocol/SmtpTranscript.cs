using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace SmtpEngine.Infrastructure.Smtp.Protocol;

/// <summary>
/// Records the client/server conversation for diagnostics and the demo.
/// Sensitive client lines (AUTH payloads) are written as &lt;redacted&gt; by the caller – this class never sees them –
/// and message content is summarized (size only), never copied.
/// </summary>
public sealed class SmtpTranscript
{
    private const string TimestampFormat = "0000.000";
    private const double MillisecondsPerSecond = 1000.0;

    private readonly StringBuilder _builder = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly int _maxLength;
    private readonly object _sync = new();
    private bool _truncated;

    public SmtpTranscript(int maxLength)
    {
        _maxLength = maxLength;
    }

    public void Client(string line) => Append(TranscriptText.ClientPrefix, line);

    public void Server(string line) => Append(TranscriptText.ServerPrefix, line);

    public void Info(string line) => Append(TranscriptText.InfoPrefix, line);

    public override string ToString()
    {
        lock (_sync)
        {
            return _builder.ToString();
        }
    }

    private void Append(string prefix, string line)
    {
        lock (_sync)
        {
            if (_truncated)
            {
                return;
            }

            var seconds = (_clock.Elapsed.TotalMilliseconds / MillisecondsPerSecond).ToString(TimestampFormat, CultureInfo.InvariantCulture);
            var entry = $"[{seconds}s] {prefix}{line}";
            if (_builder.Length + entry.Length > _maxLength)
            {
                _builder.AppendLine(TranscriptText.Truncated);
                _truncated = true;
                return;
            }

            _builder.AppendLine(entry);
        }
    }
}
