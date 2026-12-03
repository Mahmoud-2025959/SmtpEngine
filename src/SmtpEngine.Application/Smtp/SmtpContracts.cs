using SmtpEngine.Domain.Enums;

namespace SmtpEngine.Application.Smtp;

/// <summary>A parsed SMTP reply (possibly multiline). <see cref="Lines"/> holds the text after "ddd-" / "ddd ".</summary>
public sealed record SmtpReply(int Code, IReadOnlyList<string> Lines, string? EnhancedStatusCode)
{
    private const int PositiveCompletionClass = 2;
    private const int PositiveIntermediateClass = 3;
    private const int TransientNegativeClass = 4;
    private const int PermanentNegativeClass = 5;
    private const int ClassDivisor = 100;

    public int ReplyClass => Code / ClassDivisor;
    public bool IsPositiveCompletion => ReplyClass == PositiveCompletionClass;
    public bool IsPositiveIntermediate => ReplyClass == PositiveIntermediateClass;
    public bool IsTransientNegative => ReplyClass == TransientNegativeClass;
    public bool IsPermanentNegative => ReplyClass == PermanentNegativeClass;
    public string Text => string.Join(" | ", Lines);

    public override string ToString() => $"{Code} {Text}";
}

/// <summary>How far the SMTP transaction got. Used to classify failures and to decide if delivery may have happened.</summary>
public enum SmtpTransactionStage
{
    NotStarted = 0,
    Connecting = 1,
    Greeting = 2,
    Ehlo = 3,
    StartTls = 4,
    Authentication = 5,
    MailFrom = 6,
    RcptTo = 7,
    Data = 8,
    SendingContent = 9,

    /// <summary>The end-of-data marker was sent; the server may accept at any time from here.</summary>
    AwaitingFinalReply = 10,
    Completed = 11,
    Quit = 12
}

/// <summary>What went wrong at transport level, independent of the SMTP reply code.</summary>
public enum SmtpFailureKind
{
    None = 0,
    UnexpectedReply = 1,
    Timeout = 2,
    ConnectionLost = 3,
    ConnectionRefused = 4,
    HostNotFound = 5,
    TlsCertificateInvalid = 6,
    TlsNotSupportedByServer = 7,
    TlsHandshakeFailed = 8,
    AuthMechanismNotSupported = 9,
    InsecureAuthenticationRefused = 10,
    MessageTooLarge = 11,
    ProtocolViolation = 12,
    Cancelled = 13,
    AllRecipientsRejected = 14,

    /// <summary>The engine could not persist the commit point; the end-of-data marker was not sent.</summary>
    CheckpointFailed = 15
}

/// <summary>Plaintext credentials, materialized only for the duration of a session. ToString never reveals the password.</summary>
public sealed record SmtpCredentials(string Username, string Password)
{
    public override string ToString() => $"SmtpCredentials {{ Username = {Username}, Password = *** }}";
}

/// <summary>Everything the transport needs to talk to one SMTP server.</summary>
public sealed record SmtpEndpoint
{
    public required Guid ConfigurationId { get; init; }
    public required string Host { get; init; }
    public required int Port { get; init; }
    public required TlsMode TlsMode { get; init; }
    public required SmtpAuthMechanism AuthMechanism { get; init; }
    public SmtpCredentials? Credentials { get; init; }
    public required TimeSpan ConnectionTimeout { get; init; }
    public required TimeSpan CommandTimeout { get; init; }
    public required string ClientHostName { get; init; }
    public required long MaxMessageSizeBytes { get; init; }
    public required int MaxConcurrentConnections { get; init; }
    public required int MaxMessagesPerConnection { get; init; }
    public required TimeSpan IdleConnectionTimeout { get; init; }
    public required int MaxMessagesPerMinute { get; init; }
    public string? PinnedCertificateThumbprint { get; init; }

    /// <summary>Changes whenever the configuration is edited (its UpdatedAtUtc ticks).</summary>
    public required long ConfigurationVersion { get; init; }

    /// <summary>Pooled connections are only reused while the configuration version is unchanged.</summary>
    public string PoolKey => $"{ConfigurationId:N}:{ConfigurationVersion}";
}

/// <summary>SMTP envelope: what goes into MAIL FROM / RCPT TO. Independent of the From/To headers.</summary>
public sealed record SmtpEnvelope(string MailFrom, IReadOnlyList<string> Recipients, bool RequiresUtf8 = false);

public sealed record RecipientReply(string Address, SmtpReply Reply)
{
    public bool Accepted => Reply.IsPositiveCompletion;
}

/// <summary>The full story of one SMTP transaction, success or failure.</summary>
public sealed record SmtpTransactionResult
{
    public required SmtpTransactionStage StageReached { get; init; }
    public required SmtpFailureKind FailureKind { get; init; }

    /// <summary>The reply that ended the transaction (final 250 after DATA, or the failing reply).</summary>
    public SmtpReply? LastReply { get; init; }

    public IReadOnlyList<RecipientReply> RecipientReplies { get; init; } = [];
    public string? ErrorMessage { get; init; }
    public required string Transcript { get; init; }
    public bool CommitPointReached { get; init; }
    public TimeSpan Duration { get; init; }
    public bool ConnectionReused { get; init; }

    public bool MessageAccepted => FailureKind == SmtpFailureKind.None && LastReply is { IsPositiveCompletion: true } && StageReached == SmtpTransactionStage.Completed;
}

/// <summary>Result of a configuration health check (connect, EHLO, TLS, AUTH, QUIT – no message sent).</summary>
public sealed record SmtpProbeResult
{
    public required bool Succeeded { get; init; }
    public required SmtpTransactionStage StageReached { get; init; }
    public required SmtpFailureKind FailureKind { get; init; }
    public SmtpReply? LastReply { get; init; }
    public string? ErrorMessage { get; init; }
    public IReadOnlyList<string> Capabilities { get; init; } = [];
    public bool TlsEstablished { get; init; }
    public string? TlsProtocol { get; init; }
    public required string Transcript { get; init; }
    public TimeSpan Duration { get; init; }
}
