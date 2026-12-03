using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Smtp;
using SmtpEngine.Infrastructure.Smtp.Client;
using SmtpEngine.Infrastructure.Smtp.Protocol;

namespace SmtpEngine.Infrastructure.Smtp;

/// <summary>
/// <see cref="ISmtpTransport"/> on top of the connection pool and the hand-written SMTP client.
/// Never throws for SMTP / network failures: it reports the stage reached, the failing reply, per-recipient replies,
/// whether the commit point was passed, and the redacted transcript.
/// </summary>
public sealed class SmtpTransport : ISmtpTransport
{
    private readonly ISmtpConnectionPool _pool;
    private readonly ISmtpClientFactory _clientFactory;
    private readonly SmtpTransportOptions _options;
    private readonly ILogger<SmtpTransport> _logger;

    public SmtpTransport(ISmtpConnectionPool pool, ISmtpClientFactory clientFactory, IOptions<SmtpTransportOptions> options, ILogger<SmtpTransport> logger)
    {
        _pool = pool;
        _clientFactory = clientFactory;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<SmtpTransactionResult> SendAsync(
        SmtpEndpoint endpoint,
        SmtpEnvelope envelope,
        ReadOnlyMemory<byte> message,
        IDeliveryCheckpoint checkpoint,
        CancellationToken cancellationToken)
    {
        var transcript = new SmtpTranscript(_options.MaxTranscriptLength);
        var stopwatch = Stopwatch.StartNew();
        var result = await SendOnceAsync(endpoint, envelope, message, checkpoint, transcript, stopwatch, cancellationToken);

        // A pooled connection can be closed by the server while idle. If it dies before MAIL FROM was accepted,
        // nothing was transmitted, so trying once more on a fresh connection is safe.
        if (result.ConnectionReused && IsStaleConnectionFailure(result))
        {
            transcript.Info("Pooled connection was stale; retrying once on a new connection.");
            result = await SendOnceAsync(endpoint, envelope, message, checkpoint, transcript, stopwatch, cancellationToken);
        }

        return result;
    }

    public async Task<SmtpProbeResult> ProbeAsync(SmtpEndpoint endpoint, CancellationToken cancellationToken)
    {
        var transcript = new SmtpTranscript(_options.MaxTranscriptLength);
        var stopwatch = Stopwatch.StartNew();
        await using var client = _clientFactory.Create(endpoint, transcript);
        try
        {
            await client.OpenAsync(cancellationToken);
            var capabilities = client.Capabilities.Describe();
            var tls = client.IsTlsActive;
            var protocol = client.TlsProtocol;
            await client.QuitAsync(cancellationToken);
            return new SmtpProbeResult
            {
                Succeeded = true,
                StageReached = SmtpTransactionStage.Quit,
                FailureKind = SmtpFailureKind.None,
                Capabilities = capabilities,
                TlsEstablished = tls,
                TlsProtocol = protocol,
                Transcript = transcript.ToString(),
                Duration = stopwatch.Elapsed
            };
        }
        catch (SmtpSessionException ex)
        {
            return new SmtpProbeResult
            {
                Succeeded = false,
                StageReached = client.Stage,
                FailureKind = ex.Kind,
                LastReply = ex.Reply,
                ErrorMessage = ex.Message,
                Capabilities = client.Capabilities.Describe(),
                TlsEstablished = client.IsTlsActive,
                TlsProtocol = client.TlsProtocol,
                Transcript = transcript.ToString(),
                Duration = stopwatch.Elapsed
            };
        }
    }

    private async Task<SmtpTransactionResult> SendOnceAsync(
        SmtpEndpoint endpoint,
        SmtpEnvelope envelope,
        ReadOnlyMemory<byte> message,
        IDeliveryCheckpoint checkpoint,
        SmtpTranscript transcript,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        PooledSmtpClient lease;
        try
        {
            lease = await _pool.AcquireAsync(endpoint, transcript, cancellationToken);
        }
        catch (SmtpSessionOpenException ex)
        {
            return Failure(ex.Stage, ex.Session, null, transcript, stopwatch, reused: false);
        }
        catch (OperationCanceledException)
        {
            return Failure(SmtpTransactionStage.NotStarted, new SmtpSessionException(SmtpFailureKind.Cancelled, "Cancelled while waiting for a connection slot."), null, transcript, stopwatch, reused: false);
        }

        await using (lease)
        {
            var client = lease.Client;
            try
            {
                var finalReply = await client.SendMailAsync(envelope, message, checkpoint, cancellationToken);
                lease.Reusable = true;
                return new SmtpTransactionResult
                {
                    StageReached = SmtpTransactionStage.Completed,
                    FailureKind = SmtpFailureKind.None,
                    LastReply = finalReply,
                    RecipientReplies = client.RecipientReplies.ToList(),
                    Transcript = transcript.ToString(),
                    CommitPointReached = true,
                    Duration = stopwatch.Elapsed,
                    ConnectionReused = lease.Reused
                };
            }
            catch (SmtpSessionException ex)
            {
                var failure = Failure(client.Stage, ex, client, transcript, stopwatch, lease.Reused);
                lease.Reusable = await TryRecoverSessionAsync(client, ex, cancellationToken);
                return failure;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Unexpected error during SMTP transaction with {Host}.", endpoint.Host);
                return Failure(client.Stage, new SmtpSessionException(SmtpFailureKind.ProtocolViolation, ex.Message, null, ex), client, transcript, stopwatch, lease.Reused);
            }
        }
    }

    private static bool IsStaleConnectionFailure(SmtpTransactionResult result) =>
        result.StageReached == SmtpTransactionStage.MailFrom
        && !result.CommitPointReached
        && result.FailureKind is SmtpFailureKind.ConnectionLost or SmtpFailureKind.Timeout
            or SmtpFailureKind.ProtocolViolation;

    /// <summary>After a negative reply the session is still in sync with the server: RSET makes it reusable.</summary>
    private static async Task<bool> TryRecoverSessionAsync(ISmtpClient client, SmtpSessionException ex, CancellationToken cancellationToken)
    {
        if (ex.ConnectionUnusable || !client.IsUsable)
        {
            return false;
        }

        try
        {
            await client.ResetAsync(cancellationToken);
            return true;
        }
        catch (Exception resetError) when (resetError is SmtpSessionException or OperationCanceledException)
        {
            return false;
        }
    }

    private static SmtpTransactionResult Failure(
        SmtpTransactionStage stage,
        SmtpSessionException ex,
        ISmtpClient? client,
        SmtpTranscript transcript,
        Stopwatch stopwatch,
        bool reused) => new()
        {
            StageReached = stage,
            FailureKind = ex.Kind,
            LastReply = ex.Reply,
            RecipientReplies = client?.RecipientReplies.ToList() ?? [],
            ErrorMessage = ex.Message,
            Transcript = transcript.ToString(),
            CommitPointReached = client?.CommitPointReached ?? false,
            Duration = stopwatch.Elapsed,
            ConnectionReused = reused
        };
}
