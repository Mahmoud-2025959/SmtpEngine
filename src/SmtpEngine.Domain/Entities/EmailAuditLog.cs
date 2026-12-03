using SmtpEngine.Domain.Common;
using SmtpEngine.Domain.Enums;

namespace SmtpEngine.Domain.Entities;

/// <summary>Append-only audit trail. Details are free text and must never contain secrets.</summary>
public sealed class EmailAuditLog : Entity
{
    public const string ConfigurationEntity = "SmtpConfiguration";
    public const string MessageEntity = "EmailMessage";

    private EmailAuditLog()
    {
    }

    private EmailAuditLog(Guid id, DateTime nowUtc)
        : base(id, nowUtc)
    {
    }

    public AuditAction Action { get; private set; }
    public string EntityType { get; private set; } = string.Empty;
    public Guid EntityId { get; private set; }
    public string Actor { get; private set; } = string.Empty;
    public string? Details { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }

    public static EmailAuditLog Create(Guid id, AuditAction action, string entityType, Guid entityId, string actor, string? details, DateTime nowUtc) =>
        new(Guard.NotEmpty(id, nameof(id)), nowUtc)
        {
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            Actor = Text.Truncate(Guard.NotNullOrWhiteSpace(actor, nameof(actor)), DomainLimits.MaxActorLength),
            Details = Text.TruncateOrNull(details, DomainLimits.MaxErrorMessageLength),
            OccurredAtUtc = nowUtc
        };
}
