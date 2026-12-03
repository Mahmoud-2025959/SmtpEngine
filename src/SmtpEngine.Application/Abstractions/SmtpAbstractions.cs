using SmtpEngine.Application.Smtp;
using SmtpEngine.Domain.Entities;

namespace SmtpEngine.Application.Abstractions;

/// <summary>
/// Application-facing SMTP transport. The implementation owns connections (pooling, TLS, AUTH)
/// and runs the MAIL FROM / RCPT TO / DATA sequence. It never throws for SMTP or network failures:
/// every outcome comes back as a <see cref="SmtpTransactionResult"/> so it can be classified centrally.
/// </summary>
public interface ISmtpTransport
{
    Task<SmtpTransactionResult> SendAsync(
        SmtpEndpoint endpoint,
        SmtpEnvelope envelope,
        ReadOnlyMemory<byte> message,
        IDeliveryCheckpoint checkpoint,
        CancellationToken cancellationToken);

    Task<SmtpProbeResult> ProbeAsync(SmtpEndpoint endpoint, CancellationToken cancellationToken);
}

/// <summary>
/// Called by the transport right before the end-of-data marker is written.
/// The implementation persists the fact that the commit point was reached, so a crash afterwards is
/// recognised as an unknown outcome instead of being retried blindly.
/// </summary>
public interface IDeliveryCheckpoint
{
    Task MarkCommitPointAsync(CancellationToken cancellationToken);
}

/// <summary>Builds the RFC 5322 / MIME representation of a message.</summary>
public interface IMimeMessageBuilder
{
    MimeBuildResult Build(EmailMessage message);
}

public sealed record MimeBuildResult(byte[] Content, bool RequiresSmtpUtf8)
{
    public long SizeBytes => Content.LongLength;
}

/// <summary>Encrypts secrets at rest (SMTP passwords).</summary>
public interface ICredentialProtector
{
    string Protect(string plaintext);

    string Unprotect(string protectedValue);
}

/// <summary>Per-configuration throttling of outgoing messages.</summary>
public interface ISmtpRateLimiter
{
    ValueTask<IDisposable> AcquireAsync(Guid configurationId, int messagesPerMinute, CancellationToken cancellationToken);
}

/// <summary>Who is performing the current operation (API user, worker id, ...), for the audit trail.</summary>
public interface IActorContext
{
    string ActorName { get; }
}
