using Microsoft.EntityFrameworkCore;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Domain.Entities;
using SmtpEngine.Domain.Enums;

namespace SmtpEngine.Persistence.Repositories;

internal sealed class SmtpConfigurationRepository : ISmtpConfigurationRepository
{
    private readonly SmtpEngineDbContext _db;

    public SmtpConfigurationRepository(SmtpEngineDbContext db)
    {
        _db = db;
    }

    public Task<SmtpConfiguration?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        _db.SmtpConfigurations.SingleOrDefaultAsync(c => c.Id == id, cancellationToken);

    public Task<SmtpConfiguration?> GetByNameAsync(string name, CancellationToken cancellationToken) =>
        _db.SmtpConfigurations.SingleOrDefaultAsync(c => c.Name == name, cancellationToken);

    public async Task<IReadOnlyList<SmtpConfiguration>> ListAsync(CancellationToken cancellationToken) =>
        await _db.SmtpConfigurations.AsNoTracking().OrderBy(c => c.Name).ToListAsync(cancellationToken);

    public Task<bool> NameExistsAsync(string name, Guid? excludingId, CancellationToken cancellationToken) =>
        _db.SmtpConfigurations.AnyAsync(c => c.Name == name && (excludingId == null || c.Id != excludingId), cancellationToken);

    public void Add(SmtpConfiguration configuration) => _db.SmtpConfigurations.Add(configuration);
}

internal sealed class EmailDeliveryRepository : IEmailDeliveryRepository
{
    private readonly SmtpEngineDbContext _db;

    public EmailDeliveryRepository(SmtpEngineDbContext db)
    {
        _db = db;
    }

    public Task<EmailMessage?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        _db.EmailMessages
            .Include(m => m.Recipients)
            .Include(m => m.Attachments)
            .Include(m => m.Attempts)
            .AsSplitQuery()
            .SingleOrDefaultAsync(m => m.Id == id, cancellationToken);

    public Task<EmailMessage?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken) =>
        _db.EmailMessages.AsNoTracking().SingleOrDefaultAsync(m => m.IdempotencyKey == idempotencyKey, cancellationToken);

    public void Add(EmailMessage message) => _db.EmailMessages.Add(message);
}

internal sealed class DeadLetterRepository : IDeadLetterRepository
{
    private readonly SmtpEngineDbContext _db;

    public DeadLetterRepository(SmtpEngineDbContext db)
    {
        _db = db;
    }

    public void Add(DeadLetterMessage deadLetter) => _db.DeadLetterMessages.Add(deadLetter);

    public Task<DeadLetterMessage?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        _db.DeadLetterMessages.SingleOrDefaultAsync(d => d.Id == id, cancellationToken);

    public Task<DeadLetterMessage?> GetActiveByMessageIdAsync(Guid messageId, CancellationToken cancellationToken) =>
        _db.DeadLetterMessages.SingleOrDefaultAsync(d => d.EmailMessageId == messageId && d.RequeuedAtUtc == null, cancellationToken);
}

internal sealed class AuditLogRepository : IAuditLogRepository
{
    private readonly SmtpEngineDbContext _db;

    public AuditLogRepository(SmtpEngineDbContext db)
    {
        _db = db;
    }

    public void Add(EmailAuditLog entry) => _db.EmailAuditLogs.Add(entry);
}

/// <summary>
/// Database-backed queue. Claiming is a single conditional UPDATE:
/// <code>
/// UPDATE EmailQueue SET Status = Processing, LeaseOwner = @worker, LeaseToken = @token, LeaseExpiresAtUtc = @expires, ...
/// WHERE Id IN (@candidates) AND Status = Pending AND AvailableAtUtc &lt;= @now
/// </code>
/// The WHERE clause is re-evaluated under the row lock, so when two workers race for the same row only one
/// UPDATE matches it; each worker then reads back exactly the rows that carry its own lease token.
/// Works the same on SQL Server (row locks) and SQLite (database write lock).
/// </summary>
internal sealed class EfEmailQueue : IEmailQueue
{
    private readonly SmtpEngineDbContext _db;
    private readonly TimeProvider _clock;

    public EfEmailQueue(SmtpEngineDbContext db, TimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    public void Enqueue(EmailQueueItem item) => _db.EmailQueue.Add(item);

    public async Task<IReadOnlyList<QueueClaim>> ClaimBatchAsync(string workerId, int batchSize, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var expiresAt = now.Add(leaseDuration);
        var token = Guid.NewGuid();

        var candidates = await _db.EmailQueue.AsNoTracking()
            .Where(q => q.Status == QueueItemStatus.Pending && q.AvailableAtUtc <= now)
            .OrderBy(q => q.AvailableAtUtc)
            .Select(q => q.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        if (candidates.Count == 0)
        {
            return [];
        }

        await _db.EmailQueue
            .Where(q => candidates.Contains(q.Id) && q.Status == QueueItemStatus.Pending && q.AvailableAtUtc <= now)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(q => q.Status, QueueItemStatus.Processing)
                    .SetProperty(q => q.LeaseOwner, workerId)
                    .SetProperty(q => q.LeaseToken, token)
                    .SetProperty(q => q.LeaseExpiresAtUtc, expiresAt)
                    .SetProperty(q => q.ClaimCount, q => q.ClaimCount + 1)
                    .SetProperty(q => q.ConcurrencyStamp, token)
                    .SetProperty(q => q.UpdatedAtUtc, now),
                cancellationToken);

        return await _db.EmailQueue.AsNoTracking()
            .Where(q => q.LeaseToken == token)
            .Select(q => new QueueClaim(q.Id, q.EmailMessageId, token))
            .ToListAsync(cancellationToken);
    }

    public Task<EmailQueueItem?> GetByMessageIdAsync(Guid messageId, CancellationToken cancellationToken) =>
        _db.EmailQueue.SingleOrDefaultAsync(q => q.EmailMessageId == messageId, cancellationToken);

    public async Task<IReadOnlyList<EmailQueueItem>> GetExpiredLeasesAsync(DateTime nowUtc, int maxItems, CancellationToken cancellationToken) =>
        await _db.EmailQueue.AsNoTracking()
            .Where(q => q.Status == QueueItemStatus.Processing && q.LeaseExpiresAtUtc <= nowUtc)
            .OrderBy(q => q.LeaseExpiresAtUtc)
            .Take(maxItems)
            .ToListAsync(cancellationToken);
}
