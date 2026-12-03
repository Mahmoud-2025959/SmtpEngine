using SmtpEngine.Application.Abstractions;
using SmtpEngine.Domain.Entities;
using SmtpEngine.Domain.Enums;

namespace SmtpEngine.Application.Common;

public interface IAuditTrail
{
    /// <summary>Adds an audit entry to the current unit of work (saved together with the change it describes).</summary>
    void Record(AuditAction action, string entityType, Guid entityId, string? details = null);
}

public sealed class AuditTrail : IAuditTrail
{
    private readonly IAuditLogRepository _repository;
    private readonly IActorContext _actor;
    private readonly TimeProvider _clock;

    public AuditTrail(IAuditLogRepository repository, IActorContext actor, TimeProvider clock)
    {
        _repository = repository;
        _actor = actor;
        _clock = clock;
    }

    public void Record(AuditAction action, string entityType, Guid entityId, string? details = null) =>
        _repository.Add(EmailAuditLog.Create(Guid.NewGuid(), action, entityType, entityId, _actor.ActorName, details, _clock.GetUtcNow().UtcDateTime));
}
