using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Common;
using SmtpEngine.Application.Queries;
using SmtpEngine.Domain.Entities;
using SmtpEngine.Domain.Enums;
using SmtpEngine.FakeSmtpServer;
using SmtpEngine.Persistence;
using SmtpEngine.Tests.Queue;
using SmtpEngine.Tests.Support;
using Xunit;

namespace SmtpEngine.Tests.Persistence;

/// <summary>A throw-away SQLite database file per test class instance (file-based so several connections can race).</summary>
public sealed class SqliteDatabase : IDisposable
{
    private const int BusyTimeoutSeconds = 30;

    public SqliteDatabase()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"smtp-engine-tests-{Guid.NewGuid():N}.db");
        ConnectionString = $"Data Source={Path};Default Timeout={BusyTimeoutSeconds};Pooling=False";
    }

    public string Path { get; }

    public string ConnectionString { get; }

    public void Register(IServiceCollection services)
    {
        services.AddDbContext<SmtpEngineDbContext>(o => o.UseSqlite(ConnectionString));
        services.AddSmtpEngineRepositories();
    }

    public static async Task CreateSchemaAsync(IServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SmtpEngineDbContext>().Database.EnsureCreatedAsync();
    }

    public void Dispose()
    {
        try
        {
            File.Delete(Path);
        }
        catch (IOException)
        {
            // Best effort clean-up of the temp file.
        }
    }
}

/// <summary>The same end-to-end scenarios as the in-memory run, against EF Core + SQLite (real atomic claim UPDATE).</summary>
public sealed class SqliteQueueProcessingTests : QueueProcessingTestsBase, IDisposable
{
    private readonly SqliteDatabase _database = new();

    protected override Action<IServiceCollection> Persistence => _database.Register;

    protected override Func<IServiceProvider, Task>? Initialize => SqliteDatabase.CreateSchemaAsync;

    public void Dispose() => _database.Dispose();

    protected override async Task<int> CountDeadLettersAsync(EngineHarness engine, Guid messageId) =>
        await engine.InScopeAsync<SmtpEngineDbContext, int>(db => db.DeadLetterMessages.CountAsync(d => d.EmailMessageId == messageId && d.RequeuedAtUtc == null));

    protected override async Task<Guid> FindDeadLetterIdAsync(EngineHarness engine, Guid messageId) =>
        await engine.InScopeAsync<SmtpEngineDbContext, Guid>(db => db.DeadLetterMessages.Where(d => d.EmailMessageId == messageId).Select(d => d.Id).SingleAsync());
}

