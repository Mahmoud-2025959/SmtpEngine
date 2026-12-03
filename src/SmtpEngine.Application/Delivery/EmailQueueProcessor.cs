using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Common;
using SmtpEngine.Application.Options;

namespace SmtpEngine.Application.Delivery;

public interface IEmailQueueProcessor
{
    /// <summary>One worker cycle: recover abandoned leases, claim a batch, process it. Returns the number of messages claimed.</summary>
    Task<int> ProcessOnceAsync(string workerId, CancellationToken cancellationToken);
}

/// <summary>
/// Drives queue processing. Every message is handled in its own DI scope so parallel deliveries never share a DbContext.
/// Several worker loops / processes can run this concurrently: claiming is atomic in the database.
/// </summary>
public sealed class EmailQueueProcessor : IEmailQueueProcessor
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly QueueOptions _options;
    private readonly ILogger<EmailQueueProcessor> _logger;

    public EmailQueueProcessor(IServiceScopeFactory scopeFactory, IOptions<QueueOptions> options, ILogger<EmailQueueProcessor> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<int> ProcessOnceAsync(string workerId, CancellationToken cancellationToken)
    {
        await RecoverAbandonedLeasesAsync(cancellationToken);

        IReadOnlyList<QueueClaim> claims;
        await using (var scope = _scopeFactory.CreateAsyncScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<IEmailQueue>();
            claims = await queue.ClaimBatchAsync(workerId, _options.BatchSize, TimeSpan.FromSeconds(_options.LeaseDurationSeconds), cancellationToken);
        }

        if (claims.Count == 0)
        {
            return 0;
        }

        _logger.LogDebug("{WorkerId} claimed {Count} message(s).", workerId, claims.Count);
        var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = _options.MaxParallelism, CancellationToken = CancellationToken.None };
        await Parallel.ForEachAsync(claims, parallelOptions, async (claim, _) => await HandleSafelyAsync(claim, workerId, cancellationToken));
        return claims.Count;
    }

    private async Task HandleSafelyAsync(QueueClaim claim, string workerId, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<IMessageDeliveryHandler>();
            await handler.HandleAsync(claim, workerId, cancellationToken);
        }
        catch (ConflictException ex)
        {
            _logger.LogWarning(ex, "Concurrent modification while processing message {MessageId}; the lease will be recovered.", claim.MessageId);
        }
        catch (Exception ex)
        {
            // The lease expires and the recovery step decides (based on the persisted commit point) whether a retry is safe.
            _logger.LogError(ex, "Unexpected error while processing message {MessageId}.", claim.MessageId);
        }
    }

    private async Task RecoverAbandonedLeasesAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var recovery = scope.ServiceProvider.GetRequiredService<ILeaseRecoveryService>();
        var recovered = await recovery.RecoverAsync(cancellationToken);
        if (recovered > 0)
        {
            _logger.LogWarning("Recovered {Count} abandoned queue lease(s).", recovered);
        }
    }
}
