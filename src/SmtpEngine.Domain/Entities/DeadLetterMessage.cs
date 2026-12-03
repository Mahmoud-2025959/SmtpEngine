using SmtpEngine.Domain.Common;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Domain.Exceptions;

namespace SmtpEngine.Domain.Entities;

/// <summary>A message whose automatic retries were exhausted. Stays here until an operator requeues it.</summary>
public sealed class DeadLetterMessage : Entity
{
    private DeadLetterMessage()
    {
    }

    private DeadLetterMessage(Guid id, DateTime nowUtc)
        : base(id, nowUtc)
    {
    }

    public Guid EmailMessageId { get; private set; }
    public Guid SmtpConfigurationId { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public SmtpErrorCategory ErrorCategory { get; private set; }
    public int? LastSmtpCode { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTime DeadLetteredAtUtc { get; private set; }
    public DateTime? RequeuedAtUtc { get; private set; }
    public string? RequeuedBy { get; private set; }

    public bool IsRequeued => RequeuedAtUtc is not null;

    public static DeadLetterMessage Create(Guid id, EmailMessage message, string reason, SmtpErrorCategory category, int? lastSmtpCode, DateTime nowUtc) =>
        new(Guard.NotEmpty(id, nameof(id)), nowUtc)
        {
            EmailMessageId = message.Id,
            SmtpConfigurationId = message.SmtpConfigurationId,
            Reason = Text.Truncate(reason, DomainLimits.MaxErrorMessageLength),
            ErrorCategory = category,
            LastSmtpCode = lastSmtpCode,
            AttemptCount = message.AttemptCount,
            DeadLetteredAtUtc = nowUtc
        };

    public void MarkRequeued(string actor, DateTime nowUtc)
    {
        if (IsRequeued)
        {
            throw new InvalidStateException("This dead-letter entry was already requeued.");
        }

        RequeuedAtUtc = nowUtc;
        RequeuedBy = Text.Truncate(Guard.NotNullOrWhiteSpace(actor, nameof(actor)), DomainLimits.MaxActorLength);
        Touch(nowUtc);
    }
}
