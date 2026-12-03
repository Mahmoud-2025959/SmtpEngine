using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Common;
using SmtpEngine.Application.Configurations;
using SmtpEngine.Application.Options;
using SmtpEngine.Application.Smtp;
using SmtpEngine.Domain.Entities;
using SmtpEngine.Domain.Enums;

namespace SmtpEngine.Application.Delivery;

public enum HandleOutcome
{
    Delivered = 0,
    RetryScheduled = 1,
    Finalized = 2,
    DeadLettered = 3,
    Deferred = 4,
    Skipped = 5
}

public interface IMessageDeliveryHandler
{
    /// <summary>Processes one claimed queue item end to end. Must run in its own DI scope (own DbContext).</summary>
    Task<HandleOutcome> HandleAsync(QueueClaim claim, string workerId, CancellationToken cancellationToken);
}

/// <summary>
/// One delivery attempt for one message:
/// verify lease → start attempt (persisted) → build MIME → SMTP transaction → classify → retry / DLQ / finalize.
/// </summary>
public sealed class MessageDeliveryHandler : IMessageDeliveryHandler
{
    private readonly IEmailQueue _queue;
    private readonly IEmailDeliveryRepository _messages;
    private readonly ISmtpConfigurationRepository _configurations;
    private readonly IDeadLetterRepository _deadLetters;
    private readonly IMimeMessageBuilder _mimeBuilder;
    private readonly ISmtpTransport _transport;
    private readonly ISmtpEndpointFactory _endpointFactory;
    private readonly ISmtpRateLimiter _rateLimiter;
    private readonly ISmtpErrorClassifier _classifier;
    private readonly IRetryPolicy _retryPolicy;
    private readonly IAuditTrail _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _clock;
    private readonly QueueOptions _queueOptions;
    private readonly ILogger<MessageDeliveryHandler> _logger;

    public MessageDeliveryHandler(
        IEmailQueue queue,
        IEmailDeliveryRepository messages,
        ISmtpConfigurationRepository configurations,
        IDeadLetterRepository deadLetters,
        IMimeMessageBuilder mimeBuilder,
        ISmtpTransport transport,
        ISmtpEndpointFactory endpointFactory,
        ISmtpRateLimiter rateLimiter,
        ISmtpErrorClassifier classifier,
        IRetryPolicy retryPolicy,
        IAuditTrail audit,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        IOptions<QueueOptions> queueOptions,
        ILogger<MessageDeliveryHandler> logger)
    {
        _queue = queue;
        _messages = messages;
        _configurations = configurations;
        _deadLetters = deadLetters;
        _mimeBuilder = mimeBuilder;
        _transport = transport;
        _endpointFactory = endpointFactory;
        _rateLimiter = rateLimiter;
        _classifier = classifier;
        _retryPolicy = retryPolicy;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _queueOptions = queueOptions.Value;
        _logger = logger;
    }

    public async Task<HandleOutcome> HandleAsync(QueueClaim claim, string workerId, CancellationToken cancellationToken)
    {
        var queueItem = await _queue.GetByMessageIdAsync(claim.MessageId, cancellationToken);
        if (queueItem is null || !queueItem.IsHeldBy(claim.LeaseToken))
        {
            _logger.LogWarning("Lease for message {MessageId} is no longer held by {WorkerId}; skipping.", claim.MessageId, workerId);
            return HandleOutcome.Skipped;
        }

        var message = await _messages.GetByIdAsync(claim.MessageId, cancellationToken);
        if (message is null || message.IsFinal || !message.PendingRecipients.Any())
        {
            // Idempotency: a message that already reached a final state is never sent again.
            queueItem.Complete(claim.LeaseToken, Now());
            await _unitOfWork.SaveChangesAsync(CancellationToken.None);
            _logger.LogInformation("Message {MessageId} is already final ({Status}); queue item completed without sending.", claim.MessageId, message?.Status);
            return HandleOutcome.Skipped;
        }

        var configuration = await _configurations.GetByIdAsync(message.SmtpConfigurationId, cancellationToken);
        if (configuration is null)
        {
            message.MarkFailed(null, "The SMTP configuration no longer exists.", SmtpErrorCategory.Configuration, Now());
            queueItem.Complete(claim.LeaseToken, Now());
            await _unitOfWork.SaveChangesAsync(CancellationToken.None);
            return HandleOutcome.Finalized;
        }

        if (!configuration.IsEnabled)
        {
            var now = Now();
            queueItem.ScheduleRetry(claim.LeaseToken, now.AddSeconds(_queueOptions.DisabledConfigurationDelaySeconds), now);
            await _unitOfWork.SaveChangesAsync(CancellationToken.None);
            _logger.LogInformation("Configuration {Configuration} is disabled; message {MessageId} deferred without consuming an attempt.", configuration.Name, message.Id);
            return HandleOutcome.Deferred;
        }

        return await DeliverAsync(message, queueItem, configuration, claim.LeaseToken, workerId, cancellationToken);
    }

