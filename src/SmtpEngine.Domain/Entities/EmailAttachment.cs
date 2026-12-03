using SmtpEngine.Domain.Common;

namespace SmtpEngine.Domain.Entities;

/// <summary>A file attached to a message. Inline attachments (images referenced by cid:) carry a Content-ID.</summary>
public sealed class EmailAttachment : Entity
{
    private EmailAttachment()
    {
    }

    internal EmailAttachment(
        Guid id,
        Guid emailMessageId,
        string fileName,
        string contentType,
        byte[] content,
        string sha256,
        bool isInline,
        string? contentId,
        DateTime nowUtc)
        : base(id, nowUtc)
    {
        EmailMessageId = emailMessageId;
        FileName = fileName;
        ContentType = contentType;
        Content = content;
        SizeBytes = content.LongLength;
        Sha256 = sha256;
        IsInline = isInline;
        ContentId = contentId;
    }

    public Guid EmailMessageId { get; private set; }
    public string FileName { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public byte[] Content { get; private set; } = [];
    public long SizeBytes { get; private set; }

    /// <summary>Integrity fingerprint, hex encoded. Useful for auditing and duplicate detection.</summary>
    public string Sha256 { get; private set; } = string.Empty;

    public bool IsInline { get; private set; }
    public string? ContentId { get; private set; }
}
