using SmtpEngine.Domain.Enums;

namespace SmtpEngine.Application.Queries;

public static class Paging
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 500;

    public static int NormalizePage(int page) => page < 1 ? 1 : page;

    public static int NormalizePageSize(int pageSize) => pageSize switch
    {
        < 1 => DefaultPageSize,
        > MaxPageSize => MaxPageSize,
        _ => pageSize
    };
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

/// <summary>Filters shared by monitoring endpoints: date range, configuration, status, recipient.</summary>
public record MonitoringFilter
{
    public DateTime? FromUtc { get; init; }
    public DateTime? ToUtc { get; init; }
    public Guid? SmtpConfigurationId { get; init; }
    public EmailStatus? Status { get; init; }
    public string? Recipient { get; init; }
}

public sealed record EmailSearchFilter : MonitoringFilter
{
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = Paging.DefaultPageSize;
}

public sealed record DeadLetterFilter
{
    public DateTime? FromUtc { get; init; }
    public DateTime? ToUtc { get; init; }
    public Guid? SmtpConfigurationId { get; init; }
    public bool IncludeRequeued { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = Paging.DefaultPageSize;
}

public sealed record AuditLogFilter
{
    public DateTime? FromUtc { get; init; }
    public DateTime? ToUtc { get; init; }
    public AuditAction? Action { get; init; }
    public Guid? EntityId { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = Paging.DefaultPageSize;
}

public sealed record EmailSummaryDto(
    Guid Id,
    Guid SmtpConfigurationId,
    string FromAddress,
    string Subject,
    EmailStatus Status,
    int AttemptCount,
    int? LastSmtpCode,
    SmtpErrorCategory LastErrorCategory,
    string? LastError,
    DateTime CreatedAtUtc,
    DateTime? AcceptedAtUtc,
    DateTime? NextAttemptAtUtc,
    IReadOnlyList<string> Recipients);

public sealed record DeliveryAttemptDto(
    Guid Id,
    int AttemptNumber,
    string WorkerId,
    DateTime StartedAtUtc,
    DateTime? CompletedAtUtc,
    long? DurationMilliseconds,
    DeliveryOutcome? Outcome,
    SmtpErrorCategory ErrorCategory,
    int? SmtpCode,
    string? EnhancedStatusCode,
    string? SmtpResponse,
    string? ErrorMessage,
    bool CommitPointReached,
    string? Transcript);

public sealed record DeadLetterDto(
    Guid Id,
    Guid EmailMessageId,
    Guid SmtpConfigurationId,
    string Reason,
    SmtpErrorCategory ErrorCategory,
    int? LastSmtpCode,
    int AttemptCount,
    DateTime DeadLetteredAtUtc,
    DateTime? RequeuedAtUtc,
    string? RequeuedBy);

public sealed record AuditLogDto(Guid Id, AuditAction Action, string EntityType, Guid EntityId, string Actor, string? Details, DateTime OccurredAtUtc);

public sealed record DeliveryStatisticsDto
{
    public int TotalMessages { get; init; }
    public int Queued { get; init; }
    public int Processing { get; init; }
    public int PendingRetries { get; init; }
    public int Accepted { get; init; }
    public int PartiallyAccepted { get; init; }
    public int Rejected { get; init; }
    public int Failed { get; init; }
    public int Unknown { get; init; }
    public int Cancelled { get; init; }
    public int DeadLettered { get; init; }
    public int ActiveDeadLetters { get; init; }
    public int TotalAttempts { get; init; }
    public double AverageAttemptDurationMilliseconds { get; init; }
    public int ConnectionFailures { get; init; }
    public int AuthenticationFailures { get; init; }
}

public sealed record ResponseCodeCountDto(int? SmtpCode, SmtpErrorCategory Category, int Count);

public sealed record ConfigurationHealthDto(
    Guid Id,
    string Name,
    string Host,
    int Port,
    bool IsEnabled,
    DateTime? LastValidatedAtUtc,
    bool? LastValidationSucceeded,
    string? LastValidationError,
    int AttemptsInPeriod,
    int ConnectionFailuresInPeriod,
    double AverageAttemptDurationMilliseconds,
    DateTime? LastAttemptAtUtc);
