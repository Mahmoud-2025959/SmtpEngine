using SmtpEngine.Application.Smtp;
using SmtpEngine.Domain.Enums;

namespace SmtpEngine.Application.Delivery;

public interface ISmtpErrorClassifier
{
    SmtpClassification Classify(SmtpTransactionResult result);

    SmtpErrorCategory ClassifyProbe(SmtpProbeResult result);
}

/// <summary>The single decision of what an SMTP transaction outcome means for the message.</summary>
public sealed record SmtpClassification(
    DeliveryOutcome Outcome,
    SmtpErrorCategory Category,
    int? SmtpCode,
    string? EnhancedStatusCode,
    string? ResponseText,
    string Reason)
{
    /// <summary>Only transient and network problems are retried automatically.</summary>
    public bool IsRetryable => Category is SmtpErrorCategory.Transient or SmtpErrorCategory.Network;
}

/// <summary>
/// Centralized SMTP response / failure classifier.
/// <list type="bullet">
/// <item>2xx after DATA → Accepted (by the server – not proof of inbox delivery).</item>
/// <item>Failure after the end-of-data marker without a reply → Unknown outcome (never auto-retried).</item>
/// <item>4xx → Transient. 5xx → Permanent, except AUTH codes (Authentication) and 5xx before MAIL FROM (Configuration).</item>
/// <item>Socket / DNS / timeout before the commit point → Network (safe to retry: nothing was accepted).</item>
/// <item>TLS certificate / capability problems → Configuration (retrying cannot fix them).</item>
/// </list>
/// </summary>
public sealed class SmtpErrorClassifier : ISmtpErrorClassifier
{
    public SmtpClassification Classify(SmtpTransactionResult result)
    {
        if (result.MessageAccepted)
        {
            return ClassifyAccepted(result);
        }

        // An explicit reply to the end-of-data marker (even a 4xx/5xx) is a definitive answer; only silence is unknown.
        if (result.CommitPointReached && result.FailureKind != SmtpFailureKind.UnexpectedReply)
        {
            return Build(DeliveryOutcome.Unknown, SmtpErrorCategory.UnknownOutcome, result,
                "The connection failed after the message body was submitted and before the server's final reply. " +
                "The server may have accepted the message, so it is not retried automatically.");
        }

        return result.FailureKind switch
        {
            SmtpFailureKind.UnexpectedReply or SmtpFailureKind.AllRecipientsRejected when result.LastReply is not null => ClassifyReply(result, result.LastReply),
            SmtpFailureKind.Timeout or SmtpFailureKind.ConnectionLost or SmtpFailureKind.ConnectionRefused
                or SmtpFailureKind.HostNotFound or SmtpFailureKind.ProtocolViolation or SmtpFailureKind.Cancelled or SmtpFailureKind.CheckpointFailed =>
                Build(DeliveryOutcome.TransientFailure, SmtpErrorCategory.Network, result, Describe(result)),
            SmtpFailureKind.TlsCertificateInvalid or SmtpFailureKind.TlsNotSupportedByServer or SmtpFailureKind.TlsHandshakeFailed
                or SmtpFailureKind.AuthMechanismNotSupported or SmtpFailureKind.InsecureAuthenticationRefused =>
                Build(DeliveryOutcome.Failed, SmtpErrorCategory.Configuration, result, Describe(result)),
            SmtpFailureKind.MessageTooLarge =>
                Build(DeliveryOutcome.Rejected, SmtpErrorCategory.Permanent, result, Describe(result)),
            _ => Build(DeliveryOutcome.Failed, SmtpErrorCategory.UnknownOutcome, result, Describe(result))
        };
    }

    public SmtpErrorCategory ClassifyProbe(SmtpProbeResult result)
    {
        if (result.Succeeded)
        {
            return SmtpErrorCategory.None;
        }

        var asTransaction = new SmtpTransactionResult
        {
            StageReached = result.StageReached,
            FailureKind = result.FailureKind,
            LastReply = result.LastReply,
            ErrorMessage = result.ErrorMessage,
            Transcript = result.Transcript
        };
        return Classify(asTransaction).Category;
    }

    private static SmtpClassification ClassifyAccepted(SmtpTransactionResult result)
    {
        var rejected = result.RecipientReplies.Where(r => !r.Accepted).ToList();
        if (rejected.Count == 0)
        {
            return Build(DeliveryOutcome.Accepted, SmtpErrorCategory.None, result, "Accepted by the SMTP server (this is not confirmation of inbox delivery).");
        }

        // Some recipients deferred with 4xx: the accepted ones are done, the deferred ones are retried.
        var anyDeferred = rejected.Any(r => r.Reply.IsTransientNegative);
        return Build(
            DeliveryOutcome.PartiallyAccepted,
            anyDeferred ? SmtpErrorCategory.Transient : SmtpErrorCategory.Permanent,
            result,
            $"Accepted for {result.RecipientReplies.Count - rejected.Count} recipient(s); refused for {rejected.Count}: " +
            string.Join("; ", rejected.Select(r => $"{r.Address} → {r.Reply.Code}")));
    }

    private static SmtpClassification ClassifyReply(SmtpTransactionResult result, SmtpReply reply)
    {
        if (result.FailureKind == SmtpFailureKind.AllRecipientsRejected)
        {
            var anyTransient = result.RecipientReplies.Any(r => r.Reply.IsTransientNegative);
            return anyTransient
                ? Build(DeliveryOutcome.TransientFailure, SmtpErrorCategory.Transient, result, "All recipients were refused; at least one temporarily.")
                : Build(DeliveryOutcome.Rejected, SmtpErrorCategory.Permanent, result, "All recipients were permanently refused.");
        }

        if (SmtpReplyCode.IsAuthenticationFailure(reply.Code))
        {
            return Build(DeliveryOutcome.Failed, SmtpErrorCategory.Authentication, result, $"Authentication failed ({reply.Code}).");
        }

        if (reply.IsTransientNegative)
        {
            return Build(DeliveryOutcome.TransientFailure, SmtpErrorCategory.Transient, result, $"Temporary failure at {result.StageReached} ({reply.Code}).");
        }

        if (reply.IsPermanentNegative)
        {
            var beforeTransaction = result.StageReached < SmtpTransactionStage.MailFrom;
            return beforeTransaction
                ? Build(DeliveryOutcome.Failed, SmtpErrorCategory.Configuration, result, $"Server refused the session setup at {result.StageReached} ({reply.Code}).")
                : Build(DeliveryOutcome.Rejected, SmtpErrorCategory.Permanent, result, $"Permanent rejection at {result.StageReached} ({reply.Code}).");
        }

        return Build(DeliveryOutcome.Failed, SmtpErrorCategory.UnknownOutcome, result, $"Unexpected reply at {result.StageReached} ({reply.Code}).");
    }

    private static string Describe(SmtpTransactionResult result) =>
        $"{result.FailureKind} at {result.StageReached}" + (result.ErrorMessage is null ? string.Empty : $": {result.ErrorMessage}");

    private static SmtpClassification Build(DeliveryOutcome outcome, SmtpErrorCategory category, SmtpTransactionResult result, string reason) =>
        new(outcome, category, result.LastReply?.Code, result.LastReply?.EnhancedStatusCode, result.LastReply?.Text, reason);
}
