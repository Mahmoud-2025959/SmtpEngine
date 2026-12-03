using SmtpEngine.Application.Delivery;
using SmtpEngine.Application.Smtp;
using SmtpEngine.Domain.Enums;
using SmtpEngine.FakeSmtpServer;
using SmtpEngine.Infrastructure.Smtp.Protocol;
using SmtpEngine.Tests.Support;
using Xunit;

namespace SmtpEngine.Tests.Delivery;

/// <summary>Transport + classifier against the fake server: one SMTP transaction per test.</summary>
public sealed class SmtpTransactionTests
{
    private const string Body = "Subject: test\r\n\r\nHello\r\n";
    private readonly SmtpErrorClassifier _classifier = new();

    [Fact]
    public async Task T08_SuccessfulDelivery_IsAcceptedNotDelivered()
    {
        await using var harness = SmtpTestHarness.Start();

        var result = await harness.SendAsync(harness.Endpoint(), Body);
        var classification = _classifier.Classify(result);

        Assert.True(result.MessageAccepted, result.ErrorMessage);
        Assert.Equal(250, result.LastReply?.Code);
        Assert.Equal(DeliveryOutcome.Accepted, classification.Outcome);
        Assert.Contains("not confirmation of inbox delivery", classification.Reason);
        Assert.Single(harness.Server.Messages);
        Assert.True(harness.Server.Messages[0].ReceivedOverTls);
        Assert.Equal(SmtpTestHarness.User, harness.Server.Messages[0].AuthenticatedUser);
    }

    [Fact]
    public async Task T09_MultipleRecipients_AllGetRcptTo()
    {
        await using var harness = SmtpTestHarness.Start();

        var result = await harness.SendAsync(harness.Endpoint(), Body, "a@example.test", "b@example.test", "c@example.test");

        Assert.True(result.MessageAccepted);
        Assert.Equal(3, result.RecipientReplies.Count);
        Assert.Equal(new[] { "a@example.test", "b@example.test", "c@example.test" }, harness.Server.Messages[0].Recipients);
    }

    [Fact]
    public async Task T09_SomeRecipientsRejected_IsPartiallyAccepted()
    {
        await using var harness = SmtpTestHarness.Start(o => o.RecipientReplies["nobody@example.test"] = "550 5.1.1 No such user");

        var result = await harness.SendAsync(harness.Endpoint(), Body, "ok@example.test", "nobody@example.test");
        var classification = _classifier.Classify(result);

        Assert.True(result.MessageAccepted);
        Assert.Equal(DeliveryOutcome.PartiallyAccepted, classification.Outcome);
        Assert.Equal(SmtpErrorCategory.Permanent, classification.Category);
        Assert.Equal(new[] { "ok@example.test" }, harness.Server.Messages[0].Recipients);
    }

    [Fact]
    public async Task T13_Server450_IsTransientAndRetryable()
    {
        await using var harness = SmtpTestHarness.Start(o => o.FinalDataReplies.Enqueue("450 4.2.0 Mailbox busy"));

        var result = await harness.SendAsync(harness.Endpoint(), Body);
        var classification = _classifier.Classify(result);

        Assert.False(result.MessageAccepted);
        Assert.Equal(450, result.LastReply?.Code);
        Assert.Equal(SmtpErrorCategory.Transient, classification.Category);
        Assert.True(classification.IsRetryable);
        Assert.Empty(harness.Server.Messages);
    }

    [Fact]
    public async Task T13_Server450OnRcpt_IsTransient()
    {
        await using var harness = SmtpTestHarness.Start(o => o.RecipientReplies["busy@example.test"] = "450 4.2.1 Mailbox temporarily unavailable");

        var result = await harness.SendAsync(harness.Endpoint(), Body, "busy@example.test");
        var classification = _classifier.Classify(result);

        Assert.Equal(SmtpFailureKind.AllRecipientsRejected, result.FailureKind);
        Assert.Equal(SmtpErrorCategory.Transient, classification.Category);
    }

    [Fact]
    public async Task T14_Server550_IsPermanentAndNotRetryable()
    {
        await using var harness = SmtpTestHarness.Start(o => o.RecipientReplies["gone@example.test"] = "550 5.1.1 Mailbox unavailable");

        var result = await harness.SendAsync(harness.Endpoint(), Body, "gone@example.test");
        var classification = _classifier.Classify(result);

        Assert.Equal(550, result.LastReply?.Code);
        Assert.Equal("5.1.1", result.LastReply?.EnhancedStatusCode);
        Assert.Equal(DeliveryOutcome.Rejected, classification.Outcome);
        Assert.Equal(SmtpErrorCategory.Permanent, classification.Category);
        Assert.False(classification.IsRetryable);
        Assert.Contains(harness.Server.Commands, c => c == "RSET");
    }

