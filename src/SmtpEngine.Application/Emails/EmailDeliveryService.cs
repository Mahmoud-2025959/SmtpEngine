using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Common;
using SmtpEngine.Application.Configurations;
using SmtpEngine.Application.Delivery;
using SmtpEngine.Application.Options;
using SmtpEngine.Domain.Entities;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Domain.Exceptions;

namespace SmtpEngine.Application.Emails;

/// <summary>Public entry point of the engine.</summary>
public interface IEmailDeliveryService
{
    /// <summary>Validates and persists the message, then queues it. The background worker performs the SMTP delivery.</summary>
    Task<SubmissionResult> SendEmailAsync(SendEmailRequest request, CancellationToken cancellationToken);

    /// <summary>Each message is validated independently; valid ones are queued in a single transaction.</summary>
    Task<BulkSubmissionResult> SendBulkAsync(IEnumerable<SendEmailRequest> requests, CancellationToken cancellationToken);

    /// <summary>Connects, negotiates TLS, authenticates and quits – without sending anything.</summary>
    Task<ConfigurationValidationResult> ValidateSmtpConfigurationAsync(Guid configurationId, CancellationToken cancellationToken);

    Task<DeliveryStatusDto> GetDeliveryStatusAsync(Guid messageId, CancellationToken cancellationToken);
}

public sealed class EmailDeliveryService : IEmailDeliveryService
{
    private const string MessageResource = "Email message";
    private const string ConfigurationResource = "SMTP configuration";

    private readonly ISmtpConfigurationRepository _configurations;
    private readonly IEmailDeliveryRepository _messages;
    private readonly IEmailQueue _queue;
    private readonly ISendEmailRequestValidator _validator;
    private readonly IMimeMessageBuilder _mimeBuilder;
    private readonly ISmtpTransport _transport;
    private readonly ISmtpEndpointFactory _endpointFactory;
    private readonly ISmtpErrorClassifier _classifier;
    private readonly IAuditTrail _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _clock;
    private readonly MessageOptions _options;
    private readonly ILogger<EmailDeliveryService> _logger;

    public EmailDeliveryService(
        ISmtpConfigurationRepository configurations,
        IEmailDeliveryRepository messages,
        IEmailQueue queue,
        ISendEmailRequestValidator validator,
        IMimeMessageBuilder mimeBuilder,
        ISmtpTransport transport,
        ISmtpEndpointFactory endpointFactory,
        ISmtpErrorClassifier classifier,
        IAuditTrail audit,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        IOptions<MessageOptions> options,
        ILogger<EmailDeliveryService> logger)
    {
        _configurations = configurations;
        _messages = messages;
        _queue = queue;
        _validator = validator;
        _mimeBuilder = mimeBuilder;
        _transport = transport;
        _endpointFactory = endpointFactory;
        _classifier = classifier;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<SubmissionResult> SendEmailAsync(SendEmailRequest request, CancellationToken cancellationToken)
    {
        var duplicate = await FindDuplicateAsync(request.IdempotencyKey, cancellationToken);
        if (duplicate is not null)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return duplicate;
        }

        var configuration = await ResolveConfigurationAsync(request.SmtpConfigurationId, cancellationToken);
        var message = CreateQueuedMessage(request, configuration);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Queued message {MessageId} for {RecipientCount} recipient(s) via configuration {Configuration}", message.Id, message.Recipients.Count, configuration.Name);
        return new SubmissionResult(message.Id, message.Status, IsDuplicate: false);
    }

