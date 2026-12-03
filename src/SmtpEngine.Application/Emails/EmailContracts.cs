using SmtpEngine.Domain.Enums;

namespace SmtpEngine.Application.Emails;

public sealed record AddressDto(string Address, string? Name = null);

public sealed record AttachmentDto(string FileName, string ContentType, byte[] Content, bool IsInline = false, string? ContentId = null);

/// <summary>A request to send an email. Content is validated before anything is persisted.</summary>
public sealed record SendEmailRequest
{
    /// <summary>Optional: falls back to the configured default SMTP configuration.</summary>
    public Guid? SmtpConfigurationId { get; init; }

    /// <summary>Optional: defaults to the configuration's sender address.</summary>
    public AddressDto? From { get; init; }

    public AddressDto? ReplyTo { get; init; }
    public IReadOnlyList<AddressDto> To { get; init; } = [];
    public IReadOnlyList<AddressDto> Cc { get; init; } = [];
    public IReadOnlyList<AddressDto> Bcc { get; init; } = [];
    public string Subject { get; init; } = string.Empty;
    public string? TextBody { get; init; }
    public string? HtmlBody { get; init; }
    public IReadOnlyList<AttachmentDto> Attachments { get; init; } = [];
    public IReadOnlyDictionary<string, string>? Headers { get; init; }

    /// <summary>Client-chosen key; re-submitting with the same key returns the original message instead of a duplicate.</summary>
    public string? IdempotencyKey { get; init; }
}

public sealed record SubmissionResult(Guid MessageId, EmailStatus Status, bool IsDuplicate);

public sealed record BulkItemResult(int Index, bool Succeeded, Guid? MessageId, bool IsDuplicate, IReadOnlyList<string> Errors);

public sealed record BulkSubmissionResult(int Submitted, int Failed, IReadOnlyList<BulkItemResult> Items);

public sealed record RecipientStatusDto(string Address, RecipientKind Kind, RecipientDeliveryStatus Status, int? LastSmtpCode, string? LastSmtpResponse);

public sealed record AttemptSummaryDto(int AttemptNumber, DateTime StartedAtUtc, DateTime? CompletedAtUtc, long? DurationMilliseconds, DeliveryOutcome? Outcome, SmtpErrorCategory ErrorCategory, int? SmtpCode, string? SmtpResponse, bool CommitPointReached);

public sealed record DeliveryStatusDto
{
    public required Guid MessageId { get; init; }
    public required EmailStatus Status { get; init; }
    public required string StatusDescription { get; init; }
    public required bool IsFinal { get; init; }
    public required int AttemptCount { get; init; }
    public int? LastSmtpCode { get; init; }
    public SmtpErrorCategory LastErrorCategory { get; init; }
    public string? LastError { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? AcceptedAtUtc { get; init; }
    public DateTime? NextAttemptAtUtc { get; init; }
    public IReadOnlyList<RecipientStatusDto> Recipients { get; init; } = [];
    public IReadOnlyList<AttemptSummaryDto> Attempts { get; init; } = [];
}

public sealed record ConfigurationValidationResult(
    Guid ConfigurationId,
    bool Succeeded,
    string StageReached,
    SmtpErrorCategory ErrorCategory,
    int? SmtpCode,
    string? Message,
    bool TlsEstablished,
    string? TlsProtocol,
    IReadOnlyList<string> Capabilities,
    long DurationMilliseconds,
    string Transcript);
