using Microsoft.AspNetCore.Mvc;
using SmtpEngine.API.Infrastructure;
using SmtpEngine.API.Security;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Emails;
using SmtpEngine.Application.Queries;
using SmtpEngine.Domain.Enums;

namespace SmtpEngine.API.Endpoints;

public static class EmailEndpoints
{
    private const string Route = "/api/emails";
    private const string Tag = "Emails";

    public static IEndpointRouteBuilder MapEmailEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Route).WithTags(Tag);

        group.MapPost("/", SendAsync)
            .RequireAuthorization(ApiPolicies.Send)
            .RequireRateLimiting(ApiRateLimitOptions.SendPolicy)
            .WithSummary("Validate, persist and queue one email. Delivery happens asynchronously in the worker.")
            .Produces<SubmissionResult>(StatusCodes.Status202Accepted)
            .ProducesValidationProblem();

        group.MapPost("/bulk", SendBulkAsync)
            .RequireAuthorization(ApiPolicies.Send)
            .RequireRateLimiting(ApiRateLimitOptions.SendPolicy)
            .WithSummary("Queue many emails; each one is validated independently.")
            .Produces<BulkSubmissionResult>(StatusCodes.Status202Accepted);

        group.MapGet("/{id:guid}", GetStatusAsync)
            .RequireAuthorization(ApiPolicies.Send)
            .WithSummary("Delivery status. 'Accepted' means the SMTP server took the message – not that it reached the inbox.");

        group.MapGet("/{id:guid}/attempts", GetAttemptsAsync)
            .RequireAuthorization(ApiPolicies.Manage)
            .WithSummary("Every delivery attempt, optionally with the redacted SMTP command/response transcript.");

        group.MapGet("/", SearchAsync)
            .RequireAuthorization(ApiPolicies.Monitor)
            .WithSummary("Search messages by date range, SMTP configuration, status and recipient.");

        group.MapPost("/{id:guid}/cancel", CancelAsync)
            .RequireAuthorization(ApiPolicies.Send)
            .WithSummary("Cancel a message that is still waiting in the queue (not possible while a worker is sending it).");

        group.MapPost("/{id:guid}/retry", RetryAsync)
            .RequireAuthorization(ApiPolicies.Manage)
            .WithSummary("Manually retry a Failed / Rejected / DeadLettered / Unknown message. Unknown requires acceptPossibleDuplicate=true.");

        return app;
    }

    private static async Task<IResult> SendAsync(SendEmailRequest request, IEmailDeliveryService service, CancellationToken cancellationToken)
    {
        var result = await service.SendEmailAsync(request, cancellationToken);
        return Results.Accepted($"{Route}/{result.MessageId}", result);
    }

    private static async Task<IResult> SendBulkAsync(List<SendEmailRequest> requests, IEmailDeliveryService service, CancellationToken cancellationToken) =>
        Results.Accepted(Route, await service.SendBulkAsync(requests, cancellationToken));

    private static async Task<IResult> GetStatusAsync(Guid id, IEmailDeliveryService service, CancellationToken cancellationToken) =>
        Results.Ok(await service.GetDeliveryStatusAsync(id, cancellationToken));

    private static async Task<IResult> GetAttemptsAsync(Guid id, [FromQuery] bool? includeTranscript, IEmailReadQueries queries, CancellationToken cancellationToken) =>
        Results.Ok(await queries.GetAttemptsAsync(id, includeTranscript ?? false, cancellationToken));

    private static async Task<IResult> SearchAsync(
        [FromQuery] DateTime? fromUtc,
        [FromQuery] DateTime? toUtc,
        [FromQuery] Guid? smtpConfigurationId,
        [FromQuery] EmailStatus? status,
        [FromQuery] string? recipient,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        IEmailReadQueries queries,
        CancellationToken cancellationToken)
    {
        var filter = new EmailSearchFilter
        {
            FromUtc = fromUtc,
            ToUtc = toUtc,
            SmtpConfigurationId = smtpConfigurationId,
            Status = status,
            Recipient = recipient,
            Page = page ?? 1,
            PageSize = pageSize ?? Paging.DefaultPageSize
        };
        return Results.Ok(await queries.SearchMessagesAsync(filter, cancellationToken));
    }

    private static async Task<IResult> CancelAsync(Guid id, IEmailOperationsService operations, CancellationToken cancellationToken) =>
        Results.Ok(await operations.CancelAsync(id, cancellationToken));

    private static async Task<IResult> RetryAsync(Guid id, [FromQuery] bool? acceptPossibleDuplicate, IEmailOperationsService operations, CancellationToken cancellationToken) =>
        Results.Ok(await operations.RetryAsync(id, acceptPossibleDuplicate ?? false, cancellationToken));
}