    public async Task<BulkSubmissionResult> SendBulkAsync(IEnumerable<SendEmailRequest> requests, CancellationToken cancellationToken)
    {
        var items = requests.ToList();
        if (items.Count > _options.MaxMessagesPerBulkRequest)
        {
            throw new RequestValidationException($"A bulk request may contain at most {_options.MaxMessagesPerBulkRequest} messages.");
        }

        var results = new BulkItemResult[items.Count];
        var configurationCache = new Dictionary<Guid, SmtpConfiguration>();
        var keysInBatch = new Dictionary<string, Guid>(StringComparer.Ordinal);

        for (var index = 0; index < items.Count; index++)
        {
            results[index] = await SubmitBulkItemAsync(index, items[index], configurationCache, keysInBatch, cancellationToken);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        var succeeded = results.Count(r => r.Succeeded);
        return new BulkSubmissionResult(succeeded, results.Length - succeeded, results);
    }

    public async Task<ConfigurationValidationResult> ValidateSmtpConfigurationAsync(Guid configurationId, CancellationToken cancellationToken)
    {
        var configuration = await _configurations.GetByIdAsync(configurationId, cancellationToken)
            ?? throw new NotFoundException(ConfigurationResource, configurationId);

        var probe = await _transport.ProbeAsync(_endpointFactory.Create(configuration), cancellationToken);
        var category = _classifier.ClassifyProbe(probe);
        var error = probe.Succeeded ? null : probe.ErrorMessage ?? probe.LastReply?.ToString() ?? probe.FailureKind.ToString();

        configuration.RecordValidation(probe.Succeeded, error, Now());
        _audit.Record(AuditAction.ConfigurationValidated, EmailAuditLog.ConfigurationEntity, configurationId, probe.Succeeded ? "Validation succeeded." : $"Validation failed: {category} at {probe.StageReached}.");
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new ConfigurationValidationResult(
            configurationId,
            probe.Succeeded,
            probe.StageReached.ToString(),
            category,
            probe.LastReply?.Code,
            error,
            probe.TlsEstablished,
            probe.TlsProtocol,
            probe.Capabilities,
            (long)probe.Duration.TotalMilliseconds,
            probe.Transcript);
    }

    public async Task<DeliveryStatusDto> GetDeliveryStatusAsync(Guid messageId, CancellationToken cancellationToken)
    {
        var message = await _messages.GetByIdAsync(messageId, cancellationToken) ?? throw new NotFoundException(MessageResource, messageId);
        var queueItem = await _queue.GetByMessageIdAsync(messageId, cancellationToken);

        return new DeliveryStatusDto
        {
            MessageId = message.Id,
            Status = message.Status,
            StatusDescription = DeliveryStatusDescriptions.Describe(message.Status),
            IsFinal = message.IsFinal,
            AttemptCount = message.AttemptCount,
            LastSmtpCode = message.LastSmtpCode,
            LastErrorCategory = message.LastErrorCategory,
            LastError = message.LastError,
            CreatedAtUtc = message.CreatedAtUtc,
            AcceptedAtUtc = message.AcceptedAtUtc,
            NextAttemptAtUtc = message.Status is EmailStatus.Queued or EmailStatus.RetryScheduled && queueItem?.Status == QueueItemStatus.Pending ? queueItem.AvailableAtUtc : null,
            Recipients = message.Recipients.Select(r => new RecipientStatusDto(r.Address, r.Kind, r.Status, r.LastSmtpCode, r.LastSmtpResponse)).ToList(),
            Attempts = message.Attempts.OrderBy(a => a.AttemptNumber)
                .Select(a => new AttemptSummaryDto(a.AttemptNumber, a.StartedAtUtc, a.CompletedAtUtc, a.DurationMilliseconds, a.Outcome, a.ErrorCategory, a.SmtpCode, a.SmtpResponse, a.CommitPointReached))
                .ToList()
        };
    }

    private async Task<BulkItemResult> SubmitBulkItemAsync(
        int index,
        SendEmailRequest request,
        Dictionary<Guid, SmtpConfiguration> configurationCache,
        Dictionary<string, Guid> keysInBatch,
        CancellationToken cancellationToken)
    {
        try
        {
            if (request.IdempotencyKey is not null && keysInBatch.TryGetValue(request.IdempotencyKey, out var sameBatchId))
            {
                return new BulkItemResult(index, true, sameBatchId, true, []);
            }

            var duplicate = await FindDuplicateAsync(request.IdempotencyKey, cancellationToken);
            if (duplicate is not null)
            {
                return new BulkItemResult(index, true, duplicate.MessageId, true, []);
            }

            var configuration = await ResolveConfigurationCachedAsync(request.SmtpConfigurationId, configurationCache, cancellationToken);
            var message = CreateQueuedMessage(request, configuration);
            if (message.IdempotencyKey is not null)
            {
                keysInBatch[message.IdempotencyKey] = message.Id;
            }

            return new BulkItemResult(index, true, message.Id, false, []);
        }
        catch (RequestValidationException ex)
        {
            return new BulkItemResult(index, false, null, false, ex.Errors);
        }
        catch (Exception ex) when (ex is DomainException or NotFoundException)
        {
            return new BulkItemResult(index, false, null, false, [ex.Message]);
        }
    }

    private EmailMessage CreateQueuedMessage(SendEmailRequest request, SmtpConfiguration configuration)
    {
        var draft = _validator.ToDraft(request, configuration);
        var now = Now();
        var message = EmailMessage.Create(Guid.NewGuid(), draft, _options.MessageIdDomain, now);

        var mime = _mimeBuilder.Build(message);
        if (mime.SizeBytes > configuration.MaxMessageSizeBytes)
        {
            throw new RequestValidationException($"The encoded message is {mime.SizeBytes} bytes; configuration '{configuration.Name}' allows at most {configuration.MaxMessageSizeBytes} bytes.");
        }

        _messages.Add(message);
        _queue.Enqueue(EmailQueueItem.Create(Guid.NewGuid(), message.Id, now));
        _audit.Record(AuditAction.MessageQueued, EmailAuditLog.MessageEntity, message.Id, $"{message.Recipients.Count} recipient(s), {mime.SizeBytes} bytes, configuration {configuration.Name}.");
        return message;
    }

    private async Task<SubmissionResult?> FindDuplicateAsync(string? idempotencyKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return null;
        }

        var existing = await _messages.GetByIdempotencyKeyAsync(idempotencyKey.Trim(), cancellationToken);
        if (existing is null)
        {
            return null;
        }

        _audit.Record(AuditAction.DuplicateSubmissionIgnored, EmailAuditLog.MessageEntity, existing.Id, "Same idempotency key submitted again; original message returned.");
        return new SubmissionResult(existing.Id, existing.Status, IsDuplicate: true);
    }

