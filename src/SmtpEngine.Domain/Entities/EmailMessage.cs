using System.Security.Cryptography;
using SmtpEngine.Domain.Common;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Domain.Exceptions;
using SmtpEngine.Domain.ValueObjects;

namespace SmtpEngine.Domain.Entities;

/// <summary>
/// Aggregate root for an outgoing email: content, recipients, attachments, and the full attempt history.
/// All status changes go through methods that enforce the allowed state transitions.
/// </summary>
public sealed class EmailMessage : Entity
{
    private const char ContentTypeSeparator = '/';
    private static readonly char[] IllegalContentIdChars = ['<', '>', ' ', '\t', '"'];

    private readonly List<EmailRecipient> _recipients = [];
    private readonly List<EmailAttachment> _attachments = [];
    private readonly List<EmailDeliveryAttempt> _attempts = [];
    private readonly List<CustomHeader> _headers = [];

    private EmailMessage()
    {
    }

    private EmailMessage(Guid id, DateTime nowUtc)
        : base(id, nowUtc)
    {
    }

    public Guid SmtpConfigurationId { get; private set; }
    public string? IdempotencyKey { get; private set; }
    public string FromAddress { get; private set; } = string.Empty;
    public string? FromDisplayName { get; private set; }
    public string? ReplyToAddress { get; private set; }
    public string Subject { get; private set; } = string.Empty;
    public string? TextBody { get; private set; }
    public string? HtmlBody { get; private set; }
    public EmailStatus Status { get; private set; }

    /// <summary>The RFC 5322 Message-ID header value, fixed at creation so every retry sends the same identity.</summary>
    public string MessageIdHeader { get; private set; } = string.Empty;

