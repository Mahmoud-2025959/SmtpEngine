using System.Text;
using SmtpEngine.Application.Smtp;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Infrastructure.Smtp.Protocol;

namespace SmtpEngine.Infrastructure.Smtp.Authentication;

/// <summary>Strategy for one SASL mechanism (RFC 4954). Implementations must mark every credential-bearing line as redacted.</summary>
public interface ISmtpAuthenticator
{
    SmtpAuthMechanism Mechanism { get; }

    /// <summary>The keyword advertised in the EHLO "AUTH" line.</summary>
    string Keyword { get; }

    Task<SmtpReply> AuthenticateAsync(ISmtpCommandExecutor executor, SmtpCredentials credentials, CancellationToken cancellationToken);
}

/// <summary>
/// AUTH PLAIN (RFC 4616): one base64 message "authzid NUL authcid NUL passwd", sent as the initial response.
/// If the server ignores the initial response and asks with an empty 334, the payload is sent on its own line.
/// </summary>
public sealed class PlainAuthenticator : ISmtpAuthenticator
{
    private const char Separator = '\0';

    public SmtpAuthMechanism Mechanism => SmtpAuthMechanism.Plain;

    public string Keyword => SaslMechanism.Plain;

    public async Task<SmtpReply> AuthenticateAsync(ISmtpCommandExecutor executor, SmtpCredentials credentials, CancellationToken cancellationToken)
    {
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Separator}{credentials.Username}{Separator}{credentials.Password}"));
        var reply = await executor.ExecuteAsync($"{SmtpCommand.Auth} {Keyword} {payload}", $"{SmtpCommand.Auth} {Keyword} {TranscriptText.Redacted}", cancellationToken);

        if (reply.Code == SmtpReplyCode.AuthenticationChallenge)
        {
            reply = await executor.ExecuteAsync(payload, TranscriptText.Redacted, cancellationToken);
        }

        return SmtpAuthentication.EnsureSucceeded(reply, Keyword);
    }
}

/// <summary>
/// AUTH LOGIN (de-facto standard): the server asks "Username:" then "Password:" (base64 encoded 334 prompts),
/// the client answers each with a base64 value.
/// </summary>
public sealed class LoginAuthenticator : ISmtpAuthenticator
{
    public SmtpAuthMechanism Mechanism => SmtpAuthMechanism.Login;

    public string Keyword => SaslMechanism.Login;

    public async Task<SmtpReply> AuthenticateAsync(ISmtpCommandExecutor executor, SmtpCredentials credentials, CancellationToken cancellationToken)
    {
        var reply = await executor.ExecuteAsync($"{SmtpCommand.Auth} {Keyword}", null, cancellationToken);
        if (reply.Code != SmtpReplyCode.AuthenticationChallenge)
        {
            return SmtpAuthentication.EnsureSucceeded(reply, Keyword);
        }

        reply = await executor.ExecuteAsync(ToBase64(credentials.Username), TranscriptText.Redacted, cancellationToken);
        if (reply.Code != SmtpReplyCode.AuthenticationChallenge)
        {
            return SmtpAuthentication.EnsureSucceeded(reply, Keyword);
        }

        reply = await executor.ExecuteAsync(ToBase64(credentials.Password), TranscriptText.Redacted, cancellationToken);
        return SmtpAuthentication.EnsureSucceeded(reply, Keyword);
    }

    private static string ToBase64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
}

internal static class SmtpAuthentication
{
    public static SmtpReply EnsureSucceeded(SmtpReply reply, string mechanism) =>
        reply.Code == SmtpReplyCode.AuthenticationSucceeded
            ? reply
            : throw new SmtpSessionException(SmtpFailureKind.UnexpectedReply, $"AUTH {mechanism} failed: {reply}", reply);
}

/// <summary>Resolves the strategy for a configured mechanism.</summary>
public interface ISmtpAuthenticatorFactory
{
    ISmtpAuthenticator Get(SmtpAuthMechanism mechanism);
}

public sealed class SmtpAuthenticatorFactory : ISmtpAuthenticatorFactory
{
    private readonly IReadOnlyDictionary<SmtpAuthMechanism, ISmtpAuthenticator> _authenticators;

    public SmtpAuthenticatorFactory(IEnumerable<ISmtpAuthenticator> authenticators)
    {
        _authenticators = authenticators.ToDictionary(a => a.Mechanism);
    }

    public ISmtpAuthenticator Get(SmtpAuthMechanism mechanism) =>
        _authenticators.TryGetValue(mechanism, out var authenticator)
            ? authenticator
            : throw new SmtpSessionException(SmtpFailureKind.AuthMechanismNotSupported, $"No authenticator is registered for {mechanism}.");
}
