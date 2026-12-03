using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using SmtpEngine.API.Security;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Common;
using SmtpEngine.Domain.Exceptions;
using SmtpEngine.Persistence;

namespace SmtpEngine.API.Infrastructure;

/// <summary>The authenticated API client is the actor recorded in the audit trail.</summary>
public sealed class HttpActorContext : IActorContext
{
    private const string AnonymousActor = "anonymous";
    private const string ActorPrefix = "api:";

    private readonly IHttpContextAccessor _accessor;

    public HttpActorContext(IHttpContextAccessor accessor)
    {
        _accessor = accessor;
    }

    public string ActorName => _accessor.HttpContext?.User.Identity?.Name is { Length: > 0 } name ? ActorPrefix + name : AnonymousActor;
}

/// <summary>Maps exceptions to RFC 7807 problem details. Internal details (stack traces, crypto errors) never leak.</summary>
public sealed class ApiExceptionHandler : IExceptionHandler
{
    private const string ErrorsKey = "errors";
    private readonly IProblemDetailsService _problemDetails;
    private readonly ILogger<ApiExceptionHandler> _logger;

    public ApiExceptionHandler(IProblemDetailsService problemDetails, ILogger<ApiExceptionHandler> logger)
    {
        _problemDetails = problemDetails;
        _logger = logger;
    }

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, title, detail) = exception switch
        {
            RequestValidationException => (StatusCodes.Status400BadRequest, "Invalid request", "One or more validation errors occurred."),
            InvalidStateException => (StatusCodes.Status409Conflict, "Operation not allowed in the current state", exception.Message),
            DomainException => (StatusCodes.Status400BadRequest, "Invalid request", exception.Message),
            NotFoundException => (StatusCodes.Status404NotFound, "Not found", exception.Message),
            ConflictException => (StatusCodes.Status409Conflict, "Conflict", exception.Message),
            CryptographicException => (StatusCodes.Status500InternalServerError, "Credential error", "A stored credential could not be decrypted. Check the encryption key configuration."),
            _ => (StatusCodes.Status500InternalServerError, "Unexpected error", "An unexpected error occurred.")
        };

        // The framework's own middleware logging is turned off (appsettings) so expected 4xx results are not reported as errors.
        if (status >= StatusCodes.Status500InternalServerError)
        {
            _logger.LogError(exception, "Unhandled exception for {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);
        }
        else
        {
            _logger.LogWarning("{Method} {Path} → {Status} {Title}: {Detail}", httpContext.Request.Method, httpContext.Request.Path, status, title, exception.Message);
        }

        var problem = new ProblemDetails { Status = status, Title = title, Detail = detail, Instance = httpContext.Request.Path };
        if (exception is RequestValidationException validation)
        {
            problem.Extensions[ErrorsKey] = validation.Errors;
        }

        httpContext.Response.StatusCode = status;
        return await _problemDetails.TryWriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = problem, Exception = exception });
    }
}

public sealed class DatabaseHealthCheck : IHealthCheck
{
    private readonly SmtpEngineDbContext _db;

    public DatabaseHealthCheck(SmtpEngineDbContext db)
    {
        _db = db;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await _db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("The database is not reachable.");
}

/// <summary>Section "SmtpEngine:Api:RateLimit": request throttling for the submission endpoints, per API client.</summary>
public sealed class ApiRateLimitOptions
{
    public const string SectionName = "SmtpEngine:Api:RateLimit";
    public const string SendPolicy = "send";

    public int PermitLimit { get; set; } = 120;

    public int WindowSeconds { get; set; } = 60;
}

public static class ApiServiceCollectionExtensions
{
    public static IServiceCollection AddApiSecurity(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddAuthentication(ApiKeyAuthenticationOptions.SchemeName)
            .AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationOptions.SchemeName, options =>
                options.Clients = configuration.GetSection(ApiKeyAuthenticationOptions.SectionName).Get<List<ApiKeyClient>>() ?? []);

        services.AddAuthorizationBuilder()
            .AddPolicy(ApiPolicies.Send, p => p.RequireRole(ApiRoles.Sender, ApiRoles.Admin))
            .AddPolicy(ApiPolicies.Manage, p => p.RequireRole(ApiRoles.Admin))
            .AddPolicy(ApiPolicies.Monitor, p => p.RequireRole(ApiRoles.Monitor, ApiRoles.Admin));

        var rateLimit = configuration.GetSection(ApiRateLimitOptions.SectionName).Get<ApiRateLimitOptions>() ?? new ApiRateLimitOptions();
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(ApiRateLimitOptions.SendPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.Identity?.Name ?? context.Connection.RemoteIpAddress?.ToString() ?? string.Empty,
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = rateLimit.PermitLimit,
                    Window = TimeSpan.FromSeconds(rateLimit.WindowSeconds),
                    QueueLimit = 0
                }));
        });

        return services;
    }
}