    public int? LastSmtpCode { get; private set; }
    public SmtpErrorCategory LastErrorCategory { get; private set; }
    public string? LastError { get; private set; }
    public DateTime? AcceptedAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }

    public IReadOnlyList<EmailRecipient> Recipients => _recipients;
    public IReadOnlyList<EmailAttachment> Attachments => _attachments;
    public IReadOnlyList<EmailDeliveryAttempt> Attempts => _attempts;
    public IReadOnlyList<CustomHeader> Headers => _headers;

    public int AttemptCount => _attempts.Count;

    public long TotalAttachmentBytes => _attachments.Sum(a => a.SizeBytes);

    /// <summary>Recipients that still need an RCPT TO (not yet accepted, not permanently refused).</summary>
    public IEnumerable<EmailRecipient> PendingRecipients =>
        _recipients.Where(r => r.Status is RecipientDeliveryStatus.Pending or RecipientDeliveryStatus.Deferred);

    public bool IsFinal => Status is EmailStatus.Accepted or EmailStatus.PartiallyAccepted or EmailStatus.Rejected
        or EmailStatus.Failed or EmailStatus.DeadLettered or EmailStatus.Cancelled or EmailStatus.Unknown;

    public static EmailMessage Create(Guid id, EmailMessageDraft draft, string messageIdDomain, DateTime nowUtc)
    {
        Guard.NotEmpty(id, nameof(id));
        Guard.NotEmpty(draft.SmtpConfigurationId, nameof(draft.SmtpConfigurationId));
        Guard.NoLineBreaks(draft.Subject, nameof(draft.Subject));
        Guard.MaxLength(draft.Subject ?? string.Empty, DomainLimits.MaxSubjectLength, nameof(draft.Subject));
        Guard.NoLineBreaks(draft.FromDisplayName, nameof(draft.FromDisplayName));

        if (string.IsNullOrEmpty(draft.TextBody) && string.IsNullOrEmpty(draft.HtmlBody))
        {
            throw new DomainException("A message needs a plain-text body, an HTML body, or both.");
        }

        if (draft.Recipients.Count == 0)
        {
            throw new DomainException("A message needs at least one recipient.");
        }

        if (draft.IdempotencyKey is not null)
        {
            Guard.MaxLength(Guard.NoLineBreaks(draft.IdempotencyKey, nameof(draft.IdempotencyKey))!, DomainLimits.MaxIdempotencyKeyLength, nameof(draft.IdempotencyKey));
        }

        var message = new EmailMessage(id, nowUtc)
        {
            SmtpConfigurationId = draft.SmtpConfigurationId,
            IdempotencyKey = string.IsNullOrWhiteSpace(draft.IdempotencyKey) ? null : draft.IdempotencyKey.Trim(),
            FromAddress = draft.From.Value,
            FromDisplayName = Text.TruncateOrNull(draft.FromDisplayName, DomainLimits.MaxDisplayNameLength),
            ReplyToAddress = draft.ReplyTo?.Value,
            Subject = draft.Subject ?? string.Empty,
            TextBody = draft.TextBody,
            HtmlBody = draft.HtmlBody,
            Status = EmailStatus.Queued,
            MessageIdHeader = $"<{id:N}@{Guard.NotNullOrWhiteSpace(messageIdDomain, nameof(messageIdDomain))}>"
        };

        message.AddRecipients(draft.Recipients, nowUtc);
        message.AddAttachments(draft.Attachments, nowUtc);
        message._headers.AddRange(draft.Headers);
        return message;
    }

    public EmailDeliveryAttempt StartAttempt(Guid attemptId, string workerId, DateTime nowUtc)
    {
        EnsureStatus(nameof(StartAttempt), EmailStatus.Queued, EmailStatus.RetryScheduled, EmailStatus.Processing);
        if (_attempts.Any(a => a.IsInFlight))
        {
            throw new InvalidStateException("Another delivery attempt is still in flight for this message.");
        }

        var attempt = new EmailDeliveryAttempt(attemptId, Id, SmtpConfigurationId, _attempts.Count + 1, workerId, nowUtc);
        _attempts.Add(attempt);
        Status = EmailStatus.Processing;
        Touch(nowUtc);
        return attempt;
    }

    public void MarkAccepted(bool partially, int smtpCode, DateTime nowUtc)
    {
        EnsureStatus(nameof(MarkAccepted), EmailStatus.Processing);
        Status = partially ? EmailStatus.PartiallyAccepted : EmailStatus.Accepted;
        LastSmtpCode = smtpCode;
        LastErrorCategory = SmtpErrorCategory.None;
        LastError = null;
        AcceptedAtUtc = nowUtc;
        Finish(nowUtc);
    }

    public void MarkRejected(int? smtpCode, string reason, SmtpErrorCategory category, DateTime nowUtc)
    {
        EnsureStatus(nameof(MarkRejected), EmailStatus.Processing);
        SetFailure(EmailStatus.Rejected, smtpCode, category, reason, nowUtc);
        Finish(nowUtc);
    }

    public void MarkFailed(int? smtpCode, string reason, SmtpErrorCategory category, DateTime nowUtc)
    {
        EnsureStatus(nameof(MarkFailed), EmailStatus.Processing, EmailStatus.Queued, EmailStatus.RetryScheduled);
        SetFailure(EmailStatus.Failed, smtpCode, category, reason, nowUtc);
        Finish(nowUtc);
    }

    public void ScheduleRetry(int? smtpCode, string reason, SmtpErrorCategory category, DateTime nowUtc)
    {
        EnsureStatus(nameof(ScheduleRetry), EmailStatus.Processing);
        SetFailure(EmailStatus.RetryScheduled, smtpCode, category, reason, nowUtc);
        foreach (var recipient in _recipients)
        {
            recipient.ResetForRetry(includeRejected: false, nowUtc);
        }
    }

    public void MarkDeadLettered(int? smtpCode, string reason, SmtpErrorCategory category, DateTime nowUtc)
    {
        EnsureStatus(nameof(MarkDeadLettered), EmailStatus.Processing);
        SetFailure(EmailStatus.DeadLettered, smtpCode, category, reason, nowUtc);
        Finish(nowUtc);
    }

    /// <summary>The server may or may not have accepted the message. It is parked for a human decision, never retried blindly.</summary>
    public void MarkUnknown(string reason, DateTime nowUtc)
    {
        EnsureStatus(nameof(MarkUnknown), EmailStatus.Processing);
        SetFailure(EmailStatus.Unknown, null, SmtpErrorCategory.UnknownOutcome, reason, nowUtc);
        Finish(nowUtc);
    }

    public void Cancel(DateTime nowUtc)
    {
        // Cancelling while Processing is not safe: the SMTP transaction may already be past DATA.
        EnsureStatus(nameof(Cancel), EmailStatus.Queued, EmailStatus.RetryScheduled);
        Status = EmailStatus.Cancelled;
        Finish(nowUtc);
    }

    /// <summary>Operator-driven retry. Retrying an Unknown outcome can duplicate the email, so it needs explicit confirmation.</summary>
    public void PrepareManualRetry(bool acceptPossibleDuplicate, DateTime nowUtc)
    {
        EnsureStatus(nameof(PrepareManualRetry), EmailStatus.Failed, EmailStatus.DeadLettered, EmailStatus.Rejected, EmailStatus.Unknown);
        if (Status == EmailStatus.Unknown && !acceptPossibleDuplicate)
        {
            throw new InvalidStateException("The previous attempt may already have been accepted by the server. Confirm the possible duplicate to retry.");
        }

        foreach (var recipient in _recipients)
        {
            recipient.ResetForRetry(includeRejected: true, nowUtc);
        }

        Status = EmailStatus.Queued;
        CompletedAtUtc = null;
        Touch(nowUtc);
    }

    /// <summary>
    /// Called when a worker lease expired while the message was Processing (worker crash / kill).
    /// If the crashed attempt never reached the end-of-data commit point nothing was submitted and it is safe
    /// to queue it again; otherwise the outcome is unknown.
    /// </summary>
    public bool RecoverAbandonedAttempt(string reason, DateTime nowUtc)
    {
        EnsureStatus(nameof(RecoverAbandonedAttempt), EmailStatus.Processing);
        var inFlight = _attempts.SingleOrDefault(a => a.IsInFlight);
        var commitReached = inFlight?.CommitPointReached ?? false;
        var category = commitReached ? SmtpErrorCategory.UnknownOutcome : SmtpErrorCategory.Network;
        inFlight?.Complete(
            new DeliveryAttemptResult(
                commitReached ? DeliveryOutcome.Unknown : DeliveryOutcome.TransientFailure,
                category,
                null,
                null,
                null,
                reason,
                null,
                commitReached),
            nowUtc);

        if (commitReached)
        {
            MarkUnknown(reason, nowUtc);
            return false;
        }

        SetFailure(EmailStatus.RetryScheduled, null, category, reason, nowUtc);
        return true;
    }

    public EmailDeliveryAttempt GetAttempt(Guid attemptId) =>
        _attempts.SingleOrDefault(a => a.Id == attemptId) ?? throw new DomainException($"Attempt {attemptId} not found.");

    private void AddRecipients(IEnumerable<RecipientSpec> recipients, DateTime nowUtc)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in recipients)
        {
            Guard.NoLineBreaks(spec.DisplayName, "Recipient display name");
            if (!seen.Add(spec.Address.Value))
            {
                continue;
            }

            _recipients.Add(new EmailRecipient(
                Guid.NewGuid(),
                Id,
                spec.Address.Value,
                Text.TruncateOrNull(spec.DisplayName, DomainLimits.MaxDisplayNameLength),
                spec.Kind,
                nowUtc));
        }
    }

    private void AddAttachments(IEnumerable<AttachmentSpec> attachments, DateTime nowUtc)
    {
        foreach (var spec in attachments)
        {
            var fileName = Path.GetFileName(Guard.NoLineBreaks(Guard.NotNullOrWhiteSpace(spec.FileName, "Attachment file name"), "Attachment file name")!);
            Guard.MaxLength(Guard.NotNullOrWhiteSpace(fileName, "Attachment file name"), DomainLimits.MaxFileNameLength, "Attachment file name");
            var contentType = ValidateContentType(spec.ContentType);

            if (spec.Content is null || spec.Content.Length == 0)
            {
                throw new DomainException($"Attachment '{fileName}' is empty.");
            }

            var contentId = spec.ContentId?.Trim();
            if (spec.IsInline)
            {
                Guard.MaxLength(Guard.NotNullOrWhiteSpace(contentId, "Inline attachment Content-ID"), DomainLimits.MaxContentIdLength, "Content-ID");
                Guard.NoLineBreaks(contentId, "Content-ID");
                if (contentId!.IndexOfAny(IllegalContentIdChars) >= 0)
                {
                    throw new DomainException($"Content-ID '{contentId}' contains illegal characters.");
                }

                if (_attachments.Any(a => string.Equals(a.ContentId, contentId, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new DomainException($"Content-ID '{contentId}' is used more than once.");
                }
            }

            var sha256 = Convert.ToHexString(SHA256.HashData(spec.Content));
            _attachments.Add(new EmailAttachment(Guid.NewGuid(), Id, fileName, contentType, spec.Content, sha256, spec.IsInline, spec.IsInline ? contentId : null, nowUtc));
        }
    }

    private static string ValidateContentType(string? contentType)
    {
        var value = Guard.NoLineBreaks(Guard.NotNullOrWhiteSpace(contentType, "Attachment content type"), "Attachment content type")!.Trim();
        Guard.MaxLength(value, DomainLimits.MaxContentTypeLength, "Attachment content type");
        var separator = value.IndexOf(ContentTypeSeparator);
        if (separator <= 0 || separator == value.Length - 1 || value.Contains(';', StringComparison.Ordinal) || value.Contains(' ', StringComparison.Ordinal))
        {
            throw new DomainException($"'{value}' is not a valid media type (expected type/subtype).");
        }

        return value.ToLowerInvariant();
    }

    private void SetFailure(EmailStatus status, int? smtpCode, SmtpErrorCategory category, string reason, DateTime nowUtc)
    {
        Status = status;
        LastSmtpCode = smtpCode;
        LastErrorCategory = category;
        LastError = Text.Truncate(reason, DomainLimits.MaxErrorMessageLength);
        Touch(nowUtc);
    }

    private void Finish(DateTime nowUtc)
    {
        CompletedAtUtc = nowUtc;
        Touch(nowUtc);
    }

    private void EnsureStatus(string operation, params EmailStatus[] allowed)
    {
        if (!allowed.Contains(Status))
        {
            throw new InvalidStateException($"Cannot {operation} a message in status {Status}.");
        }
    }
}