    [Fact]
    public async Task T16_ConnectionLostAtDataCommand_IsNetworkFailureSafeToRetry()
    {
        await using var harness = SmtpTestHarness.Start(o => o.OnCommand = c => c.Verb == "DATA" ? FakeAction.Drop() : null);

        var result = await harness.SendAsync(harness.Endpoint(), Body);
        var classification = _classifier.Classify(result);

        Assert.False(result.MessageAccepted);
        Assert.False(result.CommitPointReached);
        Assert.Equal(SmtpTransactionStage.Data, result.StageReached);
        Assert.Equal(SmtpFailureKind.ConnectionLost, result.FailureKind);
        Assert.Equal(SmtpErrorCategory.Network, classification.Category);
        Assert.True(classification.IsRetryable);
        Assert.Empty(harness.Server.Messages);
    }

    /// <summary>
    /// The server hangs up while the body is streaming. Depending on socket buffering the client either sees the
    /// write fail (before the commit point → safe network retry) or only notices after sending the end marker
    /// (→ unknown outcome, no automatic retry). Both are correct; what must never happen is "Accepted" or a blind retry
    /// after the commit point.
    /// </summary>
    [Fact]
    public async Task T16_ConnectionLostDuringDataBody_IsNeverAcceptedNorBlindlyRetried()
    {
        await using var harness = SmtpTestHarness.Start(o => o.DropDuringDataBody = true);
        var body = string.Join("\r\n", Enumerable.Range(0, 60_000).Select(i => $"Line {i:D6} of a large message body")) + "\r\n";

        var result = await harness.SendAsync(harness.Endpoint(maxSize: 10_000_000), body);
        var classification = _classifier.Classify(result);

        Assert.False(result.MessageAccepted);
        Assert.Empty(harness.Server.Messages);
        if (result.CommitPointReached)
        {
            Assert.Equal(DeliveryOutcome.Unknown, classification.Outcome);
            Assert.False(classification.IsRetryable);
        }
        else
        {
            Assert.Equal(SmtpTransactionStage.SendingContent, result.StageReached);
            Assert.Equal(SmtpErrorCategory.Network, classification.Category);
            Assert.True(classification.IsRetryable);
        }
    }

    [Fact]
    public async Task T25_ConnectionLostAfterEndOfData_IsUnknownOutcome()
    {
        await using var harness = SmtpTestHarness.Start(o => o.DropAfterEndOfData = true);
        var checkpoint = new RecordingCheckpoint();

        var result = await harness.Transport.SendAsync(
            harness.Endpoint(),
            new SmtpEnvelope("sender@smtp-engine.test", ["rcpt@example.test"]),
            System.Text.Encoding.UTF8.GetBytes(Body),
            checkpoint,
            CancellationToken.None);
        var classification = _classifier.Classify(result);

        Assert.True(result.CommitPointReached);
        Assert.Equal(1, checkpoint.Calls);
        Assert.Equal(SmtpTransactionStage.AwaitingFinalReply, result.StageReached);
        Assert.Equal(DeliveryOutcome.Unknown, classification.Outcome);
        Assert.Equal(SmtpErrorCategory.UnknownOutcome, classification.Category);
        Assert.False(classification.IsRetryable);

        // The server did receive the full message: a blind retry would have produced a duplicate.
        Assert.Single(harness.Server.Messages);
    }

    [Fact]
    public async Task T24_MessageLargerThanServerSize_IsRejectedBeforeMailFrom()
    {
        await using var harness = SmtpTestHarness.Start(o => o.MaxSize = 100);
        var body = new string('x', 500);

        var result = await harness.SendAsync(harness.Endpoint(), body);

        Assert.Equal(SmtpFailureKind.MessageTooLarge, result.FailureKind);
        Assert.Equal(SmtpErrorCategory.Permanent, _classifier.Classify(result).Category);
        Assert.DoesNotContain(harness.Server.Commands, c => c.StartsWith("MAIL", StringComparison.Ordinal));
    }

    [Fact]
    public async Task T24_Server552AfterData_IsPermanent()
    {
        await using var harness = SmtpTestHarness.Start(o => o.FinalDataReplies.Enqueue("552 5.3.4 Message size exceeds fixed limit"));

        var result = await harness.SendAsync(harness.Endpoint(), Body);
        var classification = _classifier.Classify(result);

        Assert.Equal(552, result.LastReply?.Code);
        Assert.Equal(DeliveryOutcome.Rejected, classification.Outcome);
    }

