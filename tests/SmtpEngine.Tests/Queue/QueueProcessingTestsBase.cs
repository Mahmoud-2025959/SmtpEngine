using Microsoft.Extensions.DependencyInjection;
using SmtpEngine.Application.Common;
using SmtpEngine.Application.Emails;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Domain.Exceptions;
using SmtpEngine.FakeSmtpServer;
using SmtpEngine.Tests.Support;
using Xunit;

namespace SmtpEngine.Tests.Queue;

/// <summary>
/// End-to-end engine scenarios: submit → queue → worker → fake SMTP server → status.
/// Runs once against the in-memory persistence and once against EF Core / SQLite.
/// </summary>
public abstract class QueueProcessingTestsBase
{
    protected abstract Action<IServiceCollection> Persistence { get; }

    /// <summary>Optional schema creation once the container is built.</summary>
    protected virtual Func<IServiceProvider, Task>? Initialize => null;

    protected Task<EngineHarness> StartAsync(Action<FakeSmtpServerOptions>? server = null, IDictionary<string, string?>? settings = null) =>
        EngineHarness.StartAsync(Persistence, server, settings, Initialize);

    [Fact]
    public async Task T08_SubmittedMessage_IsDeliveredByTheWorkerAndMarkedAccepted()
    {
        await using var engine = await StartAsync();
        var configuration = await engine.CreateConfigurationAsync();

        var submission = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id));
        Assert.Equal(EmailStatus.Queued, (await engine.StatusAsync(submission.MessageId)).Status);

        Assert.Equal(1, await engine.ProcessOnceAsync());

        var status = await engine.StatusAsync(submission.MessageId);
        Assert.Equal(EmailStatus.Accepted, status.Status);
        Assert.Contains("not delivery to the recipient's inbox", status.StatusDescription);
        Assert.Equal(250, status.LastSmtpCode);
        Assert.Single(status.Attempts);
        Assert.Equal(RecipientDeliveryStatus.Accepted, status.Recipients.Single().Status);
        Assert.Single(engine.Server.Messages);
    }

    [Fact]
    public async Task T17_TransientFailure_IsRetriedByTheWorkerAfterTheBackoff()
    {
        await using var engine = await StartAsync(o => o.FinalDataReplies.Enqueue("450 4.2.0 Mailbox busy"));
        var configuration = await engine.CreateConfigurationAsync();
        var submission = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id));

        await engine.ProcessOnceAsync();
        var afterFirst = await engine.StatusAsync(submission.MessageId);
        Assert.Equal(EmailStatus.RetryScheduled, afterFirst.Status);
        Assert.Equal(450, afterFirst.LastSmtpCode);
        Assert.NotNull(afterFirst.NextAttemptAtUtc);

        // Not due yet: a worker cycle must not pick it up.
        Assert.Equal(0, await engine.ProcessOnceAsync());

        engine.Clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(1, await engine.ProcessOnceAsync());

        var final = await engine.StatusAsync(submission.MessageId);
        Assert.Equal(EmailStatus.Accepted, final.Status);
        Assert.Equal(2, final.AttemptCount);
        Assert.Equal(DeliveryOutcome.TransientFailure, final.Attempts[0].Outcome);
        Assert.Equal(DeliveryOutcome.Accepted, final.Attempts[1].Outcome);
        Assert.Single(engine.Server.Messages);
    }

    [Fact]
    public async Task T17_BackoffGrowsExponentiallyBetweenAttempts()
    {
        await using var engine = await StartAsync(o =>
        {
            o.FinalDataReplies.Enqueue("451 4.3.0 Local error");
            o.FinalDataReplies.Enqueue("451 4.3.0 Local error");
        }, new Dictionary<string, string?> { ["SmtpEngine:Retry:MaxAttempts"] = "5" });
        var configuration = await engine.CreateConfigurationAsync();
        var submission = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id));

        await engine.ProcessOnceAsync();
        var first = (await engine.StatusAsync(submission.MessageId)).NextAttemptAtUtc!.Value - engine.Clock.GetUtcNow().UtcDateTime;
        engine.Clock.Advance(first + TimeSpan.FromSeconds(1));
        await engine.ProcessOnceAsync();
        var second = (await engine.StatusAsync(submission.MessageId)).NextAttemptAtUtc!.Value - engine.Clock.GetUtcNow().UtcDateTime;

        Assert.Equal(30, first.TotalSeconds, precision: 0);
        Assert.Equal(60, second.TotalSeconds, precision: 0);
    }

    [Fact]
    public async Task T18_PermanentFailure_IsNotRetried()
    {
        await using var engine = await StartAsync(o => o.RecipientReplies["gone@example.test"] = "550 5.1.1 Mailbox unavailable");
        var configuration = await engine.CreateConfigurationAsync();
        var submission = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id, to: "gone@example.test"));

        await engine.ProcessOnceAsync();
        engine.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(0, await engine.ProcessOnceAsync());

        var status = await engine.StatusAsync(submission.MessageId);
        Assert.Equal(EmailStatus.Rejected, status.Status);
        Assert.Equal(SmtpErrorCategory.Permanent, status.LastErrorCategory);
        Assert.Equal(550, status.LastSmtpCode);
        Assert.Single(status.Attempts);
        Assert.Equal(RecipientDeliveryStatus.Rejected, status.Recipients.Single().Status);
    }

    [Fact]
    public async Task T18_PermanentRejectionAfterData_MarksAllRecipientsRejected()
    {
        await using var engine = await StartAsync(o => o.FinalDataReplies.Enqueue("554 5.7.1 Message rejected by policy"));
        var configuration = await engine.CreateConfigurationAsync();
        var submission = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id));

        await engine.ProcessOnceAsync();

        var status = await engine.StatusAsync(submission.MessageId);
        Assert.Equal(EmailStatus.Rejected, status.Status);
        Assert.Equal(554, status.LastSmtpCode);
        Assert.All(status.Recipients, r => Assert.Equal(RecipientDeliveryStatus.Rejected, r.Status));
    }

    [Fact]
    public async Task T18_AuthenticationFailure_IsNotRetriedAndMarkedFailed()
    {
        await using var engine = await StartAsync();
        var request = engine.ConfigurationRequest() with { Password = "wrong" };
        var configuration = await engine.CreateConfigurationAsync(request);
        var submission = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id));

        await engine.ProcessOnceAsync();
        engine.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(0, await engine.ProcessOnceAsync());

        var status = await engine.StatusAsync(submission.MessageId);
        Assert.Equal(EmailStatus.Failed, status.Status);
        Assert.Equal(SmtpErrorCategory.Authentication, status.LastErrorCategory);
        Assert.Equal(535, status.LastSmtpCode);
    }

    [Fact]
    public async Task T19_DuplicateQueueProcessing_ConcurrentWorkersNeverClaimTheSameMessage()
    {
        await using var engine = await StartAsync();
        var configuration = await engine.CreateConfigurationAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < 20; i++)
        {
            ids.Add((await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id, to: $"user{i}@example.test"))).MessageId);
        }

        // Eight workers race for the same twenty messages.
        var claimed = await Task.WhenAll(Enumerable.Range(0, 8).Select(w => engine.ProcessOnceAsync($"worker-{w}")));

        Assert.Equal(20, claimed.Sum());
        Assert.Equal(20, engine.Server.Messages.Count);
        Assert.Equal(20, engine.Server.Messages.SelectMany(m => m.Recipients).Distinct().Count());
        foreach (var id in ids)
        {
            var status = await engine.StatusAsync(id);
            Assert.Equal(EmailStatus.Accepted, status.Status);
            Assert.Single(status.Attempts);
        }
    }

    [Fact]
    public async Task T19_IdempotencyKey_ResubmissionReturnsTheOriginalMessage()
    {
        await using var engine = await StartAsync();
        var configuration = await engine.CreateConfigurationAsync();

        var first = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id, key: "order-1001-confirmation"));
        await engine.ProcessOnceAsync();
        var second = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id, key: "order-1001-confirmation"));
        await engine.ProcessOnceAsync();

        Assert.False(first.IsDuplicate);
        Assert.True(second.IsDuplicate);
        Assert.Equal(first.MessageId, second.MessageId);
        Assert.Single(engine.Server.Messages);
    }

    [Fact]
    public async Task T20_ExhaustedRetries_MoveTheMessageToTheDeadLetterQueue()
    {
        await using var engine = await StartAsync(o => o.OnCommand = c => c.Verb == "DATA" ? FakeAction.Respond("452 4.3.1 Insufficient system storage") : null);
        var configuration = await engine.CreateConfigurationAsync();
        var submission = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id));

        for (var attempt = 0; attempt < 3; attempt++)
        {
            Assert.Equal(1, await engine.ProcessOnceAsync());
            engine.Clock.Advance(TimeSpan.FromHours(1));
        }

        Assert.Equal(0, await engine.ProcessOnceAsync());
        var status = await engine.StatusAsync(submission.MessageId);
        Assert.Equal(EmailStatus.DeadLettered, status.Status);
        Assert.Equal(3, status.AttemptCount);
        Assert.All(status.Attempts, a => Assert.Equal(452, a.SmtpCode));
        Assert.Equal(1, await CountDeadLettersAsync(engine, submission.MessageId));
    }

    [Fact]
    public async Task T20_DeadLetteredMessage_CanBeRequeuedManuallyAndIsDelivered()
    {
        var failing = true;
        await using var engine = await StartAsync(o => o.OnCommand = c => failing && c.Verb == "DATA" ? FakeAction.Respond("452 4.3.1 Insufficient system storage") : null);
        var configuration = await engine.CreateConfigurationAsync();
        var submission = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id));
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await engine.ProcessOnceAsync();
            engine.Clock.Advance(TimeSpan.FromHours(1));
        }

        failing = false;
        var deadLetterId = await FindDeadLetterIdAsync(engine, submission.MessageId);
        var requeued = await engine.InScopeAsync<IEmailOperationsService, DeliveryStatusDto>(s => s.RequeueDeadLetterAsync(deadLetterId, CancellationToken.None));
        Assert.Equal(EmailStatus.Queued, requeued.Status);

        await engine.ProcessOnceAsync();
        Assert.Equal(EmailStatus.Accepted, (await engine.StatusAsync(submission.MessageId)).Status);
        Assert.Equal(0, await CountDeadLettersAsync(engine, submission.MessageId));
    }

    [Fact]
    public async Task T22_ConcurrentProcessing_DeliversAllMessagesWithinConnectionLimits()
    {
        await using var engine = await StartAsync(o => o.OnCommand = c => c.Verb == "DATA" ? FakeAction.Hang(TimeSpan.FromMilliseconds(50)) : null);
        var configuration = await engine.CreateConfigurationAsync(engine.ConfigurationRequest() with { MaxConcurrentConnections = 3 });
        for (var i = 0; i < 30; i++)
        {
            await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id, to: $"bulk{i}@example.test"));
        }

        var claimed = await Task.WhenAll(engine.ProcessOnceAsync("w1"), engine.ProcessOnceAsync("w2"), engine.ProcessOnceAsync("w3"));
        while (await engine.ProcessOnceAsync("w1") > 0)
        {
        }

        Assert.Equal(30, engine.Server.Messages.Count);
        Assert.True(engine.Server.MaxConcurrentConnections <= 3, $"Saw {engine.Server.MaxConcurrentConnections} concurrent connections.");
        Assert.True(engine.Server.ConnectionCount < 30, "Connections should be reused across messages.");
        Assert.True(claimed.Sum() > 0);
    }

    [Fact]
    public async Task T23_ConfigurationIsolation_EachMessageUsesItsOwnServerAndCredentials()
    {
        await using var engine = await StartAsync();
        var otherCertificate = FakeCertificates.CreateSelfSigned();
        await using var otherServer = new FakeSmtpServer.FakeSmtpServer(new FakeSmtpServerOptions { Certificate = otherCertificate, Users = { ["other-user"] = "other-password" } }).Start();

        var first = await engine.CreateConfigurationAsync(engine.ConfigurationRequest("primary"));
        var second = await engine.CreateConfigurationAsync(engine.ConfigurationRequest("secondary") with
        {
            Port = otherServer.Port,
            Username = "other-user",
            Password = "other-password",
            PinnedCertificateThumbprint = FakeCertificates.Sha256Thumbprint(otherCertificate),
            SenderAddress = "other-sender@smtp-engine.test"
        });

        var a = await engine.SendAsync(EngineHarness.SimpleRequest(first.Id, to: "a@example.test"));
        var b = await engine.SendAsync(EngineHarness.SimpleRequest(second.Id, to: "b@example.test"));
        await engine.ProcessOnceAsync();

        Assert.Equal(EmailStatus.Accepted, (await engine.StatusAsync(a.MessageId)).Status);
        Assert.Equal(EmailStatus.Accepted, (await engine.StatusAsync(b.MessageId)).Status);
        Assert.Equal("a@example.test", engine.Server.Messages.Single().Recipients.Single());
        Assert.Equal(EngineHarness.TestUser, engine.Server.Messages.Single().AuthenticatedUser);
        Assert.Equal("b@example.test", otherServer.Messages.Single().Recipients.Single());
        Assert.Equal("other-user", otherServer.Messages.Single().AuthenticatedUser);
        Assert.Equal("other-sender@smtp-engine.test", otherServer.Messages.Single().MailFrom);
    }

    [Fact]
    public async Task T23_DisabledConfiguration_DefersMessagesWithoutConsumingAttempts()
    {
        await using var engine = await StartAsync();
        var configuration = await engine.CreateConfigurationAsync();
        var submission = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id));
        await engine.InScopeAsync<SmtpEngine.Application.Configurations.ISmtpConfigurationService, SmtpEngine.Application.Configurations.SmtpConfigurationDto>(s => s.SetEnabledAsync(configuration.Id, false, CancellationToken.None));

        await engine.ProcessOnceAsync();

        var status = await engine.StatusAsync(submission.MessageId);
        Assert.Equal(EmailStatus.Queued, status.Status);
        Assert.Equal(0, status.AttemptCount);
        Assert.Empty(engine.Server.Messages);
    }

    [Fact]
    public async Task T24_MessageLargerThanConfigurationLimit_IsRejectedAtSubmission()
    {
        await using var engine = await StartAsync();
        var configuration = await engine.CreateConfigurationAsync(engine.ConfigurationRequest() with { MaxMessageSizeBytes = 2_000 });
        var request = EngineHarness.SimpleRequest(configuration.Id) with { TextBody = new string('x', 5_000) };

        var ex = await Assert.ThrowsAsync<RequestValidationException>(() => engine.SendAsync(request));

        Assert.Contains("allows at most 2000 bytes", ex.Message);
        Assert.Empty(engine.Server.Messages);
    }

    [Fact]
    public async Task T16_ConnectionLostDuringData_IsRetriedSafely()
    {
        var drop = true;
        await using var engine = await StartAsync(o => o.OnCommand = c =>
        {
            if (drop && c.Verb == "DATA")
            {
                drop = false;
                return FakeAction.Drop();
            }

            return null;
        });
        var configuration = await engine.CreateConfigurationAsync();
        var submission = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id));

        await engine.ProcessOnceAsync();
        Assert.Equal(EmailStatus.RetryScheduled, (await engine.StatusAsync(submission.MessageId)).Status);
        Assert.Equal(SmtpErrorCategory.Network, (await engine.StatusAsync(submission.MessageId)).LastErrorCategory);

        engine.Clock.Advance(TimeSpan.FromMinutes(1));
        await engine.ProcessOnceAsync();
        Assert.Equal(EmailStatus.Accepted, (await engine.StatusAsync(submission.MessageId)).Status);
        Assert.Single(engine.Server.Messages);
    }

    [Fact]
    public async Task T25_UnknownOutcome_IsNeverRetriedAutomatically()
    {
        await using var engine = await StartAsync(o => o.DropAfterEndOfData = true);
        var configuration = await engine.CreateConfigurationAsync();
        var submission = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id));

        await engine.ProcessOnceAsync();
        engine.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(0, await engine.ProcessOnceAsync());

        var status = await engine.StatusAsync(submission.MessageId);
        Assert.Equal(EmailStatus.Unknown, status.Status);
        Assert.Equal(SmtpErrorCategory.UnknownOutcome, status.LastErrorCategory);
        Assert.True(status.Attempts.Single().CommitPointReached);
        Assert.Single(engine.Server.Messages);
    }

    [Fact]
    public async Task T25_UnknownOutcome_ManualRetryRequiresExplicitDuplicateConfirmation()
    {
        await using var engine = await StartAsync(o => o.DropAfterEndOfData = true);
        var configuration = await engine.CreateConfigurationAsync();
        var submission = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id));
        await engine.ProcessOnceAsync();

        await Assert.ThrowsAsync<InvalidStateException>(() =>
            engine.InScopeAsync<IEmailOperationsService, DeliveryStatusDto>(s => s.RetryAsync(submission.MessageId, false, CancellationToken.None)));

        engine.Server.Options.DropAfterEndOfData = false;
        var retried = await engine.InScopeAsync<IEmailOperationsService, DeliveryStatusDto>(s => s.RetryAsync(submission.MessageId, true, CancellationToken.None));
        Assert.Equal(EmailStatus.Queued, retried.Status);
        await engine.ProcessOnceAsync();
        Assert.Equal(EmailStatus.Accepted, (await engine.StatusAsync(submission.MessageId)).Status);
    }

    [Fact]
    public async Task Cancel_QueuedMessageIsNeverSent()
    {
        await using var engine = await StartAsync();
        var configuration = await engine.CreateConfigurationAsync();
        var submission = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id));

        var cancelled = await engine.InScopeAsync<IEmailOperationsService, DeliveryStatusDto>(s => s.CancelAsync(submission.MessageId, CancellationToken.None));
        await engine.ProcessOnceAsync();

        Assert.Equal(EmailStatus.Cancelled, cancelled.Status);
        Assert.Empty(engine.Server.Messages);
    }

    [Fact]
    public async Task Credentials_AreNeverWrittenToLogsOrTranscripts()
    {
        await using var engine = await StartAsync(o => o.FinalDataReplies.Enqueue("450 4.2.0 busy"));
        var configuration = await engine.CreateConfigurationAsync();
        var submission = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id));
        await engine.ProcessOnceAsync();
        engine.Clock.Advance(TimeSpan.FromMinutes(5));
        await engine.ProcessOnceAsync();

        var attempts = await engine.InScopeAsync<SmtpEngine.Application.Abstractions.IEmailReadQueries, IReadOnlyList<SmtpEngine.Application.Queries.DeliveryAttemptDto>>(
            q => q.GetAttemptsAsync(submission.MessageId, includeTranscript: true, CancellationToken.None));
        var everything = engine.Logs.AllText + string.Join('\n', attempts.Select(a => a.Transcript));
        var base64Password = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(EngineHarness.TestPassword));

        Assert.Contains("<redacted>", everything);
        Assert.DoesNotContain(EngineHarness.TestPassword, everything);
        Assert.DoesNotContain(base64Password, everything);
        Assert.DoesNotContain(EngineHarness.TestPassword, (await engine.InScopeAsync<SmtpEngine.Application.Configurations.ISmtpConfigurationService, SmtpEngine.Application.Configurations.SmtpConfigurationDto>(s => s.GetAsync(configuration.Id, CancellationToken.None))).ToString());
    }

    protected abstract Task<int> CountDeadLettersAsync(EngineHarness engine, Guid messageId);

    protected abstract Task<Guid> FindDeadLetterIdAsync(EngineHarness engine, Guid messageId);
}
