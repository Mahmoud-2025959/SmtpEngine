using Microsoft.Extensions.DependencyInjection;
using SmtpEngine.Tests.Support;

namespace SmtpEngine.Tests.Queue;

public sealed class InMemoryQueueProcessingTests : QueueProcessingTestsBase
{
    private readonly InMemoryStore _store = new();

    protected override Action<IServiceCollection> Persistence => services => services.AddInMemoryPersistence(_store);

    protected override Task<int> CountDeadLettersAsync(EngineHarness engine, Guid messageId) =>
        Task.FromResult(_store.Read(s => s.DeadLetters.Count(d => d.EmailMessageId == messageId && !d.IsRequeued)));

    protected override Task<Guid> FindDeadLetterIdAsync(EngineHarness engine, Guid messageId) =>
        Task.FromResult(_store.Read(s => s.DeadLetters.Single(d => d.EmailMessageId == messageId).Id));
}
