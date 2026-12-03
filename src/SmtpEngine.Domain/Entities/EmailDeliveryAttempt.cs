using SmtpEngine.Domain.Common;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Domain.Exceptions;

namespace SmtpEngine.Domain.Entities;

/// <summary>
/// One try at handing the message to an SMTP server, including the redacted protocol transcript.
/// An attempt with <see cref="CompletedAtUtc"/> = null is still in flight (or its worker crashed).
/// </summary>
public sealed class EmailDeliveryAttempt : Entity
{
    private EmailDeliveryAttempt()
    {
    }

    internal EmailDeliveryAttempt(Guid id, Guid emailMessageId, Guid smtpConfigurationId, int attemptNumber, string workerId, DateTime nowUtc)
        : base(id, nowUtc)
    {
        EmailMessageId = emailMessageId;
        SmtpConfigurationId = smtpConfigurationId;
        AttemptNumber = attemptNumber;
        WorkerId = Text.Truncate(workerId, DomainLimits.MaxWorkerIdLength);
        StartedAtUtc = nowUtc;
    }

    public Guid EmailMessageId { get; private set; }
    public Guid SmtpConfigurationId { get; private set; }
    public int AttemptNumber { get; private set; }
    public string WorkerId { get; private set; } = string.Empty;
    public DateTime StartedAtUtc { get; private set; }

    /// <summary>
    /// Set just before the end-of-data marker (CRLF.CRLF) is written. From this point the server may accept
    /// the message at any moment, so losing the connection means the outcome is unknown.
    /// </summary>
    public DateTime? CommitPointReachedAtUtc { get; private set; }

    public DateTime? CompletedAtUtc { get; private set; }
    public long? DurationMilliseconds { get; private set; }
    public DeliveryOutcome? Outcome { get; private set; }
    public SmtpErrorCategory ErrorCategory { get; private set; }
    public int? SmtpCode { get; private set; }
    public string? EnhancedStatusCode { get; private set; }
    public string? SmtpResponse { get; private set; }
    public string? ErrorMessage { get; private set; }

    /// <summary>Client/server conversation with AUTH payloads redacted.</summary>
    public string? Transcript { get; private set; }

    public bool IsInFlight => CompletedAtUtc is null;

    public bool CommitPointReached => CommitPointReachedAtUtc is not null;

    public void MarkCommitPoint(DateTime nowUtc)
    {
        EnsureInFlight();
        CommitPointReachedAtUtc = nowUtc;
        Touch(nowUtc);
    }

    public void Complete(DeliveryAttemptResult result, DateTime nowUtc)
    {
        EnsureInFlight();
        CompletedAtUtc = nowUtc;
        DurationMilliseconds = (long)(nowUtc - StartedAtUtc).TotalMilliseconds;
        Outcome = result.Outcome;
        ErrorCategory = result.ErrorCategory;
        SmtpCode = result.SmtpCode;
        EnhancedStatusCode = result.EnhancedStatusCode;
        SmtpResponse = Text.TruncateOrNull(result.SmtpResponse, DomainLimits.MaxSmtpResponseLength);
        ErrorMessage = Text.TruncateOrNull(result.ErrorMessage, DomainLimits.MaxErrorMessageLength);
        Transcript = result.Transcript;
        if (result.CommitPointReached && CommitPointReachedAtUtc is null)
        {
            CommitPointReachedAtUtc = nowUtc;
        }

        Touch(nowUtc);
    }

    private void EnsureInFlight()
    {
        if (!IsInFlight)
        {
            throw new InvalidStateException($"Delivery attempt {AttemptNumber} is already completed.");
        }
    }
}

/// <summary>What the delivery pipeline reports back for an attempt.</summary>
public sealed record DeliveryAttemptResult(
    DeliveryOutcome Outcome,
    SmtpErrorCategory ErrorCategory,
    int? SmtpCode,
    string? EnhancedStatusCode,
    string? SmtpResponse,
    string? ErrorMessage,
    string? Transcript,
    bool CommitPointReached);
