using Microsoft.Extensions.DependencyInjection;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Domain.Entities;
using SmtpEngine.Domain.Enums;

namespace SmtpEngine.Tests.Support;

/// <summary>
/// Thread-safe in-memory implementation of the persistence ports, used to test the application pipeline
/// (queue processor, retry, DLQ, recovery) quickly. The SQLite tests exercise the real EF Core implementation.
/// </summary>
public sealed class InMemoryStore
{
    public object Sync { get; } = new();
    public List<SmtpConfiguration> Configurations { get; } = [];
    public List<EmailMessage> Messages { get; } = [];
    public List<EmailQueueItem> Queue { get; } = [];
    public List<DeadLetterMessage> DeadLetters { get; } = [];
    public List<EmailAuditLog> AuditLogs { get; } = [];
    public int SaveCount;

    public T Read<T>(Func<InMemoryStore, T> query)
    {
        lock (Sync)
        {
            return query(this);
        }
    }
}

public static class InMemoryPersistenceRegistration
{
    public static IServiceCollection AddInMemoryPersistence(this IServiceCollection services, InMemoryStore store)
    {
        services.AddSingleton(store);
        services.AddScoped<IUnitOfWork, InMemoryUnitOfWork>();
        services.AddScoped<ISmtpConfigurationRepository, InMemoryConfigurationRepository>();
        services.AddScoped<IEmailDeliveryRepository, InMemoryDeliveryRepository>();
        services.AddScoped<IEmailQueue, InMemoryQueue>();
        services.AddScoped<IDeadLetterRepository, InMemoryDeadLetterRepository>();
        services.AddScoped<IAuditLogRepository, InMemoryAuditRepository>();
        services.AddScoped<IEmailReadQueries, InMemoryReadQueries>();
        return services;
    }
}

internal sealed class InMemoryUnitOfWork(InMemoryStore store) : IUnitOfWork
{
    public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref store.SaveCount);
        return Task.FromResult(1);
    }
}

internal sealed class InMemoryConfigurationRepository(InMemoryStore store) : ISmtpConfigurationRepository
{
    public Task<SmtpConfiguration?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(store.Read(s => s.Configurations.SingleOrDefault(c => c.Id == id)));

    public Task<SmtpConfiguration?> GetByNameAsync(string name, CancellationToken cancellationToken) =>
        Task.FromResult(store.Read(s => s.Configurations.SingleOrDefault(c => c.Name == name)));

    public Task<IReadOnlyList<SmtpConfiguration>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SmtpConfiguration>>(store.Read(s => s.Configurations.ToList()));

    public Task<bool> NameExistsAsync(string name, Guid? excludingId, CancellationToken cancellationToken) =>
        Task.FromResult(store.Read(s => s.Configurations.Any(c => c.Name == name && c.Id != excludingId)));

    public void Add(SmtpConfiguration configuration)
    {
        lock (store.Sync)
        {
            store.Configurations.Add(configuration);
        }
    }
}

internal sealed class InMemoryDeliveryRepository(InMemoryStore store) : IEmailDeliveryRepository
{
    public Task<EmailMessage?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(store.Read(s => s.Messages.SingleOrDefault(m => m.Id == id)));

    public Task<EmailMessage?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken) =>
        Task.FromResult(store.Read(s => s.Messages.SingleOrDefault(m => m.IdempotencyKey == idempotencyKey)));

    public void Add(EmailMessage message)
    {
        lock (store.Sync)
        {
            store.Messages.Add(message);
        }
    }
}

internal sealed class InMemoryQueue(InMemoryStore store, TimeProvider clock) : IEmailQueue
{
    public void Enqueue(EmailQueueItem item)
    {
        lock (store.Sync)
        {
            store.Queue.Add(item);
        }
    }

