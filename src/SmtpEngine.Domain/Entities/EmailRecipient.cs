using SmtpEngine.Domain.Common;
using SmtpEngine.Domain.Enums;

namespace SmtpEngine.Domain.Entities;

/// <summary>One envelope recipient. BCC recipients are in the envelope (RCPT TO) but never in the headers.</summary>
public sealed class EmailRecipient : Entity
{
    private EmailRecipient()
    {
    }

    internal EmailRecipient(Guid id, Guid emailMessageId, string address, string? displayName, RecipientKind kind, DateTime nowUtc)
        : base(id, nowUtc)
    {
        EmailMessageId = emailMessageId;
        Address = address;
        DisplayName = displayName;
        Kind = kind;
        Status = RecipientDeliveryStatus.Pending;
    }

    public Guid EmailMessageId { get; private set; }
    public string Address { get; private set; } = string.Empty;
    public string? DisplayName { get; private set; }
    public RecipientKind Kind { get; private set; }
    public RecipientDeliveryStatus Status { get; private set; }
    public int? LastSmtpCode { get; private set; }
    public string? LastSmtpResponse { get; private set; }

    public void RecordResult(RecipientDeliveryStatus status, int? smtpCode, string? response, DateTime nowUtc)
    {
        Status = status;
        LastSmtpCode = smtpCode;
        LastSmtpResponse = Text.TruncateOrNull(response, DomainLimits.MaxSmtpResponseLength);
        Touch(nowUtc);
    }

    /// <summary>Automatic retries only re-send to pending / deferred recipients; a manual retry may include rejected ones.</summary>
    internal void ResetForRetry(bool includeRejected, DateTime nowUtc)
    {
        var reset = Status == RecipientDeliveryStatus.Deferred || (includeRejected && Status == RecipientDeliveryStatus.Rejected);
        if (!reset)
        {
            return;
        }

        Status = RecipientDeliveryStatus.Pending;
        Touch(nowUtc);
    }
}