    private async Task<HandleOutcome> DeliverAsync(
        EmailMessage message,
        EmailQueueItem queueItem,
        SmtpConfiguration configuration,
        Guid leaseToken,
        string workerId,
        CancellationToken cancellationToken)
    {
        var attempt = message.StartAttempt(Guid.NewGuid(), workerId, Now());
        await _unitOfWork.SaveChangesAsync(CancellationToken.None);

        var mime = _mimeBuilder.Build(message);
        var envelope = new SmtpEnvelope(message.FromAddress, message.PendingRecipients.Select(r => r.Address).ToList(), mime.RequiresSmtpUtf8);
        var endpoint = _endpointFactory.Create(configuration);
        var checkpoint = new AttemptCheckpoint(attempt, _unitOfWork, _clock);

        SmtpTransactionResult result;
        using (await _rateLimiter.AcquireAsync(configuration.Id, configuration.MaxMessagesPerMinute, cancellationToken))
        {
            result = await _transport.SendAsync(endpoint, envelope, mime.Content, checkpoint, cancellationToken);
        }

        var classification = _classifier.Classify(result);
        var now = Now();
        RecordRecipientResults(message, result, now);
        attempt.Complete(
            new DeliveryAttemptResult(
                classification.Outcome,
                classification.Category,
                classification.SmtpCode,
                classification.EnhancedStatusCode,
                classification.ResponseText,
                classification.Outcome is DeliveryOutcome.Accepted ? null : classification.Reason,
                result.Transcript,
                result.CommitPointReached),
            now);

        var handled = ApplyClassification(message, queueItem, leaseToken, classification, now);
        await _unitOfWork.SaveChangesAsync(CancellationToken.None);

        _logger.LogInformation(
            "Message {MessageId} attempt {Attempt}: {Outcome} ({Category}, SMTP {Code}) in {Duration} ms → {Handled}",
            message.Id, attempt.AttemptNumber, classification.Outcome, classification.Category, classification.SmtpCode, (long)result.Duration.TotalMilliseconds, handled);
        return handled;
    }

    private HandleOutcome ApplyClassification(EmailMessage message, EmailQueueItem queueItem, Guid leaseToken, SmtpClassification classification, DateTime now)
    {
        switch (classification.Outcome)
        {
            case DeliveryOutcome.Accepted:
                message.MarkAccepted(partially: false, classification.SmtpCode ?? SmtpReplyCode.Ok, now);
                queueItem.Complete(leaseToken, now);
                _audit.Record(AuditAction.MessageAccepted, EmailAuditLog.MessageEntity, message.Id, classification.ResponseText);
                return HandleOutcome.Delivered;

            case DeliveryOutcome.PartiallyAccepted when classification.Category == SmtpErrorCategory.Permanent:
                message.MarkAccepted(partially: true, classification.SmtpCode ?? SmtpReplyCode.Ok, now);
                queueItem.Complete(leaseToken, now);
                _audit.Record(AuditAction.MessageAccepted, EmailAuditLog.MessageEntity, message.Id, classification.Reason);
                return HandleOutcome.Delivered;

            case DeliveryOutcome.Unknown:
                message.MarkUnknown(classification.Reason, now);
                queueItem.Complete(leaseToken, now);
                _audit.Record(AuditAction.MessageUnknownOutcome, EmailAuditLog.MessageEntity, message.Id, classification.Reason);
                return HandleOutcome.Finalized;

            default:
                return ApplyFailure(message, queueItem, leaseToken, classification, now);
        }
    }

