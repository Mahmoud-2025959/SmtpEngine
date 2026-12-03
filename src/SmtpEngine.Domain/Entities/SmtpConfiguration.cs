using SmtpEngine.Domain.Common;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Domain.Exceptions;
using SmtpEngine.Domain.ValueObjects;

namespace SmtpEngine.Domain.Entities;

/// <summary>
/// A named SMTP endpoint (local relay, company server, Gmail, Microsoft 365, ...).
/// Nothing provider-specific is hard-coded: every behavior is driven by these settings.
/// </summary>
public sealed class SmtpConfiguration : Entity
{
    private SmtpConfiguration()
    {
    }

    private SmtpConfiguration(Guid id, DateTime nowUtc)
        : base(id, nowUtc)
    {
    }

    public string Name { get; private set; } = string.Empty;
    public string Host { get; private set; } = string.Empty;
    public int Port { get; private set; }
    public string? Username { get; private set; }

    /// <summary>AES-GCM ciphertext of the password (versioned envelope, base64). Never the plain value.</summary>
    public string? EncryptedPassword { get; private set; }

    public TlsMode TlsMode { get; private set; }
    public SmtpAuthMechanism AuthMechanism { get; private set; }
    public int ConnectionTimeoutSeconds { get; private set; }
    public int CommandTimeoutSeconds { get; private set; }
    public string SenderAddress { get; private set; } = string.Empty;
    public string? SenderDisplayName { get; private set; }
    public long MaxMessageSizeBytes { get; private set; }
    public int MaxConcurrentConnections { get; private set; }
    public int MaxMessagesPerConnection { get; private set; }
    public int IdleConnectionTimeoutSeconds { get; private set; }
    public int MaxMessagesPerMinute { get; private set; }
    public string? ClientHostName { get; private set; }
    public string? PinnedCertificateThumbprint { get; private set; }
    public bool IsEnabled { get; private set; }

    public DateTime? LastValidatedAtUtc { get; private set; }
    public bool? LastValidationSucceeded { get; private set; }
    public string? LastValidationError { get; private set; }

    public bool HasCredentials => AuthMechanism != SmtpAuthMechanism.None;

    public static SmtpConfiguration Create(Guid id, SmtpConfigurationDetails details, string? encryptedPassword, DateTime nowUtc)
    {
        var configuration = new SmtpConfiguration(Guard.NotEmpty(id, nameof(id)), nowUtc) { IsEnabled = true };
        configuration.Apply(details.Validated(), encryptedPassword, nowUtc);
        return configuration;
    }

    public void Update(SmtpConfigurationDetails details, string? newEncryptedPassword, DateTime nowUtc) =>
        Apply(details.Validated(), newEncryptedPassword ?? EncryptedPassword, nowUtc);

    public void ChangePassword(string encryptedPassword, DateTime nowUtc)
    {
        EncryptedPassword = Guard.NotNullOrWhiteSpace(encryptedPassword, nameof(encryptedPassword));
        Touch(nowUtc);
    }

    public void Enable(DateTime nowUtc)
    {
        IsEnabled = true;
        Touch(nowUtc);
    }

    public void Disable(DateTime nowUtc)
    {
        IsEnabled = false;
        Touch(nowUtc);
    }

    public void RecordValidation(bool succeeded, string? error, DateTime nowUtc)
    {
        LastValidatedAtUtc = nowUtc;
        LastValidationSucceeded = succeeded;
        LastValidationError = Text.TruncateOrNull(error, DomainLimits.MaxErrorMessageLength);
        Touch(nowUtc);
    }

    public SmtpConfigurationDetails ToDetails() => new()
    {
        Name = Name,
        Host = Host,
        Port = Port,
        Username = Username,
        TlsMode = TlsMode,
        AuthMechanism = AuthMechanism,
        ConnectionTimeoutSeconds = ConnectionTimeoutSeconds,
        CommandTimeoutSeconds = CommandTimeoutSeconds,
        SenderAddress = SenderAddress,
        SenderDisplayName = SenderDisplayName,
        MaxMessageSizeBytes = MaxMessageSizeBytes,
        MaxConcurrentConnections = MaxConcurrentConnections,
        MaxMessagesPerConnection = MaxMessagesPerConnection,
        IdleConnectionTimeoutSeconds = IdleConnectionTimeoutSeconds,
        MaxMessagesPerMinute = MaxMessagesPerMinute,
        ClientHostName = ClientHostName,
        PinnedCertificateThumbprint = PinnedCertificateThumbprint
    };

    private void Apply(SmtpConfigurationDetails details, string? encryptedPassword, DateTime nowUtc)
    {
        if (details.RequiresCredentials && string.IsNullOrWhiteSpace(encryptedPassword))
        {
            throw new DomainException("A password is required when an authentication mechanism is configured.");
        }

        Name = details.Name.Trim();
        Host = details.Host.Trim();
        Port = details.Port;
        Username = details.RequiresCredentials ? details.Username : null;
        EncryptedPassword = details.RequiresCredentials ? encryptedPassword : null;
        TlsMode = details.TlsMode;
        AuthMechanism = details.AuthMechanism;
        ConnectionTimeoutSeconds = details.ConnectionTimeoutSeconds;
        CommandTimeoutSeconds = details.CommandTimeoutSeconds;
        SenderAddress = EmailAddress.Parse(details.SenderAddress).Value;
        SenderDisplayName = details.SenderDisplayName;
        MaxMessageSizeBytes = details.MaxMessageSizeBytes;
        MaxConcurrentConnections = details.MaxConcurrentConnections;
        MaxMessagesPerConnection = details.MaxMessagesPerConnection;
        IdleConnectionTimeoutSeconds = details.IdleConnectionTimeoutSeconds;
        MaxMessagesPerMinute = details.MaxMessagesPerMinute;
        ClientHostName = string.IsNullOrWhiteSpace(details.ClientHostName) ? null : details.ClientHostName.Trim();
        PinnedCertificateThumbprint = string.IsNullOrWhiteSpace(details.PinnedCertificateThumbprint)
            ? null
            : details.PinnedCertificateThumbprint.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        Touch(nowUtc);
    }
}
