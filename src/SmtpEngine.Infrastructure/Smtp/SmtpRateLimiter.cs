using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using SmtpEngine.Application.Abstractions;

namespace SmtpEngine.Infrastructure.Smtp;

/// <summary>
/// Per-configuration sliding-window limiter (messages per minute). Callers wait for a permit instead of failing,
/// so throttling slows delivery down rather than producing errors. Protects providers' sending quotas
/// (e.g. Gmail / Microsoft 365) and internal relays.
/// </summary>
public sealed class SmtpRateLimiter : ISmtpRateLimiter, IAsyncDisposable
{
    private const int SegmentsPerWindow = 6;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<Guid, LimiterEntry> _limiters = new();

    public async ValueTask<IDisposable> AcquireAsync(Guid configurationId, int messagesPerMinute, CancellationToken cancellationToken)
    {
        var entry = _limiters.AddOrUpdate(
            configurationId,
            _ => Create(messagesPerMinute),
            (_, existing) => existing.PermitLimit == messagesPerMinute ? existing : Replace(existing, messagesPerMinute));

        var lease = await entry.Limiter.AcquireAsync(1, cancellationToken);
        if (!lease.IsAcquired)
        {
            lease.Dispose();
            throw new InvalidOperationException($"Rate limiter for configuration {configurationId} rejected the request.");
        }

        return lease;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var entry in _limiters.Values)
        {
            await entry.Limiter.DisposeAsync();
        }
    }

    private static LimiterEntry Create(int permitLimit) => new(
        permitLimit,
        new SlidingWindowRateLimiter(new SlidingWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = Window,
            SegmentsPerWindow = SegmentsPerWindow,
            QueueLimit = int.MaxValue,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            AutoReplenishment = true
        }));

    private static LimiterEntry Replace(LimiterEntry existing, int permitLimit)
    {
        _ = existing.Limiter.DisposeAsync();
        return Create(permitLimit);
    }

    private sealed record LimiterEntry(int PermitLimit, RateLimiter Limiter);
}