    /// <summary>Same semantics as the SQL implementation: the check and the claim happen atomically (under the lock).</summary>
    public Task<IReadOnlyList<QueueClaim>> ClaimBatchAsync(string workerId, int batchSize, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var token = Guid.NewGuid();
        lock (store.Sync)
        {
            var claimed = store.Queue.Where(q => q.IsClaimable(now)).OrderBy(q => q.AvailableAtUtc).Take(batchSize).ToList();
            claimed.ForEach(q => q.Claim(workerId, token, now.Add(leaseDuration), now));
            return Task.FromResult<IReadOnlyList<QueueClaim>>(claimed.Select(q => new QueueClaim(q.Id, q.EmailMessageId, token)).ToList());
        }
    }

    public Task<EmailQueueItem?> GetByMessageIdAsync(Guid messageId, CancellationToken cancellationToken) =>
        Task.FromResult(store.Read(s => s.Queue.SingleOrDefault(q => q.EmailMessageId == messageId)));

    public Task<IReadOnlyList<EmailQueueItem>> GetExpiredLeasesAsync(DateTime nowUtc, int maxItems, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EmailQueueItem>>(store.Read(s => s.Queue
            .Where(q => q.Status == QueueItemStatus.Processing && q.LeaseExpiresAtUtc <= nowUtc).Take(maxItems).ToList()));
}

internal sealed class InMemoryDeadLetterRepository(InMemoryStore store) : IDeadLetterRepository
{
    public void Add(DeadLetterMessage deadLetter)
    {
        lock (store.Sync)
        {
            store.DeadLetters.Add(deadLetter);
        }
    }

    public Task<DeadLetterMessage?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(store.Read(s => s.DeadLetters.SingleOrDefault(d => d.Id == id)));

    public Task<DeadLetterMessage?> GetActiveByMessageIdAsync(Guid messageId, CancellationToken cancellationToken) =>
        Task.FromResult(store.Read(s => s.DeadLetters.SingleOrDefault(d => d.EmailMessageId == messageId && !d.IsRequeued)));
}

internal sealed class InMemoryAuditRepository(InMemoryStore store) : IAuditLogRepository
{
    public void Add(EmailAuditLog entry)
    {
        lock (store.Sync)
        {
            store.AuditLogs.Add(entry);
        }
    }
}

internal sealed class InMemoryReadQueries(InMemoryStore store) : IEmailReadQueries
{
    public Task<IReadOnlyList<SmtpEngine.Application.Queries.DeliveryAttemptDto>> GetAttemptsAsync(Guid messageId, bool includeTranscript, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SmtpEngine.Application.Queries.DeliveryAttemptDto>>(store.Read(s => s.Messages.Single(m => m.Id == messageId).Attempts
            .Select(a => new SmtpEngine.Application.Queries.DeliveryAttemptDto(a.Id, a.AttemptNumber, a.WorkerId, a.StartedAtUtc, a.CompletedAtUtc, a.DurationMilliseconds,
                a.Outcome, a.ErrorCategory, a.SmtpCode, a.EnhancedStatusCode, a.SmtpResponse, a.ErrorMessage, a.CommitPointReached, includeTranscript ? a.Transcript : null))
            .ToList()));

    public Task<SmtpEngine.Application.Queries.PagedResult<SmtpEngine.Application.Queries.EmailSummaryDto>> SearchMessagesAsync(SmtpEngine.Application.Queries.EmailSearchFilter filter, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Covered by the EF Core implementation tests.");

    public Task<SmtpEngine.Application.Queries.PagedResult<SmtpEngine.Application.Queries.DeadLetterDto>> SearchDeadLettersAsync(SmtpEngine.Application.Queries.DeadLetterFilter filter, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Covered by the EF Core implementation tests.");

    public Task<SmtpEngine.Application.Queries.PagedResult<SmtpEngine.Application.Queries.AuditLogDto>> SearchAuditLogsAsync(SmtpEngine.Application.Queries.AuditLogFilter filter, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Covered by the EF Core implementation tests.");
}
