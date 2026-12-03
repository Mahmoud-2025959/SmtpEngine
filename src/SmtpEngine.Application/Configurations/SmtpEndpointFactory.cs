using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Smtp;
using SmtpEngine.Domain.Entities;

namespace SmtpEngine.Application.Configurations;

public interface ISmtpEndpointFactory
{
    SmtpEndpoint Create(SmtpConfiguration configuration);
}

/// <summary>
/// Turns a stored configuration into a runtime endpoint. This is the only place a password is decrypted,
/// and the plaintext lives only inside the returned object for the duration of the session.
/// </summary>
public sealed class SmtpEndpointFactory : ISmtpEndpointFactory
{
    private const string FallbackClientHostName = "localhost";

    private readonly ICredentialProtector _protector;

    public SmtpEndpointFactory(ICredentialProtector protector)
    {
        _protector = protector;
    }

    public SmtpEndpoint Create(SmtpConfiguration configuration) => new()
    {
        ConfigurationId = configuration.Id,
        ConfigurationVersion = configuration.UpdatedAtUtc.Ticks,
        Host = configuration.Host,
        Port = configuration.Port,
        TlsMode = configuration.TlsMode,
        AuthMechanism = configuration.AuthMechanism,
        Credentials = configuration.HasCredentials
            ? new SmtpCredentials(configuration.Username!, _protector.Unprotect(configuration.EncryptedPassword!))
            : null,
        ConnectionTimeout = TimeSpan.FromSeconds(configuration.ConnectionTimeoutSeconds),
        CommandTimeout = TimeSpan.FromSeconds(configuration.CommandTimeoutSeconds),
        ClientHostName = configuration.ClientHostName ?? ResolveMachineHostName(),
        MaxMessageSizeBytes = configuration.MaxMessageSizeBytes,
        MaxConcurrentConnections = configuration.MaxConcurrentConnections,
        MaxMessagesPerConnection = configuration.MaxMessagesPerConnection,
        IdleConnectionTimeout = TimeSpan.FromSeconds(configuration.IdleConnectionTimeoutSeconds),
        MaxMessagesPerMinute = configuration.MaxMessagesPerMinute,
        PinnedCertificateThumbprint = configuration.PinnedCertificateThumbprint
    };

    /// <summary>EHLO needs a domain-like argument; machine names with odd characters fall back to "localhost".</summary>
    private static string ResolveMachineHostName()
    {
        var name = Environment.MachineName;
        return !string.IsNullOrWhiteSpace(name) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.')
            ? name.ToLowerInvariant()
            : FallbackClientHostName;
    }
}
