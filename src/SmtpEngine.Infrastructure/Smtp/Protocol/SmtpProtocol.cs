namespace SmtpEngine.Infrastructure.Smtp.Protocol;

/// <summary>SMTP command verbs and fixed protocol tokens (RFC 5321, RFC 3207, RFC 4954).</summary>
public static class SmtpCommand
{
    public const string Ehlo = "EHLO";
    public const string Helo = "HELO";
    public const string StartTls = "STARTTLS";
    public const string Auth = "AUTH";
    public const string MailFrom = "MAIL FROM:";
    public const string RcptTo = "RCPT TO:";
    public const string Data = "DATA";
    public const string Reset = "RSET";
    public const string Noop = "NOOP";
    public const string Quit = "QUIT";
    public const string AuthCancel = "*";
}

/// <summary>EHLO capability keywords (RFC 5321 §4.1.1.1 and extensions).</summary>
public static class SmtpCapability
{
    public const string StartTls = "STARTTLS";
    public const string Auth = "AUTH";
    public const string Size = "SIZE";
    public const string Pipelining = "PIPELINING";
    public const string EightBitMime = "8BITMIME";
    public const string SmtpUtf8 = "SMTPUTF8";
    public const string EnhancedStatusCodes = "ENHANCEDSTATUSCODES";
}

/// <summary>SASL mechanism names as advertised in "250-AUTH ...".</summary>
public static class SaslMechanism
{
    public const string Plain = "PLAIN";
    public const string Login = "LOGIN";
}

/// <summary>MAIL FROM parameters.</summary>
public static class SmtpParameter
{
    public const string Size = "SIZE=";
    public const string SmtpUtf8 = "SMTPUTF8";
}

/// <summary>Wire-level byte sequences.</summary>
public static class SmtpWire
{
    public const string LineTerminator = "\r\n";
    public const byte CarriageReturn = (byte)'\r';
    public const byte LineFeed = (byte)'\n';
    public const byte Dot = (byte)'.';
    public const char ReplyContinuation = '-';
    public const char ReplyLastLine = ' ';
    public const int ReplyCodeLength = 3;

    /// <summary>Terminates the DATA section: the content always ends with CRLF, then ".", CRLF.</summary>
    public static ReadOnlyMemory<byte> EndOfData { get; } = ".\r\n"u8.ToArray();
}

/// <summary>Strings written to the transcript instead of sensitive data.</summary>
public static class TranscriptText
{
    public const string ClientPrefix = "C: ";
    public const string ServerPrefix = "S: ";
    public const string InfoPrefix = "*  ";
    public const string Redacted = "<redacted>";
    public const string Truncated = "... <transcript truncated>";
}
