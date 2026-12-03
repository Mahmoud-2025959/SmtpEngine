using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Common;
using SmtpEngine.Application.Options;
using SmtpEngine.Domain.Entities;
using SmtpEngine.Domain.Enums;

namespace SmtpEngine.Application.Delivery;

public interface ILeaseRecoveryService
{
    Task<int> RecoverAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Handles queue items whose worker died while holding the lease.
/// The persisted commit point decides: never reached → safe to requeue; reached → Unknown (manual review).
/// </summary>
public sealed class LeaseRecoveryService : ILeaseRecoveryService
{
    private const string AbandonedReason = "The worker processing this message stopped before recording a result (lease expired).";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _clock;
    private readonly QueueOptions _options;
    private readonly ILogger<LeaseRecoveryService> _logger;

    public LeaseRecoveryService(IServiceScopeFactory scopeFactory, TimeProvider clock, IOptions<QueueOptions> options, ILogger<LeaseRecoveryService> logger)
    {
        _scopeFactory = scopeFactory;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<int> RecoverAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<EmailQueueItem> expired;
        await using (var scope = _scopeFactory.CreateAsyncScope())
        {
            expired = await scope.ServiceProvider.GetRequiredService<IEmailQueue>()
                .GetExpiredLeasesAsync(_clock.GetUtcNow().UtcDateTime, _options.MaxLeaseRecoveriesPerCycle, cancellationToken);
        }

        var recovered = 0;
        foreach (var item in expired)
        {
            if (await TryRecoverAsync(item.EmailMessageId, cancellationToken))
            {
                recovered++;
            }
        }

        return recovered;
    }

    private async Task<bool> TryRecoverAsync(Guid messageId, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var queue = services.GetRequiredService<IEmailQueue>();
        var messages = services.GetRequiredService<IEmailDeliveryRepository>();
        var audit = services.GetRequiredService<IAuditTrail>();
        var unitOfWork = services.GetRequiredService<IUnitOfWork>();
        var now = _clock.GetUtcNow().UtcDateTime;

        var item = await queue.GetByMessageIdAsync(messageId, cancellationToken);
        if (item is null || item.Status != QueueItemStatus.Processing || item.LeaseExpiresAtUtc > now)
        {
            return false;
        }

        var message = await messages.GetByIdAsync(messageId, cancellationToken);
        var requeue = message is { Status: EmailStatus.Processing }
            ? message.RecoverAbandonedAttempt(AbandonedReason, now)
            : message is not null && !message.IsFinal;

        item.RecoverExpiredLease(now, requeue, now);
        audit.Record(AuditAction.AbandonedAttemptRecovered, EmailAuditLog.MessageEntity, messageId, requeue ? "Requeued: the end-of-data marker was never sent." : "Marked Unknown: the end-of-data marker had been sent.");

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (ConflictException)
        {
            _logger.LogDebug("Lease for message {MessageId} was recovered by another worker.", messageId);
            return false;
        }
    }
}