    [Fact]
    public async Task DotStuffing_LinesStartingWithDotSurviveTheRoundTrip()
    {
        await using var harness = SmtpTestHarness.Start();
        const string body = "Subject: dots\r\n\r\n.\r\n..two\r\n.end\r\nlast";

        var result = await harness.SendAsync(harness.Endpoint(), body);

        Assert.True(result.MessageAccepted);
        Assert.Equal("Subject: dots\r\n\r\n.\r\n..two\r\n.end\r\nlast\r\n", harness.Server.Messages[0].Data);
    }

    [Fact]
    public void DotStuffing_EncoderDoublesLeadingDotsAndNormalizesLineEndings()
    {
        var encoded = System.Text.Encoding.ASCII.GetString(SmtpDataEncoder.Encode("a\n.b\r.c\r\n..d"u8));

        Assert.Equal("a\r\n..b\r\n..c\r\n...d\r\n", encoded);
    }

    [Fact]
    public async Task ConnectionReuse_SecondMessageUsesPooledConnection()
    {
        await using var harness = SmtpTestHarness.Start();
        var endpoint = harness.Endpoint();

        var first = await harness.SendAsync(endpoint, Body);
        var second = await harness.SendAsync(endpoint, Body);

        Assert.False(first.ConnectionReused);
        Assert.True(second.ConnectionReused);
        Assert.Equal(1, harness.Server.ConnectionCount);
        Assert.Contains("Reusing pooled connection", second.Transcript);
        Assert.DoesNotContain("AUTH", second.Transcript);
    }

    [Fact]
    public async Task ConnectionReuse_StaleConnectionIsReplacedTransparently()
    {
        var dropNextMail = false;
        await using var harness = SmtpTestHarness.Start(o => o.OnCommand = c =>
        {
            if (c.Verb == "MAILFROM" && dropNextMail)
            {
                dropNextMail = false;
                return FakeAction.Drop();
            }

            return null;
        });
        var endpoint = harness.Endpoint();
        await harness.SendAsync(endpoint, Body);

        dropNextMail = true;
        var result = await harness.SendAsync(endpoint, Body);

        Assert.True(result.MessageAccepted, result.ErrorMessage);
        Assert.Contains("stale", result.Transcript);
        Assert.Equal(2, harness.Server.ConnectionCount);
    }

    [Fact]
    public async Task ConnectionPool_RespectsPerConfigurationConcurrencyLimit()
    {
        await using var harness = SmtpTestHarness.Start(o => o.OnCommand = c => c.Verb == "DATA" ? FakeAction.Hang(TimeSpan.FromMilliseconds(150)) : null);
        var endpoint = harness.Endpoint(maxConcurrent: 2);

        var sends = Enumerable.Range(0, 8).Select(_ => harness.SendAsync(endpoint, Body));
        var results = await Task.WhenAll(sends);

        Assert.All(results, r => Assert.True(r.MessageAccepted, r.ErrorMessage));
        Assert.True(harness.Server.MaxConcurrentConnections <= 2, $"Server saw {harness.Server.MaxConcurrentConnections} concurrent connections.");
    }

    [Fact]
    public async Task CommandTimeout_DuringRcpt_IsNetworkFailure()
    {
        await using var harness = SmtpTestHarness.Start(o => o.OnCommand = c => c.Verb == "RCPTTO" ? FakeAction.Hang(TimeSpan.FromSeconds(5)) : null);

        var result = await harness.SendAsync(harness.Endpoint(commandTimeoutSeconds: 1), Body);

        Assert.Equal(SmtpFailureKind.Timeout, result.FailureKind);
        Assert.Equal(SmtpTransactionStage.RcptTo, result.StageReached);
        Assert.Equal(SmtpErrorCategory.Network, _classifier.Classify(result).Category);
    }

    [Fact]
    public async Task Server421_ClosesSessionAndIsTransient()
    {
        await using var harness = SmtpTestHarness.Start(o => o.OnCommand = c => c.Verb == "MAILFROM" ? FakeAction.Respond("421 4.3.2 Service shutting down") : null);

        var result = await harness.SendAsync(harness.Endpoint(), Body);

        Assert.Equal(421, result.LastReply?.Code);
        Assert.Equal(SmtpErrorCategory.Transient, _classifier.Classify(result).Category);
    }
}
