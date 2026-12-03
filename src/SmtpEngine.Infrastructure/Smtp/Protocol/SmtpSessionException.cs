using SmtpEngine.Application.Smtp;

namespace SmtpEngine.Infrastructure.Smtp.Protocol;

/// <summary>Any failure inside an SMTP session: a negative reply, a timeout, a broken socket, a TLS problem.</summary>
public sealed class SmtpSessionException : Exception
{
    public SmtpSessionException(SmtpFailureKind kind, string message, SmtpReply? reply = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
        Reply = reply;
    }

    public SmtpSessionException()
        : this(SmtpFailureKind.ProtocolViolation, "SMTP session failure.")
    {
    }

    public SmtpSessionException(string message)
        : this(SmtpFailureKind.ProtocolViolation, message)
    {
    }

    public SmtpSessionException(string message, Exception innerException)
        : this(SmtpFailureKind.ProtocolViolation, message, null, innerException)
    {
    }

    public SmtpFailureKind Kind { get; }

    public SmtpReply? Reply { get; }

    /// <summary>After these failures the connection is in an undefined state and must not be reused.</summary>
    public bool ConnectionUnusable => Kind is not (SmtpFailureKind.UnexpectedReply or SmtpFailureKind.AllRecipientsRejected or SmtpFailureKind.MessageTooLarge)
        || Reply?.Code == SmtpReplyCode.ServiceUnavailable;

    public static SmtpSessionException Unexpected(string command, SmtpReply reply) =>
        new(SmtpFailureKind.UnexpectedReply, $"Unexpected reply to {command}: {reply}", reply);
}