/// <summary>Schema constraints, queue claiming and monitoring queries on a real database.</summary>
public sealed class SqliteSchemaAndQueryTests : IDisposable
{
    private readonly SqliteDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task T19_ConcurrentClaims_OnTheDatabaseNeverOverlap()
    {
        await using var engine = await StartAsync();
        var configuration = await engine.CreateConfigurationAsync();
        for (var i = 0; i < 40; i++)
        {
            await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id, to: $"claim{i}@example.test"));
        }

        var claims = await Task.WhenAll(Enumerable.Range(0, 10).Select(w =>
            engine.InScopeAsync<IEmailQueue, IReadOnlyList<QueueClaim>>(q => q.ClaimBatchAsync($"w{w}", 10, TimeSpan.FromMinutes(5), CancellationToken.None))));

        var all = claims.SelectMany(c => c).ToList();
        Assert.Equal(40, all.Count);
        Assert.Equal(40, all.Select(c => c.MessageId).Distinct().Count());
        Assert.All(claims.Where(c => c.Count > 0), batch => Assert.Single(batch.Select(c => c.LeaseToken).Distinct()));
    }

    [Fact]
    public async Task IdempotencyKey_IsEnforcedByAUniqueIndex()
    {
        await using var engine = await StartAsync();
        var configuration = await engine.CreateConfigurationAsync();
        await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id, key: "unique-key"));

        await Assert.ThrowsAsync<ConflictException>(() => engine.InScopeAsync<SmtpEngineDbContext, int>(async db =>
        {
            var duplicate = MimeTests.CreateMessage(configuration.Id, "unique-key");
            db.EmailMessages.Add(duplicate);
            return await db.SaveChangesAsync();
        }));
    }

    [Fact]
    public async Task QueueItem_ConcurrentModificationIsDetected()
    {
        await using var engine = await StartAsync();
        var configuration = await engine.CreateConfigurationAsync();
        var submission = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id));

        await using var apiScope = engine.Services.CreateAsyncScope();
        var apiDb = apiScope.ServiceProvider.GetRequiredService<SmtpEngineDbContext>();
        var staleItem = await apiDb.EmailQueue.SingleAsync(q => q.EmailMessageId == submission.MessageId);

        // A worker claims the row in the meantime (atomic UPDATE changes the concurrency stamp).
        await engine.InScopeAsync<IEmailQueue, IReadOnlyList<QueueClaim>>(q => q.ClaimBatchAsync("worker", 10, TimeSpan.FromMinutes(5), CancellationToken.None));

        staleItem.Cancel(DateTime.UtcNow);
        await Assert.ThrowsAsync<ConflictException>(() => apiDb.SaveChangesAsync());
    }

    [Fact]
    public async Task Monitoring_SummaryAndFilters_ReflectDeliveryOutcomes()
    {
        await using var engine = await StartAsync(o => o.RecipientReplies["gone@example.test"] = "550 5.1.1 Mailbox unavailable");
        var configuration = await engine.CreateConfigurationAsync();
        await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id, to: "ok1@example.test"));
        await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id, to: "ok2@example.test"));
        await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id, to: "gone@example.test"));
        await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id, to: "later@example.test"));
        await engine.ProcessOnceAsync();
        await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id, to: "queued@example.test"));

        var summary = await engine.InScopeAsync<IMonitoringQueries, DeliveryStatisticsDto>(q => q.GetStatisticsAsync(new MonitoringFilter(), CancellationToken.None));
        var codes = await engine.InScopeAsync<IMonitoringQueries, IReadOnlyList<ResponseCodeCountDto>>(q => q.GetResponseCodeBreakdownAsync(new MonitoringFilter(), CancellationToken.None));
        var health = await engine.InScopeAsync<IMonitoringQueries, IReadOnlyList<ConfigurationHealthDto>>(q => q.GetConfigurationHealthAsync(new MonitoringFilter(), CancellationToken.None));
        var byRecipient = await engine.InScopeAsync<IEmailReadQueries, PagedResult<EmailSummaryDto>>(q => q.SearchMessagesAsync(new EmailSearchFilter { Recipient = "GONE@" }, CancellationToken.None));
        var rejectedOnly = await engine.InScopeAsync<IEmailReadQueries, PagedResult<EmailSummaryDto>>(q => q.SearchMessagesAsync(new EmailSearchFilter { Status = EmailStatus.Rejected, SmtpConfigurationId = configuration.Id }, CancellationToken.None));
        var future = await engine.InScopeAsync<IEmailReadQueries, PagedResult<EmailSummaryDto>>(q => q.SearchMessagesAsync(new EmailSearchFilter { FromUtc = DateTime.UtcNow.AddDays(1) }, CancellationToken.None));

        Assert.Equal(5, summary.TotalMessages);
        Assert.Equal(3, summary.Accepted);
        Assert.Equal(1, summary.Rejected);
        Assert.Equal(1, summary.Queued);
        Assert.Equal(4, summary.TotalAttempts);
        Assert.True(summary.AverageAttemptDurationMilliseconds >= 0);
        Assert.Contains(codes, c => c.SmtpCode == 250 && c.Count == 3);
        Assert.Contains(codes, c => c.SmtpCode == 550 && c.Category == SmtpErrorCategory.Permanent);
        Assert.Equal(4, health.Single().AttemptsInPeriod);
        Assert.Equal("gone@example.test", byRecipient.Items.Single().Recipients.Single());
        Assert.Single(rejectedOnly.Items);
        Assert.Empty(future.Items);
    }

    [Fact]
    public async Task AuditLog_RecordsConfigurationAndMessageEventsWithoutSecrets()
    {
        await using var engine = await StartAsync();
        var configuration = await engine.CreateConfigurationAsync();
        var submission = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id));
        await engine.ProcessOnceAsync();

        var logs = await engine.InScopeAsync<IEmailReadQueries, PagedResult<AuditLogDto>>(q => q.SearchAuditLogsAsync(new AuditLogFilter(), CancellationToken.None));
        var stored = await engine.InScopeAsync<SmtpEngineDbContext, SmtpConfiguration>(db => db.SmtpConfigurations.AsNoTracking().SingleAsync());

        Assert.Contains(logs.Items, l => l.Action == AuditAction.ConfigurationCreated && l.EntityId == configuration.Id);
        Assert.Contains(logs.Items, l => l.Action == AuditAction.MessageQueued && l.EntityId == submission.MessageId);
        Assert.Contains(logs.Items, l => l.Action == AuditAction.MessageAccepted && l.EntityId == submission.MessageId);
        Assert.DoesNotContain(logs.Items, l => (l.Details ?? string.Empty).Contains(EngineHarness.TestPassword, StringComparison.Ordinal));
        Assert.StartsWith("v1:test:", stored.EncryptedPassword);
        Assert.DoesNotContain(EngineHarness.TestPassword, stored.EncryptedPassword);
    }

    [Fact]
    public async Task LeaseRecovery_CrashBeforeCommitPointIsRequeued_AfterCommitPointIsUnknown()
    {
        await using var engine = await StartAsync();
        var configuration = await engine.CreateConfigurationAsync();
        var safe = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id, to: "safe@example.test"));
        var risky = await engine.SendAsync(EngineHarness.SimpleRequest(configuration.Id, to: "risky@example.test"));

        // Simulate two workers that claimed, started an attempt and then died – one before, one after the commit point.
        await engine.InScopeAsync<IEmailQueue, IReadOnlyList<QueueClaim>>(q => q.ClaimBatchAsync("dead-worker", 10, TimeSpan.FromSeconds(30), CancellationToken.None));
        await engine.InScopeAsync<SmtpEngineDbContext, int>(async db =>
        {
            var now = engine.Clock.GetUtcNow().UtcDateTime;
            foreach (var id in new[] { safe.MessageId, risky.MessageId })
            {
                var message = await db.EmailMessages.Include(m => m.Attempts).Include(m => m.Recipients).SingleAsync(m => m.Id == id);
                var attempt = message.StartAttempt(Guid.NewGuid(), "dead-worker", now);
                if (id == risky.MessageId)
                {
                    attempt.MarkCommitPoint(now);
                }
            }

            return await db.SaveChangesAsync();
        });

        engine.Clock.Advance(TimeSpan.FromMinutes(1));
        await engine.ProcessOnceAsync("rescuer");

        Assert.Equal(EmailStatus.Accepted, (await engine.StatusAsync(safe.MessageId)).Status);
        Assert.Equal(EmailStatus.Unknown, (await engine.StatusAsync(risky.MessageId)).Status);
        Assert.Equal(new[] { "safe@example.test" }, engine.Server.Messages.SelectMany(m => m.Recipients).ToArray());
    }

    private Task<EngineHarness> StartAsync(Action<FakeSmtpServerOptions>? server = null) =>
        EngineHarness.StartAsync(_database.Register, server, initialize: SqliteDatabase.CreateSchemaAsync);
}

internal static class MimeTests
{
    public static EmailMessage CreateMessage(Guid configurationId, string idempotencyKey) =>
        EmailMessage.Create(
            Guid.NewGuid(),
            new SmtpEngine.Domain.ValueObjects.EmailMessageDraft
            {
                SmtpConfigurationId = configurationId,
                From = SmtpEngine.Domain.ValueObjects.EmailAddress.Parse("sender@example.test"),
                Subject = "duplicate",
                TextBody = "duplicate",
                IdempotencyKey = idempotencyKey,
                Recipients = [new SmtpEngine.Domain.ValueObjects.RecipientSpec(SmtpEngine.Domain.ValueObjects.EmailAddress.Parse("x@example.test"), null, RecipientKind.To)]
            },
            "tests.local",
            DateTime.UtcNow);
}
