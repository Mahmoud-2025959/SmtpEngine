using SmtpEngine.Application.Queries;
using SmtpEngine.Domain.Entities;

namespace SmtpEngine.Application.Abstractions;

public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}

public interface ISmtpConfigurationRepository
{
    Task<SmtpConfiguration?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<SmtpConfiguration?> GetByNameAsync(string name, CancellationToken cancellationToken);

    Task<IReadOnlyList<SmtpConfiguration>> ListAsync(CancellationToken cancellationToken);

    Task<bool> NameExistsAsync(string name, Guid? excludingId, CancellationToken cancellationToken);

    void Add(SmtpConfiguration configuration);
}

/// <summary>Write side for messages and their delivery history (attempts, recipients, attachments).</summary>
public interface IEmailDeliveryRepository
{
    Task<EmailMessage?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<EmailMessage?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken);

    void Add(EmailMessage message);
}

/// <summary>Persistent queue. Claiming is atomic so that two workers can never hold the same item.</summary>
public interface IEmailQueue
{
    void Enqueue(EmailQueueItem item);

    Task<IReadOnlyList<QueueClaim>> ClaimBatchAsync(string workerId, int batchSize, TimeSpan leaseDuration, CancellationToken cancellationToken);

    Task<EmailQueueItem?> GetByMessageIdAsync(Guid messageId, CancellationToken cancellationToken);

    Task<IReadOnlyList<EmailQueueItem>> GetExpiredLeasesAsync(DateTime nowUtc, int maxItems, CancellationToken cancellationToken);
}

public sealed record QueueClaim(Guid QueueItemId, Guid MessageId, Guid LeaseToken);

public interface IDeadLetterRepository
{
    void Add(DeadLetterMessage deadLetter);

    Task<DeadLetterMessage?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<DeadLetterMessage?> GetActiveByMessageIdAsync(Guid messageId, CancellationToken cancellationToken);
}

public interface IAuditLogRepository
{
    void Add(EmailAuditLog entry);
}

/// <summary>Read side used by the monitoring / reporting endpoints (no tracking, projections only).</summary>
public interface IEmailReadQueries
{
    Task<PagedResult<EmailSummaryDto>> SearchMessagesAsync(EmailSearchFilter filter, CancellationToken cancellationToken);

    Task<PagedResult<DeadLetterDto>> SearchDeadLettersAsync(DeadLetterFilter filter, CancellationToken cancellationToken);

    Task<PagedResult<AuditLogDto>> SearchAuditLogsAsync(AuditLogFilter filter, CancellationToken cancellationToken);

    Task<IReadOnlyList<DeliveryAttemptDto>> GetAttemptsAsync(Guid messageId, bool includeTranscript, CancellationToken cancellationToken);
}

public interface IMonitoringQueries
{
    Task<DeliveryStatisticsDto> GetStatisticsAsync(MonitoringFilter filter, CancellationToken cancellationToken);

    Task<IReadOnlyList<ResponseCodeCountDto>> GetResponseCodeBreakdownAsync(MonitoringFilter filter, CancellationToken cancellationToken);

    Task<IReadOnlyList<ConfigurationHealthDto>> GetConfigurationHealthAsync(MonitoringFilter filter, CancellationToken cancellationToken);
}
