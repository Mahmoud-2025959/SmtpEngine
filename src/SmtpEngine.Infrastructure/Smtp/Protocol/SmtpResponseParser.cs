using System.Text.RegularExpressions;
using SmtpEngine.Application.Smtp;

namespace SmtpEngine.Infrastructure.Smtp.Protocol;

public interface ISmtpResponseParser
{
    /// <summary>Reads one complete (possibly multiline) reply.</summary>
    Task<SmtpReply> ReadReplyAsync(ISmtpLineSource source, CancellationToken cancellationToken);

    /// <summary>Parses an already collected set of reply lines.</summary>
    SmtpReply Parse(IReadOnlyList<string> rawLines);
}

/// <summary>Source of CRLF-terminated lines (the connection's buffered reader).</summary>
public interface ISmtpLineSource
{
    Task<string> ReadLineAsync(CancellationToken cancellationToken);
}

/// <summary>
/// RFC 5321 §4.2 reply parser.
/// <code>
/// 250-smtp.example.com greets you      ← "ddd-" = more lines follow
/// 250-SIZE 35882577
/// 250 STARTTLS                         ← "ddd " (or bare "ddd") = last line
/// </code>
/// Every line of one reply must carry the same code. Enhanced status codes (RFC 3463, "x.y.z") are extracted.
/// </summary>
public sealed partial class SmtpResponseParser : ISmtpResponseParser
{
    private const int MinCode = 200;
    private const int MaxCode = 599;
    private const int DefaultMaxLines = 200;
    private const int ReplyClassDivisor = 100;
    private const int MaxEchoedLineLength = 120;

    private readonly int _maxLines;

    public SmtpResponseParser()
        : this(DefaultMaxLines)
    {
    }

    public SmtpResponseParser(int maxLines)
    {
        _maxLines = maxLines;
    }

    public async Task<SmtpReply> ReadReplyAsync(ISmtpLineSource source, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        while (true)
        {
            var line = await source.ReadLineAsync(cancellationToken);
            lines.Add(line);
            if (lines.Count > _maxLines)
            {
                throw new SmtpSessionException(SmtpFailureKind.ProtocolViolation, $"Reply has more than {_maxLines} lines.");
            }

            if (IsLastLine(line))
            {
                return Parse(lines);
            }
        }
    }

    public SmtpReply Parse(IReadOnlyList<string> rawLines)
    {
        if (rawLines.Count == 0)
        {
            throw new SmtpSessionException(SmtpFailureKind.ProtocolViolation, "Empty SMTP reply.");
        }

        var code = ParseCode(rawLines[0]);
        var texts = new List<string>(rawLines.Count);
        for (var i = 0; i < rawLines.Count; i++)
        {
            var line = rawLines[i];
            if (ParseCode(line) != code)
            {
                throw new SmtpSessionException(SmtpFailureKind.ProtocolViolation, $"Inconsistent reply codes in multiline reply: '{rawLines[0]}' / '{line}'.");
            }

            var isLast = i == rawLines.Count - 1;
            if (isLast != IsLastLine(line))
            {
                throw new SmtpSessionException(SmtpFailureKind.ProtocolViolation, $"Malformed multiline reply at line '{line}'.");
            }

            texts.Add(line.Length > SmtpWire.ReplyCodeLength + 1 ? line[(SmtpWire.ReplyCodeLength + 1)..] : string.Empty);
        }

        return new SmtpReply(code, texts, ExtractEnhancedStatus(code, texts[0]));
    }

    private static bool IsLastLine(string line) =>
        line.Length == SmtpWire.ReplyCodeLength || (line.Length > SmtpWire.ReplyCodeLength && line[SmtpWire.ReplyCodeLength] != SmtpWire.ReplyContinuation);

    private static int ParseCode(string line)
    {
        if (line.Length < SmtpWire.ReplyCodeLength
            || !int.TryParse(line.AsSpan(0, SmtpWire.ReplyCodeLength), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var code)
            || code < MinCode || code > MaxCode)
        {
            throw new SmtpSessionException(SmtpFailureKind.ProtocolViolation, $"Invalid SMTP reply line: '{Sanitize(line)}'.");
        }

        if (line.Length > SmtpWire.ReplyCodeLength && line[SmtpWire.ReplyCodeLength] is not (SmtpWire.ReplyContinuation or SmtpWire.ReplyLastLine))
        {
            throw new SmtpSessionException(SmtpFailureKind.ProtocolViolation, $"Invalid separator after reply code: '{Sanitize(line)}'.");
        }

        return code;
    }

    /// <summary>The enhanced code's class digit must match the reply class (2.x.x for 2yz, 4.x.x for 4yz, 5.x.x for 5yz).</summary>
    private static string? ExtractEnhancedStatus(int code, string text)
    {
        var match = EnhancedStatusRegex().Match(text);
        if (!match.Success)
        {
            return null;
        }

        var replyClass = (code / ReplyClassDivisor).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return match.Groups[1].Value == replyClass ? match.Value : null;
    }

    private static string Sanitize(string line) => line.Length > MaxEchoedLineLength ? line[..MaxEchoedLineLength] : line;

    [GeneratedRegex(@"^([245])\.\d{1,3}\.\d{1,3}(?=\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex EnhancedStatusRegex();
}
