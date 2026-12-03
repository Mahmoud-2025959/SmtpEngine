namespace SmtpEngine.Infrastructure.Mime;

/// <summary>Header names, media types and limits used by the MIME builder (RFC 5322, RFC 2045–2049).</summary>
public static class MimeHeader
{
    public const string Date = "Date";
    public const string From = "From";
    public const string ReplyTo = "Reply-To";
    public const string To = "To";
    public const string Cc = "Cc";
    public const string Subject = "Subject";
    public const string MessageId = "Message-ID";
    public const string MimeVersion = "MIME-Version";
    public const string ContentType = "Content-Type";
    public const string ContentTransferEncoding = "Content-Transfer-Encoding";
    public const string ContentDisposition = "Content-Disposition";
    public const string ContentId = "Content-ID";
}

public static class MimeValue
{
    public const string MimeVersion = "1.0";
    public const string Base64 = "base64";
    public const string Utf8Charset = "utf-8";
    public const string TextPlain = "text/plain";
    public const string TextHtml = "text/html";
    public const string MultipartMixed = "multipart/mixed";
    public const string MultipartRelated = "multipart/related";
    public const string MultipartAlternative = "multipart/alternative";
    public const string Attachment = "attachment";
    public const string Inline = "inline";
    public const string RfcDateFormat = "ddd, dd MMM yyyy HH:mm:ss '+0000'";
}

public static class MimeLimits
{
    /// <summary>RFC 5322 §2.1.1: lines SHOULD be at most 78 characters (excluding CRLF).</summary>
    public const int RecommendedLineLength = 78;

    /// <summary>RFC 2045 §6.8: base64 output lines are at most 76 characters.</summary>
    public const int Base64LineLength = 76;

    /// <summary>RFC 2047 §2: an encoded-word is at most 75 characters.</summary>
    public const int MaxEncodedWordLength = 75;

    /// <summary>Bytes per "=?UTF-8?B?...?=" word: 45 bytes → 60 base64 chars + 12 chars of framing = 72 ≤ 75.</summary>
    public const int EncodedWordMaxBytes = 45;

    /// <summary>RFC 2231 continuation chunk size (percent-encoded characters per parameter section).</summary>
    public const int Rfc2231ChunkLength = 60;

    public const int BoundaryRandomBytes = 16;
}
