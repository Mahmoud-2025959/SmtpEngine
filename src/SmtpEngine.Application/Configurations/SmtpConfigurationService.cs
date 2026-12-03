using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Common;
using SmtpEngine.Domain.Entities;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Domain.ValueObjects;

namespace SmtpEngine.Application.Configurations;

/// <summary>Sensible defaults for a new configuration (any value can be overridden per configuration).</summary>
public static class SmtpConfigurationDefaults
{
    private const long Megabyte = 1024 * 1024;

    public const int ConnectionTimeoutSeconds = 30;
    public const int CommandTimeoutSeconds = 60;
    public const long MaxMessageSizeBytes = 25 * Megabyte;
    public const int MaxConcurrentConnections = 4;
    public const int MaxMessagesPerConnection = 100;
    public const int IdleConnectionTimeoutSeconds = 60;
    public const int MaxMessagesPerMinute = 600;
}

/// <summary>Create / update payload. <see cref="Password"/> is write-only: it is encrypted immediately and never returned.</summary>
public sealed record SmtpConfigurationRequest
{
    public required string Name { get; init; }
    public required string Host { get; init; }
    public required int Port { get; init; }
    public string? Username { get; init; }
    public string? Password { get; init; }
    public TlsMode TlsMode { get; init; } = TlsMode.StartTls;
    public SmtpAuthMechanism AuthMechanism { get; init; } = SmtpAuthMechanism.Login;
    public int ConnectionTimeoutSeconds { get; init; } = SmtpConfigurationDefaults.ConnectionTimeoutSeconds;
    public int CommandTimeoutSeconds { get; init; } = SmtpConfigurationDefaults.CommandTimeoutSeconds;
    public required string SenderAddress { get; init; }
    public string? SenderDisplayName { get; init; }
    public long MaxMessageSizeBytes { get; init; } = SmtpConfigurationDefaults.MaxMessageSizeBytes;
    public int MaxConcurrentConnections { get; init; } = SmtpConfigurationDefaults.MaxConcurrentConnections;
    public int MaxMessagesPerConnection { get; init; } = SmtpConfigurationDefaults.MaxMessagesPerConnection;
    public int IdleConnectionTimeoutSeconds { get; init; } = SmtpConfigurationDefaults.IdleConnectionTimeoutSeconds;
    public int MaxMessagesPerMinute { get; init; } = SmtpConfigurationDefaults.MaxMessagesPerMinute;
    public string? ClientHostName { get; init; }
    public string? PinnedCertificateThumbprint { get; init; }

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
}

/// <summary>Read model of a configuration. Contains no secret – only whether a password is set.</summary>
public sealed record SmtpConfigurationDto(
    Guid Id,
    string Name,
    string Host,
    int Port,
    string? Username,
    bool HasPassword,
    TlsMode TlsMode,
    SmtpAuthMechanism AuthMechanism,
    int ConnectionTimeoutSeconds,
    int CommandTimeoutSeconds,
    string SenderAddress,
    string? SenderDisplayName,
    long MaxMessageSizeBytes,
    int MaxConcurrentConnections,
    int MaxMessagesPerConnection,
    int IdleConnectionTimeoutSeconds,
    int MaxMessagesPerMinute,
    string? ClientHostName,
    string? PinnedCertificateThumbprint,
    bool IsEnabled,
    DateTime? LastValidatedAtUtc,
    bool? LastValidationSucceeded,
    string? LastValidationError,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc)
{
    public static SmtpConfigurationDto From(SmtpConfiguration c) => new(
        c.Id, c.Name, c.Host, c.Port, c.Username, c.EncryptedPassword is not null, c.TlsMode, c.AuthMechanism,
        c.ConnectionTimeoutSeconds, c.CommandTimeoutSeconds, c.SenderAddress, c.SenderDisplayName, c.MaxMessageSizeBytes,
        c.MaxConcurrentConnections, c.MaxMessagesPerConnection, c.IdleConnectionTimeoutSeconds, c.MaxMessagesPerMinute,
        c.ClientHostName, c.PinnedCertificateThumbprint, c.IsEnabled, c.LastValidatedAtUtc, c.LastValidationSucceeded,
        c.LastValidationError, c.CreatedAtUtc, c.UpdatedAtUtc);
}

public interface ISmtpConfigurationService
{
    Task<SmtpConfigurationDto> CreateAsync(SmtpConfigurationRequest request, CancellationToken cancellationToken);

