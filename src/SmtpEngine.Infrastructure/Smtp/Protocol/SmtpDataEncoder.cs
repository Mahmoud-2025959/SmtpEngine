namespace SmtpEngine.Infrastructure.Smtp.Protocol;

/// <summary>
/// Prepares message content for the DATA phase (RFC 5321 §4.5.2 "transparency"):
/// <list type="bullet">
/// <item>Line endings are normalized to CRLF (a bare LF or CR becomes CRLF).</item>
/// <item>Any line that starts with "." gets an extra "." (dot-stuffing) so it cannot be mistaken for the end marker.</item>
/// <item>The content is guaranteed to end with CRLF, so the caller can append ".\r\n" to terminate DATA.</item>
/// </list>
/// The receiving server removes the extra dot.
/// </summary>
public static class SmtpDataEncoder
{
    private const int ExpectedGrowthDivisor = 64;

    public static byte[] Encode(ReadOnlySpan<byte> content)
    {
        var output = new List<byte>(content.Length + (content.Length / ExpectedGrowthDivisor) + SmtpWire.LineTerminator.Length);
        var atLineStart = true;

        for (var i = 0; i < content.Length; i++)
        {
            var b = content[i];
            if (b == SmtpWire.CarriageReturn)
            {
                AppendLineBreak(output);
                atLineStart = true;
                if (i + 1 < content.Length && content[i + 1] == SmtpWire.LineFeed)
                {
                    i++;
                }

                continue;
            }

            if (b == SmtpWire.LineFeed)
            {
                AppendLineBreak(output);
                atLineStart = true;
                continue;
            }

            if (atLineStart && b == SmtpWire.Dot)
            {
                output.Add(SmtpWire.Dot);
            }

            output.Add(b);
            atLineStart = false;
        }

        if (!atLineStart || output.Count == 0)
        {
            AppendLineBreak(output);
        }

        return output.ToArray();
    }

    private static void AppendLineBreak(List<byte> output)
    {
        output.Add(SmtpWire.CarriageReturn);
        output.Add(SmtpWire.LineFeed);
    }
}
