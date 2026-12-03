using SmtpEngine.Domain.Common;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Domain.Exceptions;

namespace SmtpEngine.Domain.Entities;

/// <summary>
/// Scheduling record for a message. Workers claim rows atomically (Pending + due + no live lease) and hold
/// a lease token while processing; only the lease holder may complete or reschedule the row.
/// One queue row per message (unique EmailMessageId) – this is the idempotency anchor for processing.
/// </summary>
public sealed class EmailQueueItem : Entity
{
    private EmailQueueItem()
    {
    }

    private EmailQueueItem(Guid id, Guid emailMessageId, DateTime nowUtc)
        : base(id, nowUtc)
    {
        EmailMessageId = emailMessageId;
        Status = QueueItemStatus.Pending;
        AvailableAtUtc = nowUtc;
    }

    public Guid EmailMessageId { get; private set; }
    public QueueItemStatus Status { get; private set; }

    /// <summary>Earliest time a worker may pick this item up (now, or the next retry time).</summary>
    public DateTime AvailableAtUtc { get; private set; }

    /// <summary>Number of times the item has been claimed by a worker (= delivery attempts started).</summary>
    public int ClaimCount { get; private set; }

    public string? LeaseOwner { get; private set; }
    public Guid? LeaseToken { get; private set; }
    public DateTime? LeaseExpiresAtUtc { get; private set; }

    /// <summary>
    /// Optimistic concurrency token. Changes on every modification (the atomic claim sets it to the lease token),
    /// so an API cancel racing with a worker claim fails instead of silently overwriting the claim.
    /// </summary>
    public Guid ConcurrencyStamp { get; private set; } = Guid.NewGuid();

    public static EmailQueueItem Create(Guid id, Guid emailMessageId, DateTime nowUtc) =>
        new(Guard.NotEmpty(id, nameof(id)), Guard.NotEmpty(emailMessageId, nameof(emailMessageId)), nowUtc);

    public bool IsHeldBy(Guid leaseToken) => Status == QueueItemStatus.Processing && LeaseToken == leaseToken;

    public bool IsClaimable(DateTime nowUtc) => Status == QueueItemStatus.Pending && AvailableAtUtc <= nowUtc;

    /// <summary>
    /// In-process form of the claim. The database implementation performs the same transition as one atomic
    /// conditional UPDATE (WHERE Status = Pending AND AvailableAtUtc &lt;= now) so concurrent workers cannot both win.
    /// </summary>
    public void Claim(string workerId, Guid leaseToken, DateTime leaseExpiresAtUtc, DateTime nowUtc)
    {
        if (!IsClaimable(nowUtc))
        {
            throw new InvalidStateException("The queue item is not available for claiming.");
        }

        Status = QueueItemStatus.Processing;
        LeaseOwner = Text.Truncate(Guard.NotNullOrWhiteSpace(workerId, nameof(workerId)), DomainLimits.MaxWorkerIdLength);
        LeaseToken = leaseToken;
        LeaseExpiresAtUtc = leaseExpiresAtUtc;
        ClaimCount++;
        ConcurrencyStamp = leaseToken;
        Touch(nowUtc);
    }

    public void Complete(Guid leaseToken, DateTime nowUtc)
    {
        EnsureLease(leaseToken);
        Status = QueueItemStatus.Completed;
        ClearLease(nowUtc);
    }

    public void ScheduleRetry(Guid leaseToken, DateTime availableAtUtc, DateTime nowUtc)
    {
        EnsureLease(leaseToken);
        Status = QueueItemStatus.Pending;
        AvailableAtUtc = availableAtUtc;
        ClearLease(nowUtc);
    }

    /// <summary>Cancellation is only safe before a worker claims the item.</summary>
    public void Cancel(DateTime nowUtc)
    {
        if (Status != QueueItemStatus.Pending)
        {
            throw new InvalidStateException("Only pending queue items can be cancelled; a worker is already processing this message.");
        }

        Status = QueueItemStatus.Completed;
        ClearLease(nowUtc);
    }

    /// <summary>Manual retry / dead-letter requeue puts a completed item back in the queue.</summary>
    public void Requeue(DateTime nowUtc)
    {
        if (Status != QueueItemStatus.Completed)
        {
            throw new InvalidStateException("Only completed queue items can be requeued.");
        }

        Status = QueueItemStatus.Pending;
        AvailableAtUtc = nowUtc;
        ClearLease(nowUtc);
    }

    /// <summary>Releases an expired lease left behind by a crashed worker.</summary>
    public void RecoverExpiredLease(DateTime availableAtUtc, bool requeue, DateTime nowUtc)
    {
        if (Status != QueueItemStatus.Processing || LeaseExpiresAtUtc is null || LeaseExpiresAtUtc > nowUtc)
        {
            throw new InvalidStateException("The queue item does not hold an expired lease.");
        }

        Status = requeue ? QueueItemStatus.Pending : QueueItemStatus.Completed;
        AvailableAtUtc = availableAtUtc;
        ClearLease(nowUtc);
    }

    private void EnsureLease(Guid leaseToken)
    {
        if (!IsHeldBy(leaseToken))
        {
            throw new InvalidStateException("The queue lease was lost (expired or taken by another worker).");
        }
    }

    private void ClearLease(DateTime nowUtc)
    {
        LeaseOwner = null;
        LeaseToken = null;
        LeaseExpiresAtUtc = null;
        ConcurrencyStamp = Guid.NewGuid();
        Touch(nowUtc);
    }
}