    private async Task<SmtpConfiguration> ResolveConfigurationCachedAsync(Guid? requestedId, Dictionary<Guid, SmtpConfiguration> cache, CancellationToken cancellationToken)
    {
        if (requestedId is { } id && cache.TryGetValue(id, out var cached))
        {
            return cached;
        }

        var configuration = await ResolveConfigurationAsync(requestedId, cancellationToken);
        cache[configuration.Id] = configuration;
        return configuration;
    }

    private async Task<SmtpConfiguration> ResolveConfigurationAsync(Guid? requestedId, CancellationToken cancellationToken)
    {
        SmtpConfiguration? configuration;
        if (requestedId is { } id)
        {
            configuration = await _configurations.GetByIdAsync(id, cancellationToken) ?? throw new NotFoundException(ConfigurationResource, id);
        }
        else if (!string.IsNullOrWhiteSpace(_options.DefaultSmtpConfigurationName))
        {
            configuration = await _configurations.GetByNameAsync(_options.DefaultSmtpConfigurationName, cancellationToken)
                ?? throw new RequestValidationException($"The default SMTP configuration '{_options.DefaultSmtpConfigurationName}' does not exist.");
        }
        else
        {
            throw new RequestValidationException("No SMTP configuration was specified and no default is configured.");
        }

        if (!configuration.IsEnabled)
        {
            throw new RequestValidationException($"SMTP configuration '{configuration.Name}' is disabled.");
        }

        return configuration;
    }

    private DateTime Now() => _clock.GetUtcNow().UtcDateTime;
}

public static class DeliveryStatusDescriptions
{
    public static string Describe(EmailStatus status) => status switch
    {
        EmailStatus.Queued => "Waiting in the queue for a worker.",
        EmailStatus.Processing => "A worker is currently talking to the SMTP server.",
        EmailStatus.RetryScheduled => "A temporary failure occurred; another attempt is scheduled.",
        EmailStatus.Accepted => "Accepted by the SMTP server. This confirms hand-off to the server, not delivery to the recipient's inbox.",
        EmailStatus.PartiallyAccepted => "Accepted for some recipients and permanently refused for others. Not a confirmation of inbox delivery.",
        EmailStatus.Rejected => "Permanently rejected by the SMTP server; not retried automatically.",
        EmailStatus.Failed => "Failed because of an authentication or configuration problem; fix it and retry manually.",
        EmailStatus.DeadLettered => "All automatic retries were used up; the message is in the dead letter queue.",
        EmailStatus.Unknown => "The connection was lost after the message was submitted; the server may have accepted it. Review before retrying to avoid a duplicate.",
        EmailStatus.Cancelled => "Cancelled before delivery was attempted.",
        _ => status.ToString()
    };
}
