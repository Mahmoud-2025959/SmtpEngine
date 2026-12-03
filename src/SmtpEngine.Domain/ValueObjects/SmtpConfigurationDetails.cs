using SmtpEngine.Domain.Common;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Domain.Exceptions;

namespace SmtpEngine.Domain.ValueObjects;

/// <summary>
/// Every non-secret setting of an SMTP configuration, validated as one unit.
/// The password is never part of this object; it travels separately and only in encrypted form.
/// </summary>
public sealed record SmtpConfigurationDetails
{
    public required string Name { get; init; }
    public required string Host { get; init; }
    public required int Port { get; init; }
    public string? Username { get; init; }
    public required TlsMode TlsMode { get; init; }
    public required SmtpAuthMechanism AuthMechanism { get; init; }
    public required int ConnectionTimeoutSeconds { get; init; }
    public required int CommandTimeoutSeconds { get; init; }
    public required string SenderAddress { get; init; }
    public string? SenderDisplayName { get; init; }
    public required long MaxMessageSizeBytes { get; init; }
    public required int MaxConcurrentConnections { get; init; }
    public required int MaxMessagesPerConnection { get; init; }
    public required int IdleConnectionTimeoutSeconds { get; init; }
    public required int MaxMessagesPerMinute { get; init; }

    /// <summary>Domain announced in EHLO. Falls back to the machine name when empty.</summary>
    public string? ClientHostName { get; init; }

    /// <summary>
    /// Optional SHA-256 thumbprint for an internal server that uses a private / self-signed certificate.
    /// The certificate is still validated (host name, validity period); only an untrusted chain is tolerated
    /// and only when the presented certificate matches this exact thumbprint. Validation is never disabled.
    /// </summary>
    public string? PinnedCertificateThumbprint { get; init; }

    public bool RequiresCredentials => AuthMechanism != SmtpAuthMechanism.None;

    public SmtpConfigurationDetails Validated()
    {
        Guard.MaxLength(Guard.NotNullOrWhiteSpace(Name, nameof(Name)), DomainLimits.MaxConfigurationNameLength, nameof(Name));
        Guard.NoLineBreaks(Guard.MaxLength(Guard.NotNullOrWhiteSpace(Host, nameof(Host)), DomainLimits.MaxHostLength, nameof(Host)), nameof(Host));
        Guard.InRange(Port, DomainLimits.MinPort, DomainLimits.MaxPort, nameof(Port));
        Guard.NoLineBreaks(Username, nameof(Username));
        Guard.NoLineBreaks(SenderDisplayName, nameof(SenderDisplayName));
        Guard.NoLineBreaks(ClientHostName, nameof(ClientHostName));
        Guard.NoLineBreaks(PinnedCertificateThumbprint, nameof(PinnedCertificateThumbprint));
        EmailAddress.Parse(SenderAddress);

        Guard.InRange(ConnectionTimeoutSeconds, SmtpConfigurationLimits.MinTimeoutSeconds, SmtpConfigurationLimits.MaxConnectionTimeoutSeconds, nameof(ConnectionTimeoutSeconds));
        Guard.InRange(CommandTimeoutSeconds, SmtpConfigurationLimits.MinTimeoutSeconds, SmtpConfigurationLimits.MaxCommandTimeoutSeconds, nameof(CommandTimeoutSeconds));
        Guard.Positive(MaxMessageSizeBytes, nameof(MaxMessageSizeBytes));
        Guard.InRange(MaxConcurrentConnections, 1, SmtpConfigurationLimits.MaxConcurrentConnections, nameof(MaxConcurrentConnections));
        Guard.InRange(MaxMessagesPerConnection, 1, SmtpConfigurationLimits.MaxMessagesPerConnection, nameof(MaxMessagesPerConnection));
        Guard.InRange(IdleConnectionTimeoutSeconds, SmtpConfigurationLimits.MinTimeoutSeconds, SmtpConfigurationLimits.MaxIdleTimeoutSeconds, nameof(IdleConnectionTimeoutSeconds));
        Guard.InRange(MaxMessagesPerMinute, 1, SmtpConfigurationLimits.MaxMessagesPerMinute, nameof(MaxMessagesPerMinute));

        if (RequiresCredentials && string.IsNullOrWhiteSpace(Username))
        {
            throw new DomainException($"{nameof(Username)} is required when an authentication mechanism is configured.");
        }

        if (RequiresCredentials && TlsMode == TlsMode.None)
        {
            throw new DomainException("Credentials must never be sent over an unencrypted connection. Use StartTls or ImplicitTls.");
        }

        return this;
    }
}

public static class SmtpConfigurationLimits
{
    public const int MinTimeoutSeconds = 1;
    public const int MaxConnectionTimeoutSeconds = 300;
    public const int MaxCommandTimeoutSeconds = 600;
    public const int MaxIdleTimeoutSeconds = 3600;
    public const int MaxConcurrentConnections = 100;
    public const int MaxMessagesPerConnection = 1000;
    public const int MaxMessagesPerMinute = 100_000;
}
