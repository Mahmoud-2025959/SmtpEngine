using Microsoft.Extensions.Options;
using SmtpEngine.Application.Options;
using SmtpEngine.Domain.Enums;

namespace SmtpEngine.Application.Delivery;

public interface IRetryPolicy
{
    RetryDecision Decide(SmtpErrorCategory category, int attemptsSoFar);
}

public enum RetryAction
{
    /// <summary>Not a retryable failure: finalize (Rejected / Failed / Unknown).</summary>
    DoNotRetry = 0,
    Retry = 1,

    /// <summary>Retryable, but every attempt is used up: move to the dead letter queue.</summary>
    DeadLetter = 2
}

public sealed record RetryDecision(RetryAction Action, TimeSpan Delay)
{
    public static RetryDecision DoNotRetry { get; } = new(RetryAction.DoNotRetry, TimeSpan.Zero);

    public static RetryDecision DeadLetter { get; } = new(RetryAction.DeadLetter, TimeSpan.Zero);
}

/// <summary>
/// Exponential backoff with jitter: delay(n) = min(max, base · 2^(n-1)) · (1 ± jitter).
/// Only <see cref="SmtpErrorCategory.Transient"/> and <see cref="SmtpErrorCategory.Network"/> failures are retried.
/// </summary>
public sealed class ExponentialBackoffRetryPolicy : IRetryPolicy
{
    private const double BackoffBase = 2.0;
    private const double JitterSpan = 2.0;

    private readonly RetryOptions _options;
    private readonly Func<double> _random;

    public ExponentialBackoffRetryPolicy(IOptions<RetryOptions> options)
        : this(options.Value, Random.Shared.NextDouble)
    {
    }

    internal ExponentialBackoffRetryPolicy(RetryOptions options, Func<double> random)
    {
        _options = options;
        _random = random;
    }

    public RetryDecision Decide(SmtpErrorCategory category, int attemptsSoFar)
    {
        if (category is not (SmtpErrorCategory.Transient or SmtpErrorCategory.Network))
        {
            return RetryDecision.DoNotRetry;
        }

        if (attemptsSoFar >= _options.MaxAttempts)
        {
            return RetryDecision.DeadLetter;
        }

        return new RetryDecision(RetryAction.Retry, ComputeDelay(attemptsSoFar));
    }

    public TimeSpan ComputeDelay(int attemptsSoFar)
    {
        var exponent = Math.Max(0, attemptsSoFar - 1);
        var raw = _options.BaseDelaySeconds * Math.Pow(BackoffBase, exponent);
        var capped = Math.Min(raw, _options.MaxDelaySeconds);
        var jitter = 1 + (((_random() * JitterSpan) - 1) * _options.JitterFactor);
        return TimeSpan.FromSeconds(Math.Max(0, capped * jitter));
    }
}
