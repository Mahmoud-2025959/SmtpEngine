using System.Globalization;
using System.Text;
using SmtpEngine.Domain.Common;
using SmtpEngine.Domain.Exceptions;

namespace SmtpEngine.Infrastructure.Mime;

/// <summary>
/// Produces 7-bit-safe, folded header field values:
/// <list type="bullet">
/// <item>Pure ASCII unstructured text is folded at white space (RFC 5322 §2.2.3).</item>
/// <item>Non-ASCII text (e.g. an Arabic subject) becomes RFC 2047 "B" encoded-words in UTF-8, split on character
/// boundaries so no multi-byte sequence is cut, one word per folded line.</item>
/// <item>Display names are quoted or encoded; parameter values (file names) use RFC 2231 with a legacy fallback.</item>
/// </list>
/// Every input is rejected if it contains CR/LF, so header injection is impossible even if validation upstream was skipped.
/// </summary>
public static class MimeHeaderEncoder
{
    private const string EncodedWordPrefix = "=?UTF-8?B?";
    private const string EncodedWordSuffix = "?=";
    private const string FoldSequence = "\r\n ";
    private const string HeaderSeparator = ": ";
    private const char Space = ' ';
    private const char Quote = '"';
    private const char Backslash = '\\';
    private const char FirstPrintable = '!';
    private const char LastPrintable = '~';
    private const string Rfc2231Charset = "UTF-8''";
    private const string AtomSpecials = "()<>[]:;@\\,.\"";
    private const string Rfc2231AttributeChars = "!#$&+-.^_`|~";
    private const int MaxFoldableWordLength = 70;

    public static string Field(string name, string value) => name + HeaderSeparator + value;

    /// <summary>Encodes and folds an unstructured value (Subject, custom headers).</summary>
    public static string EncodeUnstructured(string headerName, string value)
    {
        EnsureNoLineBreaks(value, headerName);
        if (IsPrintableAscii(value) && value.Split(Space).All(w => w.Length <= MaxFoldableWordLength))
        {
            return FoldAscii(headerName.Length + HeaderSeparator.Length, value);
        }

        return string.Join(FoldSequence, ToEncodedWords(value, headerName.Length + HeaderSeparator.Length));
    }

    /// <summary>Formats a mailbox: <c>"Display Name" &lt;user@example.com&gt;</c>, encoding the name when needed.</summary>
    public static string EncodeMailbox(string address, string? displayName)
    {
        EnsureNoLineBreaks(address, "address");
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return $"<{address}>";
        }