    Task<SmtpConfigurationDto> UpdateAsync(Guid id, SmtpConfigurationRequest request, CancellationToken cancellationToken);

    Task ChangePasswordAsync(Guid id, string newPassword, CancellationToken cancellationToken);

    Task<SmtpConfigurationDto> SetEnabledAsync(Guid id, bool enabled, CancellationToken cancellationToken);

    Task<SmtpConfigurationDto> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<SmtpConfigurationDto>> ListAsync(CancellationToken cancellationToken);
}

public sealed class SmtpConfigurationService : ISmtpConfigurationService
{
    private const string ResourceName = "SMTP configuration";

    private readonly ISmtpConfigurationRepository _repository;
    private readonly ICredentialProtector _protector;
    private readonly IAuditTrail _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _clock;

    public SmtpConfigurationService(
        ISmtpConfigurationRepository repository,
        ICredentialProtector protector,
        IAuditTrail audit,
        IUnitOfWork unitOfWork,
        TimeProvider clock)
    {
        _repository = repository;
        _protector = protector;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<SmtpConfigurationDto> CreateAsync(SmtpConfigurationRequest request, CancellationToken cancellationToken)
    {
        if (await _repository.NameExistsAsync(request.Name, null, cancellationToken))
        {
            throw new ConflictException($"An SMTP configuration named '{request.Name}' already exists.");
        }

        var configuration = SmtpConfiguration.Create(Guid.NewGuid(), request.ToDetails(), Encrypt(request.Password), Now());
        _repository.Add(configuration);
        _audit.Record(AuditAction.ConfigurationCreated, EmailAuditLog.ConfigurationEntity, configuration.Id, $"{configuration.Name} → {configuration.Host}:{configuration.Port} ({configuration.TlsMode}, {configuration.AuthMechanism})");
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return SmtpConfigurationDto.From(configuration);
    }

    public async Task<SmtpConfigurationDto> UpdateAsync(Guid id, SmtpConfigurationRequest request, CancellationToken cancellationToken)
    {
        var configuration = await LoadAsync(id, cancellationToken);
        if (await _repository.NameExistsAsync(request.Name, id, cancellationToken))
        {
            throw new ConflictException($"An SMTP configuration named '{request.Name}' already exists.");
        }

        configuration.Update(request.ToDetails(), Encrypt(request.Password), Now());
        _audit.Record(AuditAction.ConfigurationUpdated, EmailAuditLog.ConfigurationEntity, id, request.Password is null ? "Settings updated." : "Settings and password updated.");
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return SmtpConfigurationDto.From(configuration);
    }

    public async Task ChangePasswordAsync(Guid id, string newPassword, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(newPassword))
        {
            throw new RequestValidationException("The new password must not be empty.");
        }

        var configuration = await LoadAsync(id, cancellationToken);
        configuration.ChangePassword(_protector.Protect(newPassword), Now());
        _audit.Record(AuditAction.ConfigurationPasswordChanged, EmailAuditLog.ConfigurationEntity, id);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public async Task<SmtpConfigurationDto> SetEnabledAsync(Guid id, bool enabled, CancellationToken cancellationToken)
    {
        var configuration = await LoadAsync(id, cancellationToken);
        if (enabled)
        {
            configuration.Enable(Now());
        }
        else
        {
            configuration.Disable(Now());
        }

        _audit.Record(enabled ? AuditAction.ConfigurationEnabled : AuditAction.ConfigurationDisabled, EmailAuditLog.ConfigurationEntity, id);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return SmtpConfigurationDto.From(configuration);
    }

    public async Task<SmtpConfigurationDto> GetAsync(Guid id, CancellationToken cancellationToken) =>
        SmtpConfigurationDto.From(await LoadAsync(id, cancellationToken));

    public async Task<IReadOnlyList<SmtpConfigurationDto>> ListAsync(CancellationToken cancellationToken) =>
        (await _repository.ListAsync(cancellationToken)).Select(SmtpConfigurationDto.From).ToList();

    private async Task<SmtpConfiguration> LoadAsync(Guid id, CancellationToken cancellationToken) =>
        await _repository.GetByIdAsync(id, cancellationToken) ?? throw new NotFoundException(ResourceName, id);

    private string? Encrypt(string? password) => string.IsNullOrEmpty(password) ? null : _protector.Protect(password);

    private DateTime Now() => _clock.GetUtcNow().UtcDateTime;
}