    private HandleOutcome ApplyFailure(EmailMessage message, EmailQueueItem queueItem, Guid leaseToken, SmtpClassification classification, DateTime now)
    {
        var decision = _retryPolicy.Decide(classification.Category, message.AttemptCount);
        switch (decision.Action)
        {
            case RetryAction.Retry:
                var nextAttemptAt = now.Add(decision.Delay);
                message.ScheduleRetry(classification.SmtpCode, classification.Reason, classification.Category, now);
                queueItem.ScheduleRetry(leaseToken, nextAttemptAt, now);
                _audit.Record(AuditAction.MessageRetryScheduled, EmailAuditLog.MessageEntity, message.Id, $"Attempt {message.AttemptCount} failed ({classification.SmtpCode}); next attempt at {nextAttemptAt:O}.");
                return HandleOutcome.RetryScheduled;

            case RetryAction.DeadLetter:
                message.MarkDeadLettered(classification.SmtpCode, classification.Reason, classification.Category, now);
                queueItem.Complete(leaseToken, now);
                _deadLetters.Add(DeadLetterMessage.Create(Guid.NewGuid(), message, classification.Reason, classification.Category, classification.SmtpCode, now));
                _audit.Record(AuditAction.MessageDeadLettered, EmailAuditLog.MessageEntity, message.Id, $"Retries exhausted after {message.AttemptCount} attempt(s).");
                return HandleOutcome.DeadLettered;

            default:
                if (classification.Category == SmtpErrorCategory.Permanent)
                {
                    // Recipients accepted at RCPT TO but refused at the end of DATA are refused too.
                    foreach (var recipient in message.PendingRecipients.ToList())
                    {
                        recipient.RecordResult(RecipientDeliveryStatus.Rejected, classification.SmtpCode, classification.ResponseText, now);
                    }

                    message.MarkRejected(classification.SmtpCode, classification.Reason, classification.Category, now);
                    _audit.Record(AuditAction.MessageRejected, EmailAuditLog.MessageEntity, message.Id, classification.Reason);
                }
                else
                {
                    message.MarkFailed(classification.SmtpCode, classification.Reason, classification.Category, now);
                    _audit.Record(AuditAction.MessageFailed, EmailAuditLog.MessageEntity, message.Id, $"{classification.Category}: {classification.Reason}");
                }

                queueItem.Complete(leaseToken, now);
                return HandleOutcome.Finalized;
        }
    }

    private static void RecordRecipientResults(EmailMessage message, SmtpTransactionResult result, DateTime now)
    {
        foreach (var reply in result.RecipientReplies)
        {
            var recipient = message.Recipients.FirstOrDefault(r => string.Equals(r.Address, reply.Address, StringComparison.OrdinalIgnoreCase));
            if (recipient is null)
            {
                continue;
            }

            var status = reply.Reply switch
            {
                { IsPositiveCompletion: true } when result.MessageAccepted => RecipientDeliveryStatus.Accepted,
                { IsPositiveCompletion: true } => RecipientDeliveryStatus.Pending,
                { IsTransientNegative: true } => RecipientDeliveryStatus.Deferred,
                _ => RecipientDeliveryStatus.Rejected
            };
            recipient.RecordResult(status, reply.Reply.Code, reply.Reply.Text, now);
        }
    }

    private DateTime Now() => _clock.GetUtcNow().UtcDateTime;

    /// <summary>Persists the commit point before the end-of-data marker is sent.</summary>
    private sealed class AttemptCheckpoint : IDeliveryCheckpoint
    {
        private readonly EmailDeliveryAttempt _attempt;
        private readonly IUnitOfWork _unitOfWork;
        private readonly TimeProvider _clock;

        public AttemptCheckpoint(EmailDeliveryAttempt attempt, IUnitOfWork unitOfWork, TimeProvider clock)
        {
            _attempt = attempt;
            _unitOfWork = unitOfWork;
            _clock = clock;
        }

        public async Task MarkCommitPointAsync(CancellationToken cancellationToken)
        {
            _attempt.MarkCommitPoint(_clock.GetUtcNow().UtcDateTime);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }
}