        EnsureNoLineBreaks(displayName, "display name");
        return $"{EncodePhrase(displayName.Trim())} <{address}>";
    }

    /// <summary>Joins mailboxes, one per folded line, so long recipient lists stay within the line length limit.</summary>
    public static string EncodeMailboxList(IEnumerable<(string Address, string? DisplayName)> mailboxes) =>
        string.Join("," + FoldSequence, mailboxes.Select(m => EncodeMailbox(m.Address, m.DisplayName)));

    /// <summary>
    /// A parameter such as filename / name. Short ASCII values stay a quoted-string; anything else gets
    /// RFC 2231 extended notation (UTF-8, percent-encoded, split into continuations when long).
    /// </summary>
    public static string EncodeParameter(string parameterName, string value)
    {
        EnsureNoLineBreaks(value, parameterName);
        if (IsPrintableAscii(value) && value.Length <= MimeLimits.Rfc2231ChunkLength)
        {
            return $"{parameterName}={QuoteString(value)}";
        }

        var encoded = PercentEncode(value);
        if (encoded.Length + Rfc2231Charset.Length <= MimeLimits.Rfc2231ChunkLength)
        {
            return $"{parameterName}*={Rfc2231Charset}{encoded}";
        }

        var sections = new List<string>();
        var chunks = SplitPercentEncoded(encoded, MimeLimits.Rfc2231ChunkLength);
        for (var i = 0; i < chunks.Count; i++)
        {
            var prefix = i == 0 ? Rfc2231Charset : string.Empty;
            sections.Add($"{parameterName}*{i.ToString(CultureInfo.InvariantCulture)}*={prefix}{chunks[i]}");
        }

        return string.Join(";" + FoldSequence, sections);
    }

    /// <summary>Legacy "name" parameter for old clients: an RFC 2047 encoded-word inside quotes when non-ASCII.</summary>
    public static string EncodeLegacyParameter(string parameterName, string value)
    {
        EnsureNoLineBreaks(value, parameterName);
        return IsPrintableAscii(value)
            ? $"{parameterName}={QuoteString(value)}"
            : $"{parameterName}=\"{string.Join(Space, ToEncodedWords(value))}\"";
    }

    public static bool IsPrintableAscii(string value) =>
        value.All(c => c == Space || (c >= FirstPrintable && c <= LastPrintable));

    /// <param name="firstLineOffset">Characters already used on the first line ("Subject: "), so the first word still fits in 78.</param>
    internal static IReadOnlyList<string> ToEncodedWords(string value, int firstLineOffset = 0)
    {
        var words = new List<string>();
        var buffer = new List<byte>(MimeLimits.EncodedWordMaxBytes);
        var limit = FirstWordMaxBytes(firstLineOffset);
        Span<byte> runeBytes = stackalloc byte[4];
        foreach (var rune in value.EnumerateRunes())
        {
            var length = rune.EncodeToUtf8(runeBytes);
            if (buffer.Count + length > limit && buffer.Count > 0)
            {
                words.Add(EncodedWord(buffer));
                buffer.Clear();
                limit = MimeLimits.EncodedWordMaxBytes;
            }

            for (var i = 0; i < length; i++)
            {
                buffer.Add(runeBytes[i]);
            }
        }

        if (buffer.Count > 0 || words.Count == 0)
        {
            words.Add(EncodedWord(buffer));
        }

        return words;
    }

    /// <summary>Base64 turns every 3 bytes into 4 characters; the framing "=?UTF-8?B?" + "?=" takes 12.</summary>
    private static int FirstWordMaxBytes(int firstLineOffset)
    {
        const int Base64GroupChars = 4;
        const int Base64GroupBytes = 3;
        var available = MimeLimits.RecommendedLineLength - firstLineOffset - EncodedWordPrefix.Length - EncodedWordSuffix.Length;
        var bytes = available / Base64GroupChars * Base64GroupBytes;
        return Math.Clamp(bytes, Base64GroupBytes, MimeLimits.EncodedWordMaxBytes);
    }

    private static string EncodedWord(List<byte> bytes) => EncodedWordPrefix + Convert.ToBase64String(bytes.ToArray()) + EncodedWordSuffix;

    private static string EncodePhrase(string displayName)
    {
        if (!IsPrintableAscii(displayName))
        {
            return string.Join(FoldSequence, ToEncodedWords(displayName));
        }

        var isAtomText = displayName.All(c => c == Space || !AtomSpecials.Contains(c, StringComparison.Ordinal));
        return isAtomText ? displayName : QuoteString(displayName);
    }

    private static string QuoteString(string value)
    {
        var builder = new StringBuilder(value.Length + 2).Append(Quote);
        foreach (var c in value)
        {
            if (c is Quote or Backslash)
            {
                builder.Append(Backslash);
            }

            builder.Append(c);
        }

        return builder.Append(Quote).ToString();
    }

    private static string FoldAscii(int offset, string value)
    {
        var builder = new StringBuilder(value.Length + 8);
        var lineLength = offset;
        var first = true;
        foreach (var word in value.Split(Space))
        {
            if (first)
            {
                builder.Append(word);
                lineLength += word.Length;
                first = false;
                continue;
            }

            if (lineLength + 1 + word.Length > MimeLimits.RecommendedLineLength)
            {
                builder.Append(FoldSequence).Append(word);
                lineLength = 1 + word.Length;
            }
            else
            {
                builder.Append(Space).Append(word);
                lineLength += 1 + word.Length;
            }
        }

        return builder.ToString();
    }

    private static string PercentEncode(string value)
    {
        var builder = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || Rfc2231AttributeChars.Contains(c, StringComparison.Ordinal))
            {
                builder.Append(c);
            }
            else
            {
                builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }

    /// <summary>Splits without cutting a "%XX" escape in half.</summary>
    private static List<string> SplitPercentEncoded(string encoded, int chunkLength)
    {
        const int EscapeLength = 3;
        var chunks = new List<string>();
        var start = 0;
        while (start < encoded.Length)
        {
            var end = Math.Min(start + chunkLength, encoded.Length);
            var lastPercent = encoded.LastIndexOf('%', end - 1, Math.Min(EscapeLength - 1, end - start));
            if (lastPercent >= 0 && lastPercent + EscapeLength > end)
            {
                end = lastPercent;
            }

            chunks.Add(encoded[start..end]);
            start = end;
        }

        return chunks;
    }

    private static void EnsureNoLineBreaks(string value, string field)
    {
        if (Guard.ContainsLineBreakOrNull(value))
        {
            throw new DomainException($"Header value for '{field}' contains CR/LF/NUL (header injection attempt).");
        }
    }
}
