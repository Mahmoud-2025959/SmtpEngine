using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Common;
using SmtpEngine.Domain.Entities;
using SmtpEngine.Domain.Enums;

namespace SmtpEngine.Application.Emails;

/// <summary>Operator actions on individual messages: cancel, manual retry, dead-letter requeue.</summary>
public interface IEmailOperationsService
{
    /// <summary>Only possible while the message waits in the queue; never while a worker holds it.</summary>
    Task<DeliveryStatusDto> CancelAsync(Guid messageId, CancellationToken cancellationToken);

    /// <param name="acceptPossibleDuplicate">Required for messages in Unknown state, which may already have been accepted.</param>
    Task<DeliveryStatusDto> RetryAsync(Guid messageId, bool acceptPossibleDuplicate, CancellationToken cancellationToken);

    Task<DeliveryStatusDto> RequeueDeadLetterAsync(Guid deadLetterId, CancellationToken cancellationToken);
}

public sealed class EmailOperationsService : IEmailOperationsService
{
    private const string MessageResource = "Email message";
    private const string DeadLetterResource = "Dead letter entry";
    private const string QueueItemMissing = "The message has no queue entry.";

    private readonly IEmailDeliveryRepository _messages;
    private readonly IEmailQueue _queue;
    private readonly IDeadLetterRepository _deadLetters;
    private readonly IEmailDeliveryService _deliveryService;
    private readonly IActorContext _actor;
    private readonly IAuditTrail _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _clock;

    public EmailOperationsService(
        IEmailDeliveryRepository messages,
        IEmailQueue queue,
        IDeadLetterRepository deadLetters,
        IEmailDeliveryService deliveryService,
        IActorContext actor,
        IAuditTrail audit,
        IUnitOfWork unitOfWork,
        TimeProvider clock)
    {
        _messages = messages;
        _queue = queue;
        _deadLetters = deadLetters;
        _deliveryService = deliveryService;
        _actor = actor;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<DeliveryStatusDto> CancelAsync(Guid messageId, CancellationToken cancellationToken)
    {
        var (message, queueItem) = await LoadAsync(messageId, cancellationToken);
        var now = Now();
        message.Cancel(now);
        queueItem.Cancel(now);
        _audit.Record(AuditAction.MessageCancelled, EmailAuditLog.MessageEntity, messageId);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return await _deliveryService.GetDeliveryStatusAsync(messageId, cancellationToken);
    }

    public async Task<DeliveryStatusDto> RetryAsync(Guid messageId, bool acceptPossibleDuplicate, CancellationToken cancellationToken)
    {
        var (message, queueItem) = await LoadAsync(messageId, cancellationToken);
        var previousStatus = message.Status;
        var now = Now();
        message.PrepareManualRetry(acceptPossibleDuplicate, now);
        queueItem.Requeue(now);

        var deadLetter = await _deadLetters.GetActiveByMessageIdAsync(messageId, cancellationToken);
        deadLetter?.MarkRequeued(_actor.ActorName, now);

        _audit.Record(AuditAction.MessageManuallyRetried, EmailAuditLog.MessageEntity, messageId, $"Previous status {previousStatus}; possible duplicate accepted: {acceptPossibleDuplicate}.");
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return await _deliveryService.GetDeliveryStatusAsync(messageId, cancellationToken);
    }

    public async Task<DeliveryStatusDto> RequeueDeadLetterAsync(Guid deadLetterId, CancellationToken cancellationToken)
    {
        var deadLetter = await _deadLetters.GetByIdAsync(deadLetterId, cancellationToken) ?? throw new NotFoundException(DeadLetterResource, deadLetterId);
        if (deadLetter.IsRequeued)
        {
            throw new ConflictException("This dead-letter entry was already requeued.");
        }

        var (message, queueItem) = await LoadAsync(deadLetter.EmailMessageId, cancellationToken);
        var now = Now();
        message.PrepareManualRetry(acceptPossibleDuplicate: false, now);
        queueItem.Requeue(now);
        deadLetter.MarkRequeued(_actor.ActorName, now);
        _audit.Record(AuditAction.MessageRequeuedFromDeadLetter, EmailAuditLog.MessageEntity, message.Id, $"Dead letter {deadLetterId}.");
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return await _deliveryService.GetDeliveryStatusAsync(message.Id, cancellationToken);
    }

    private async Task<(EmailMessage Message, EmailQueueItem QueueItem)> LoadAsync(Guid messageId, CancellationToken cancellationToken)
    {
        var message = await _messages.GetByIdAsync(messageId, cancellationToken) ?? throw new NotFoundException(MessageResource, messageId);
        var queueItem = await _queue.GetByMessageIdAsync(messageId, cancellationToken) ?? throw new ConflictException(QueueItemMissing);
        return (message, queueItem);
    }

    private DateTime Now() => _clock.GetUtcNow().UtcDateTime;
}
