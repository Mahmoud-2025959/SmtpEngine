using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Delivery;
using SmtpEngine.Application.Options;
using SmtpEngine.Infrastructure.Smtp.Client;

namespace SmtpEngine.Worker;

/// <summary>
/// Hosts N independent worker loops. Each loop: process one batch; if nothing was due, sleep for the polling
/// interval (with jitter so many workers do not poll in lock-step). Scheduled retries are just queue rows with
/// a future AvailableAtUtc, so they are picked up by the very same loop once they become due.
/// </summary>
public sealed class QueueWorkerService : BackgroundService
{
    private const double PollJitterFraction = 0.25;
    private const double JitterCenter = 0.5;
    private const double JitterSpan = 2.0;

    private static readonly TimeSpan PoolStatisticsInterval = TimeSpan.FromSeconds(10);

    private readonly IEmailQueueProcessor _processor;
    private readonly ISmtpConnectionPool _pool;
    private readonly QueueOptions _options;
    private readonly WorkerIdentity _identity;
    private readonly ILogger<QueueWorkerService> _logger;

    public QueueWorkerService(IEmailQueueProcessor processor, ISmtpConnectionPool pool, IOptions<QueueOptions> options, WorkerIdentity identity, ILogger<QueueWorkerService> logger)
    {
        _processor = processor;
        _pool = pool;
        _options = options.Value;
        _identity = identity;
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Starting {Count} worker loop(s) as {Worker}; batch size {Batch}, parallelism {Parallelism}.",
            _options.WorkerCount, _identity.Name, _options.BatchSize, _options.MaxParallelism);
        var loops = Enumerable.Range(1, _options.WorkerCount).Select(n => RunLoopAsync($"{_identity.Name}#{n}", stoppingToken)).ToList();
        loops.Add(ReportPoolStatisticsAsync(stoppingToken));
        return Task.WhenAll(loops);
    }

    /// <summary>The connection pool lives in the worker process, so its statistics are reported here.</summary>
    private async Task ReportPoolStatisticsAsync(CancellationToken stoppingToken)
    {
        PoolStatistics? last = null;
        using var timer = new PeriodicTimer(PoolStatisticsInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var current = _pool.GetStatistics();
                if (current != last)
                {
                    _logger.LogInformation(
                        "SMTP connection pool: opened {Opened}, reused {Reused}, discarded {Discarded}, idle {Idle} across {Configurations} configuration(s).",
                        current.ConnectionsOpened, current.ConnectionsReused, current.ConnectionsDiscarded, current.IdleConnections, current.Configurations);
                    last = current;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    private async Task RunLoopAsync(string workerId, CancellationToken stoppingToken)
    {
        var pollingInterval = TimeSpan.FromSeconds(_options.PollingIntervalSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            int claimed;
            try
            {
                claimed = await _processor.ProcessOnceAsync(workerId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Worker loop {WorkerId} failed; backing off.", workerId);
                claimed = 0;
            }

            if (claimed == 0)
            {
                var jitter = 1 + ((Random.Shared.NextDouble() - JitterCenter) * JitterSpan * PollJitterFraction);
                try
                {
                    await Task.Delay(pollingInterval * jitter, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        _logger.LogInformation("Worker loop {WorkerId} stopped.", workerId);
    }
}

/// <summary>Stable, unique name of this worker process: machine, process id and a short random suffix.</summary>
public sealed class WorkerIdentity : IActorContext
{
    private const int SuffixLength = 6;

    public WorkerIdentity()
    {
        Name = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid().ToString("N")[..SuffixLength]}";
    }

    public string Name { get; }

    public string ActorName => "worker:" + Name;
}
