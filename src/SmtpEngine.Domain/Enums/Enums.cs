namespace SmtpEngine.Domain.Enums;

/// <summary>Lifecycle of an outgoing email inside the engine.</summary>
/// <remarks>
/// <see cref="Accepted"/> means the SMTP server took responsibility for the message (250 after DATA).
/// It is deliberately NOT called "Delivered": SMTP acceptance is not proof of inbox delivery.
/// </remarks>
public enum EmailStatus
{
    Queued = 0,
    Processing = 1,
    RetryScheduled = 2,
    Accepted = 3,
    PartiallyAccepted = 4,
    Rejected = 5,
    Failed = 6,
    DeadLettered = 7,
    Unknown = 8,
    Cancelled = 9
}

/// <summary>Result of a single delivery attempt.</summary>
public enum DeliveryOutcome
{
    Accepted = 0,
    PartiallyAccepted = 1,
    Rejected = 2,
    TransientFailure = 3,
    Failed = 4,
    Unknown = 5
}

/// <summary>Centralized classification of SMTP / transport failures.</summary>
public enum SmtpErrorCategory
{
    None = 0,
    Transient = 1,
    Permanent = 2,
    Authentication = 3,
    Configuration = 4,
    Network = 5,
    UnknownOutcome = 6
}

/// <summary>How TLS is negotiated with the SMTP server.</summary>
public enum TlsMode
{
    /// <summary>Plain text. Only acceptable for local development relays; credentials are refused in this mode.</summary>
    None = 0,

    /// <summary>Connect in plain text then upgrade with STARTTLS. Fails if the server does not advertise STARTTLS.</summary>
    StartTls = 1,

    /// <summary>TLS handshake immediately after TCP connect (SMTPS, usually port 465).</summary>
    ImplicitTls = 2
}

public enum SmtpAuthMechanism
{
    /// <summary>No AUTH command is sent (relay permitted by IP / anonymous).</summary>
    None = 0,
    Plain = 1,
    Login = 2
}

public enum RecipientKind
{
    To = 0,
    Cc = 1,
    Bcc = 2
}

public enum RecipientDeliveryStatus
{
    Pending = 0,
    Accepted = 1,
    Rejected = 2,
    Deferred = 3
}

public enum QueueItemStatus
{
    Pending = 0,
    Processing = 1,
    Completed = 2
}

public enum AuditAction
{
    ConfigurationCreated = 0,
    ConfigurationUpdated = 1,
    ConfigurationPasswordChanged = 2,
    ConfigurationEnabled = 3,
    ConfigurationDisabled = 4,
    ConfigurationValidated = 5,
    MessageQueued = 10,
    MessageAccepted = 11,
    MessageRejected = 12,
    MessageRetryScheduled = 13,
    MessageDeadLettered = 14,
    MessageUnknownOutcome = 15,
    MessageCancelled = 16,
    MessageManuallyRetried = 17,
    MessageRequeuedFromDeadLetter = 18,
    DuplicateSubmissionIgnored = 19,
    MessageFailed = 20,
    AbandonedAttemptRecovered = 21
}
