using SmtpEngine.Application.Smtp;
using SmtpEngine.Infrastructure.Smtp.Authentication;
using SmtpEngine.Infrastructure.Smtp.Connection;
using SmtpEngine.Infrastructure.Smtp.Protocol;

namespace SmtpEngine.Infrastructure.Smtp.Client;

public interface ISmtpClientFactory
{
    ISmtpClient Create(SmtpEndpoint endpoint, SmtpTranscript transcript);
}

public sealed class SmtpClientFactory : ISmtpClientFactory
{
    private readonly ISmtpConnectionFactory _connectionFactory;
    private readonly ISmtpAuthenticatorFactory _authenticatorFactory;

    public SmtpClientFactory(ISmtpConnectionFactory connectionFactory, ISmtpAuthenticatorFactory authenticatorFactory)
    {
        _connectionFactory = connectionFactory;
        _authenticatorFactory = authenticatorFactory;
    }

    public ISmtpClient Create(SmtpEndpoint endpoint, SmtpTranscript transcript) =>
        new SmtpClientSession(endpoint, _connectionFactory, _authenticatorFactory, transcript);
}

/// <summary>Opening a session failed; carries the stage reached so the failure can be classified.</summary>
public sealed class SmtpSessionOpenException : Exception
{
    public SmtpSessionOpenException(SmtpTransactionStage stage, SmtpSessionException inner)
        : base(inner.Message, inner)
    {
        Stage = stage;
        Session = inner;
    }

    public SmtpSessionOpenException()
        : this(SmtpTransactionStage.NotStarted, new SmtpSessionException())
    {
    }

    public SmtpSessionOpenException(string message)
        : this(SmtpTransactionStage.NotStarted, new SmtpSessionException(message))
    {
    }

    public SmtpSessionOpenException(string message, Exception innerException)
        : this(SmtpTransactionStage.NotStarted, new SmtpSessionException(message, innerException))
    {
    }

    public SmtpTransactionStage Stage { get; }

    public SmtpSessionException Session { get; }
}
