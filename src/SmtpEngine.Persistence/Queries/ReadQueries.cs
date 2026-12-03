using Microsoft.EntityFrameworkCore;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Queries;
using SmtpEngine.Domain.Entities;
using SmtpEngine.Domain.Enums;

namespace SmtpEngine.Persistence.Queries;

/// <summary>No-tracking projections for listing / monitoring. Filters: date range, configuration, status, recipient.</summary>
internal sealed class EmailReadQueries : IEmailReadQueries, IMonitoringQueries
{
    private readonly SmtpEngineDbContext _db;

    public EmailReadQueries(SmtpEngineDbContext db)
    {
        _db = db;
    }

    public async Task<PagedResult<EmailSummaryDto>> SearchMessagesAsync(EmailSearchFilter filter, CancellationToken cancellationToken)
    {
        var page = Paging.NormalizePage(filter.Page);
        var size = Paging.NormalizePageSize(filter.PageSize);
        var query = FilterMessages(filter);
        var total = await query.CountAsync(cancellationToken);

        var rows = await query
            .OrderByDescending(m => m.CreatedAtUtc)
            .Skip((page - 1) * size)
            .Take(size)
            .Select(m => new
            {
                m.Id,
                m.SmtpConfigurationId,
                m.FromAddress,
                m.Subject,
                m.Status,
                Attempts = m.Attempts.Count,
                m.LastSmtpCode,
                m.LastErrorCategory,
                m.LastError,
                m.CreatedAtUtc,
                m.AcceptedAtUtc,
                NextAttempt = _db.EmailQueue.Where(q => q.EmailMessageId == m.Id && q.Status == QueueItemStatus.Pending).Select(q => (DateTime?)q.AvailableAtUtc).FirstOrDefault(),
                Recipients = m.Recipients.Select(r => r.Address).ToList()
            })
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        var items = rows.Select(r => new EmailSummaryDto(r.Id, r.SmtpConfigurationId, r.FromAddress, r.Subject, r.Status, r.Attempts, r.LastSmtpCode,
            r.LastErrorCategory, r.LastError, r.CreatedAtUtc, r.AcceptedAtUtc, r.NextAttempt, r.Recipients)).ToList();
        return new PagedResult<EmailSummaryDto>(items, page, size, total);
    }

