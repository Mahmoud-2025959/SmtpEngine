using SmtpEngine.Application.Delivery;
using SmtpEngine.Application.Options;
using SmtpEngine.Application.Smtp;
using SmtpEngine.Domain.Enums;
using Xunit;

namespace SmtpEngine.Tests.Delivery;

public sealed class ClassifierAndRetryTests
{
    private readonly SmtpErrorClassifier _classifier = new();

    [Theory]
    [InlineData(421, SmtpTransactionStage.MailFrom, SmtpErrorCategory.Transient)]
    [InlineData(450, SmtpTransactionStage.Completed, SmtpErrorCategory.Transient)]
    [InlineData(451, SmtpTransactionStage.Data, SmtpErrorCategory.Transient)]
    [InlineData(452, SmtpTransactionStage.Completed, SmtpErrorCategory.Transient)]
    [InlineData(454, SmtpTransactionStage.Authentication, SmtpErrorCategory.Transient)]
    [InlineData(500, SmtpTransactionStage.Ehlo, SmtpErrorCategory.Configuration)]
    [InlineData(501, SmtpTransactionStage.MailFrom, SmtpErrorCategory.Permanent)]
    [InlineData(530, SmtpTransactionStage.MailFrom, SmtpErrorCategory.Authentication)]
    [InlineData(535, SmtpTransactionStage.Authentication, SmtpErrorCategory.Authentication)]
    [InlineData(550, SmtpTransactionStage.RcptTo, SmtpErrorCategory.Permanent)]
    [InlineData(552, SmtpTransactionStage.Completed, SmtpErrorCategory.Permanent)]
    [InlineData(554, SmtpTransactionStage.Greeting, SmtpErrorCategory.Configuration)]
    [InlineData(554, SmtpTransactionStage.Completed, SmtpErrorCategory.Permanent)]
    public void ReplyCodes_AreClassifiedCentrally(int code, SmtpTransactionStage stage, SmtpErrorCategory expected)
    {
        var result = Failure(stage, SmtpFailureKind.UnexpectedReply, new SmtpReply(code, ["test"], null), commitPointReached: stage == SmtpTransactionStage.Completed);

        Assert.Equal(expected, _classifier.Classify(result).Category);
    }

    [Theory]
    [InlineData(SmtpFailureKind.Timeout, SmtpErrorCategory.Network)]
    [InlineData(SmtpFailureKind.ConnectionLost, SmtpErrorCategory.Network)]
    [InlineData(SmtpFailureKind.ConnectionRefused, SmtpErrorCategory.Network)]
    [InlineData(SmtpFailureKind.HostNotFound, SmtpErrorCategory.Network)]
    [InlineData(SmtpFailureKind.TlsCertificateInvalid, SmtpErrorCategory.Configuration)]
    [InlineData(SmtpFailureKind.TlsNotSupportedByServer, SmtpErrorCategory.Configuration)]
    [InlineData(SmtpFailureKind.AuthMechanismNotSupported, SmtpErrorCategory.Configuration)]
    [InlineData(SmtpFailureKind.InsecureAuthenticationRefused, SmtpErrorCategory.Configuration)]
    [InlineData(SmtpFailureKind.MessageTooLarge, SmtpErrorCategory.Permanent)]
    public void TransportFailures_BeforeCommitPoint_AreClassified(SmtpFailureKind kind, SmtpErrorCategory expected)
    {
        Assert.Equal(expected, _classifier.Classify(Failure(SmtpTransactionStage.RcptTo, kind, null, false)).Category);
    }

    [Theory]
    [InlineData(SmtpFailureKind.Timeout)]
    [InlineData(SmtpFailureKind.ConnectionLost)]
    [InlineData(SmtpFailureKind.Cancelled)]
    public void AnyFailureWithoutReply_AfterCommitPoint_IsUnknown(SmtpFailureKind kind)
    {
        var classification = _classifier.Classify(Failure(SmtpTransactionStage.AwaitingFinalReply, kind, null, true));

        Assert.Equal(DeliveryOutcome.Unknown, classification.Outcome);
        Assert.False(classification.IsRetryable);
    }

    [Fact]
    public void ExplicitTemporaryReplyAfterCommitPoint_IsADefinitiveTransientFailure()
    {
        var classification = _classifier.Classify(Failure(SmtpTransactionStage.Completed, SmtpFailureKind.UnexpectedReply, new SmtpReply(451, ["try later"], "4.3.0"), true));

        Assert.Equal(SmtpErrorCategory.Transient, classification.Category);
        Assert.True(classification.IsRetryable);
    }

    [Fact]
    public void RetryPolicy_UsesExponentialBackoffCappedAtMaximum()
    {
        var policy = new ExponentialBackoffRetryPolicy(new RetryOptions { MaxAttempts = 10, BaseDelaySeconds = 10, MaxDelaySeconds = 100, JitterFactor = 0 }, () => 0.5);

        var delays = Enumerable.Range(1, 6).Select(n => policy.Decide(SmtpErrorCategory.Transient, n).Delay.TotalSeconds).ToList();

        Assert.Equal(new double[] { 10, 20, 40, 80, 100, 100 }, delays);
    }

    [Fact]
    public void RetryPolicy_JitterStaysWithinConfiguredBand()
    {
        var low = new ExponentialBackoffRetryPolicy(new RetryOptions { BaseDelaySeconds = 100, JitterFactor = 0.2 }, () => 0.0);
        var high = new ExponentialBackoffRetryPolicy(new RetryOptions { BaseDelaySeconds = 100, JitterFactor = 0.2 }, () => 1.0);

        Assert.Equal(80, low.ComputeDelay(1).TotalSeconds, precision: 3);
        Assert.Equal(120, high.ComputeDelay(1).TotalSeconds, precision: 3);
    }

    [Theory]
    [InlineData(SmtpErrorCategory.Permanent)]
    [InlineData(SmtpErrorCategory.Authentication)]
    [InlineData(SmtpErrorCategory.Configuration)]
    [InlineData(SmtpErrorCategory.UnknownOutcome)]
    public void RetryPolicy_NeverRetriesNonTransientCategories(SmtpErrorCategory category)
    {
        var policy = new ExponentialBackoffRetryPolicy(new RetryOptions(), () => 0.5);

        Assert.Equal(RetryAction.DoNotRetry, policy.Decide(category, 1).Action);
    }

    [Fact]
    public void RetryPolicy_DeadLettersWhenAttemptsAreExhausted()
    {
        var policy = new ExponentialBackoffRetryPolicy(new RetryOptions { MaxAttempts = 3 }, () => 0.5);

        Assert.Equal(RetryAction.Retry, policy.Decide(SmtpErrorCategory.Network, 2).Action);
        Assert.Equal(RetryAction.DeadLetter, policy.Decide(SmtpErrorCategory.Network, 3).Action);
    }

    private static SmtpTransactionResult Failure(SmtpTransactionStage stage, SmtpFailureKind kind, SmtpReply? reply, bool commitPointReached) => new()
    {
        StageReached = stage,
        FailureKind = kind,
        LastReply = reply,
        CommitPointReached = commitPointReached,
        Transcript = string.Empty
    };
}
