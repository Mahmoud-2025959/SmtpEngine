using Microsoft.AspNetCore.Mvc;
using SmtpEngine.API.Security;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Configurations;
using SmtpEngine.Application.Emails;
using SmtpEngine.Application.Queries;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Infrastructure.Smtp.Client;

namespace SmtpEngine.API.Endpoints;

public sealed record ChangePasswordRequest(string Password);

public static class SmtpConfigurationEndpoints
{
    private const string Route = "/api/smtp-configurations";

    public static IEndpointRouteBuilder MapSmtpConfigurationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Route).WithTags("SMTP configurations").RequireAuthorization(ApiPolicies.Manage);

        group.MapGet("/", async (ISmtpConfigurationService service, CancellationToken ct) => Results.Ok(await service.ListAsync(ct)))
            .WithSummary("All configurations. Passwords are never returned (only HasPassword).");
        group.MapGet("/{id:guid}", async (Guid id, ISmtpConfigurationService service, CancellationToken ct) => Results.Ok(await service.GetAsync(id, ct)));
        group.MapPost("/", async (SmtpConfigurationRequest request, ISmtpConfigurationService service, CancellationToken ct) =>
            {
                var created = await service.CreateAsync(request, ct);
                return Results.Created($"{Route}/{created.Id}", created);
            })
            .WithSummary("Create a configuration. The password is encrypted with AES-256-GCM before it is stored.");
        group.MapPut("/{id:guid}", async (Guid id, SmtpConfigurationRequest request, ISmtpConfigurationService service, CancellationToken ct) =>
                Results.Ok(await service.UpdateAsync(id, request, ct)))
            .WithSummary("Update settings. Omit Password to keep the current one.");
        group.MapPut("/{id:guid}/password", async (Guid id, ChangePasswordRequest request, ISmtpConfigurationService service, CancellationToken ct) =>
            {
                await service.ChangePasswordAsync(id, request.Password, ct);
                return Results.NoContent();
            });
        group.MapPost("/{id:guid}/enable", async (Guid id, ISmtpConfigurationService service, CancellationToken ct) => Results.Ok(await service.SetEnabledAsync(id, true, ct)));
        group.MapPost("/{id:guid}/disable", async (Guid id, ISmtpConfigurationService service, CancellationToken ct) => Results.Ok(await service.SetEnabledAsync(id, false, ct)));
        group.MapPost("/{id:guid}/validate", async (Guid id, IEmailDeliveryService service, CancellationToken ct) =>
                Results.Ok(await service.ValidateSmtpConfigurationAsync(id, ct)))
            .WithSummary("Connect, EHLO, STARTTLS, AUTH, QUIT – returns the capabilities and the redacted transcript.");
        return app;
    }
}

public static class DeadLetterEndpoints
{
    public static IEndpointRouteBuilder MapDeadLetterEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/dead-letters").WithTags("Dead letter queue").RequireAuthorization(ApiPolicies.Manage);

        group.MapGet("/", async (
            [FromQuery] DateTime? fromUtc,
            [FromQuery] DateTime? toUtc,
            [FromQuery] Guid? smtpConfigurationId,
            [FromQuery] bool? includeRequeued,
            [FromQuery] int? page,
            [FromQuery] int? pageSize,
            IEmailReadQueries queries,
            CancellationToken ct) =>
            Results.Ok(await queries.SearchDeadLettersAsync(
                new DeadLetterFilter
                {
                    FromUtc = fromUtc,
                    ToUtc = toUtc,
                    SmtpConfigurationId = smtpConfigurationId,
                    IncludeRequeued = includeRequeued ?? false,
                    Page = page ?? 1,
                    PageSize = pageSize ?? Paging.DefaultPageSize
                },
                ct)));

        group.MapPost("/{id:guid}/requeue", async (Guid id, IEmailOperationsService operations, CancellationToken ct) =>
                Results.Ok(await operations.RequeueDeadLetterAsync(id, ct)))
            .WithSummary("Put a dead-lettered message back in the queue for another delivery attempt.");
        return app;
    }
}

public static class MonitoringEndpoints
{
    public static IEndpointRouteBuilder MapMonitoringEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/monitoring").WithTags("Monitoring").RequireAuthorization(ApiPolicies.Monitor);

        group.MapGet("/summary", async ([AsParameters] MonitoringQuery query, IMonitoringQueries queries, CancellationToken ct) =>
                Results.Ok(await queries.GetStatisticsAsync(query.ToFilter(), ct)))
            .WithSummary("Queued, accepted, failed, pending retries, dead letters, attempts, average SMTP time, connection failures.");
        group.MapGet("/response-codes", async ([AsParameters] MonitoringQuery query, IMonitoringQueries queries, CancellationToken ct) =>
                Results.Ok(await queries.GetResponseCodeBreakdownAsync(query.ToFilter(), ct)))
            .WithSummary("SMTP response codes returned by servers, grouped with their error category.");
        group.MapGet("/configuration-health", async ([AsParameters] MonitoringQuery query, IMonitoringQueries queries, CancellationToken ct) =>
                Results.Ok(await queries.GetConfigurationHealthAsync(query.ToFilter(), ct)))
            .WithSummary("Last validation result and attempt statistics per SMTP configuration.");
        group.MapGet("/connection-pool", (ISmtpConnectionPool pool) => Results.Ok(pool.GetStatistics()))
            .WithSummary("Connections opened / reused / discarded and idle connections in this process.");
        return app;
    }
}

public sealed record MonitoringQuery(DateTime? FromUtc, DateTime? ToUtc, Guid? SmtpConfigurationId, EmailStatus? Status, string? Recipient)
{
    public MonitoringFilter ToFilter() => new()
    {
        FromUtc = FromUtc,
        ToUtc = ToUtc,
        SmtpConfigurationId = SmtpConfigurationId,
        Status = Status,
        Recipient = Recipient
    };
}

public static class AuditEndpoints
{
    public static IEndpointRouteBuilder MapAuditEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/audit-logs", async (
                [FromQuery] DateTime? fromUtc,
                [FromQuery] DateTime? toUtc,
                [FromQuery] AuditAction? action,
                [FromQuery] Guid? entityId,
                [FromQuery] int? page,
                [FromQuery] int? pageSize,
                IEmailReadQueries queries,
                CancellationToken ct) =>
                Results.Ok(await queries.SearchAuditLogsAsync(
                    new AuditLogFilter { FromUtc = fromUtc, ToUtc = toUtc, Action = action, EntityId = entityId, Page = page ?? 1, PageSize = pageSize ?? Paging.DefaultPageSize },
                    ct)))
            .WithTags("Audit")
            .RequireAuthorization(ApiPolicies.Manage);
        return app;
    }
}