    public async Task<PagedResult<DeadLetterDto>> SearchDeadLettersAsync(DeadLetterFilter filter, CancellationToken cancellationToken)
    {
        var page = Paging.NormalizePage(filter.Page);
        var size = Paging.NormalizePageSize(filter.PageSize);
        var query = _db.DeadLetterMessages.AsNoTracking();
        if (!filter.IncludeRequeued)
        {
            query = query.Where(d => d.RequeuedAtUtc == null);
        }

        if (filter.FromUtc is { } from)
        {
            query = query.Where(d => d.DeadLetteredAtUtc >= from);
        }

        if (filter.ToUtc is { } to)
        {
            query = query.Where(d => d.DeadLetteredAtUtc < to);
        }

        if (filter.SmtpConfigurationId is { } configurationId)
        {
            query = query.Where(d => d.SmtpConfigurationId == configurationId);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(d => d.DeadLetteredAtUtc).Skip((page - 1) * size).Take(size)
            .Select(d => new DeadLetterDto(d.Id, d.EmailMessageId, d.SmtpConfigurationId, d.Reason, d.ErrorCategory, d.LastSmtpCode, d.AttemptCount, d.DeadLetteredAtUtc, d.RequeuedAtUtc, d.RequeuedBy))
            .ToListAsync(cancellationToken);
        return new PagedResult<DeadLetterDto>(items, page, size, total);
    }

    public async Task<PagedResult<AuditLogDto>> SearchAuditLogsAsync(AuditLogFilter filter, CancellationToken cancellationToken)
    {
        var page = Paging.NormalizePage(filter.Page);
        var size = Paging.NormalizePageSize(filter.PageSize);
        var query = _db.EmailAuditLogs.AsNoTracking();
        if (filter.FromUtc is { } from)
        {
            query = query.Where(a => a.OccurredAtUtc >= from);
        }

        if (filter.ToUtc is { } to)
        {
            query = query.Where(a => a.OccurredAtUtc < to);
        }

        if (filter.Action is { } action)
        {
            query = query.Where(a => a.Action == action);
        }

        if (filter.EntityId is { } entityId)
        {
            query = query.Where(a => a.EntityId == entityId);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(a => a.OccurredAtUtc).Skip((page - 1) * size).Take(size)
            .Select(a => new AuditLogDto(a.Id, a.Action, a.EntityType, a.EntityId, a.Actor, a.Details, a.OccurredAtUtc))
            .ToListAsync(cancellationToken);
        return new PagedResult<AuditLogDto>(items, page, size, total);
    }

    public async Task<IReadOnlyList<DeliveryAttemptDto>> GetAttemptsAsync(Guid messageId, bool includeTranscript, CancellationToken cancellationToken) =>
        await _db.EmailDeliveryAttempts.AsNoTracking()
            .Where(a => a.EmailMessageId == messageId)
            .OrderBy(a => a.AttemptNumber)
            .Select(a => new DeliveryAttemptDto(
                a.Id, a.AttemptNumber, a.WorkerId, a.StartedAtUtc, a.CompletedAtUtc, a.DurationMilliseconds, a.Outcome, a.ErrorCategory,
                a.SmtpCode, a.EnhancedStatusCode, a.SmtpResponse, a.ErrorMessage, a.CommitPointReachedAtUtc != null, includeTranscript ? a.Transcript : null))
            .ToListAsync(cancellationToken);

    public async Task<DeliveryStatisticsDto> GetStatisticsAsync(MonitoringFilter filter, CancellationToken cancellationToken)
    {
        var byStatus = await FilterMessages(filter)
            .GroupBy(m => m.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, cancellationToken);

        var attempts = FilterAttempts(filter);
        var totalAttempts = await attempts.CountAsync(cancellationToken);
        var averageDuration = await attempts.Where(a => a.DurationMilliseconds != null).Select(a => (double?)a.DurationMilliseconds).AverageAsync(cancellationToken) ?? 0;
        var connectionFailures = await attempts.CountAsync(a => a.ErrorCategory == SmtpErrorCategory.Network, cancellationToken);
        var authenticationFailures = await attempts.CountAsync(a => a.ErrorCategory == SmtpErrorCategory.Authentication, cancellationToken);
        var activeDeadLetters = await _db.DeadLetterMessages.AsNoTracking()
            .Where(d => d.RequeuedAtUtc == null && (filter.SmtpConfigurationId == null || d.SmtpConfigurationId == filter.SmtpConfigurationId))
            .CountAsync(cancellationToken);

        int Count(EmailStatus status) => byStatus.TryGetValue(status, out var value) ? value : 0;
        return new DeliveryStatisticsDto
        {
            TotalMessages = byStatus.Values.Sum(),
            Queued = Count(EmailStatus.Queued),
            Processing = Count(EmailStatus.Processing),
            PendingRetries = Count(EmailStatus.RetryScheduled),
            Accepted = Count(EmailStatus.Accepted),
            PartiallyAccepted = Count(EmailStatus.PartiallyAccepted),
            Rejected = Count(EmailStatus.Rejected),
            Failed = Count(EmailStatus.Failed),
            Unknown = Count(EmailStatus.Unknown),
            Cancelled = Count(EmailStatus.Cancelled),
            DeadLettered = Count(EmailStatus.DeadLettered),
            ActiveDeadLetters = activeDeadLetters,
            TotalAttempts = totalAttempts,
            AverageAttemptDurationMilliseconds = Math.Round(averageDuration, 1),
            ConnectionFailures = connectionFailures,
            AuthenticationFailures = authenticationFailures
        };
    }

    public async Task<IReadOnlyList<ResponseCodeCountDto>> GetResponseCodeBreakdownAsync(MonitoringFilter filter, CancellationToken cancellationToken)
    {
        var rows = await FilterAttempts(filter)
            .Where(a => a.CompletedAtUtc != null)
            .GroupBy(a => new { a.SmtpCode, a.ErrorCategory })
            .Select(g => new { g.Key.SmtpCode, g.Key.ErrorCategory, Count = g.Count() })
            .OrderByDescending(r => r.Count)
            .ToListAsync(cancellationToken);
        return rows.Select(r => new ResponseCodeCountDto(r.SmtpCode, r.ErrorCategory, r.Count)).ToList();
    }

    public async Task<IReadOnlyList<ConfigurationHealthDto>> GetConfigurationHealthAsync(MonitoringFilter filter, CancellationToken cancellationToken)
    {
        var configurations = await _db.SmtpConfigurations.AsNoTracking()
            .Where(c => filter.SmtpConfigurationId == null || c.Id == filter.SmtpConfigurationId)
            .OrderBy(c => c.Name)
            .ToListAsync(cancellationToken);

        var stats = await FilterAttempts(filter with { SmtpConfigurationId = null })
            .GroupBy(a => a.SmtpConfigurationId)
            .Select(g => new
            {
                ConfigurationId = g.Key,
                Attempts = g.Count(),
                ConnectionFailures = g.Count(a => a.ErrorCategory == SmtpErrorCategory.Network),
                AverageDuration = g.Average(a => (double?)a.DurationMilliseconds),
                LastAttempt = g.Max(a => (DateTime?)a.StartedAtUtc)
            })
            .ToDictionaryAsync(s => s.ConfigurationId, cancellationToken);

        return configurations.Select(c =>
        {
            stats.TryGetValue(c.Id, out var s);
            return new ConfigurationHealthDto(c.Id, c.Name, c.Host, c.Port, c.IsEnabled, c.LastValidatedAtUtc, c.LastValidationSucceeded, c.LastValidationError,
                s?.Attempts ?? 0, s?.ConnectionFailures ?? 0, Math.Round(s?.AverageDuration ?? 0, 1), s?.LastAttempt);
        }).ToList();
    }

    private IQueryable<EmailMessage> FilterMessages(MonitoringFilter filter)
    {
        var query = _db.EmailMessages.AsNoTracking();
        if (filter.FromUtc is { } from)
        {
            query = query.Where(m => m.CreatedAtUtc >= from);
        }

        if (filter.ToUtc is { } to)
        {
            query = query.Where(m => m.CreatedAtUtc < to);
        }

        if (filter.SmtpConfigurationId is { } configurationId)
        {
            query = query.Where(m => m.SmtpConfigurationId == configurationId);
        }

        if (filter.Status is { } status)
        {
            query = query.Where(m => m.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(filter.Recipient))
        {
            var recipient = filter.Recipient.Trim().ToLowerInvariant();
            query = query.Where(m => m.Recipients.Any(r => r.Address.ToLower().Contains(recipient)));
        }

        return query;
    }

    private IQueryable<EmailDeliveryAttempt> FilterAttempts(MonitoringFilter filter)
    {
        var query = _db.EmailDeliveryAttempts.AsNoTracking();
        if (filter.FromUtc is { } from)
        {
            query = query.Where(a => a.StartedAtUtc >= from);
        }

        if (filter.ToUtc is { } to)
        {
            query = query.Where(a => a.StartedAtUtc < to);
        }

        if (filter.SmtpConfigurationId is { } configurationId)
        {
            query = query.Where(a => a.SmtpConfigurationId == configurationId);
        }

        if (filter.Status is not null || !string.IsNullOrWhiteSpace(filter.Recipient))
        {
            var messageIds = FilterMessages(filter with { FromUtc = null, ToUtc = null }).Select(m => m.Id);
            query = query.Where(a => messageIds.Contains(a.EmailMessageId));
        }

        return query;
    }
}
