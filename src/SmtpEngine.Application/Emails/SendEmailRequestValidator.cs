using Microsoft.Extensions.Options;
using SmtpEngine.Application.Common;
using SmtpEngine.Application.Options;
using SmtpEngine.Application.Security;
using SmtpEngine.Domain.Common;
using SmtpEngine.Domain.Entities;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Domain.Exceptions;
using SmtpEngine.Domain.ValueObjects;

namespace SmtpEngine.Application.Emails;

public interface ISendEmailRequestValidator
{
    /// <summary>Validates the whole request and returns a domain draft, or throws with every error found.</summary>
    EmailMessageDraft ToDraft(SendEmailRequest request, SmtpConfiguration configuration);
}

/// <summary>
/// Input validation at the system boundary: addresses, header injection (CR/LF), recipient limits,
/// attachment count / size / extension / content signature.
/// </summary>
public sealed class SendEmailRequestValidator : ISendEmailRequestValidator
{
    private const string InlineMediaTypePrefix = "image/";

    private readonly MessageOptions _options;
    private readonly HashSet<string> _blockedExtensions;

    public SendEmailRequestValidator(IOptions<MessageOptions> options)
    {
        _options = options.Value;
        _blockedExtensions = new HashSet<string>(_options.BlockedAttachmentExtensions, StringComparer.OrdinalIgnoreCase);
    }

    public EmailMessageDraft ToDraft(SendEmailRequest request, SmtpConfiguration configuration)
    {
        var errors = new List<string>();

        var from = ParseAddress(request.From?.Address ?? configuration.SenderAddress, "From", errors);
        CheckSenderDomain(from, configuration, errors);
        var fromName = request.From is null ? configuration.SenderDisplayName : request.From.Name;
        CheckNoLineBreaks(fromName, "From display name", errors);
        var replyTo = request.ReplyTo is null ? null : ParseAddress(request.ReplyTo.Address, "Reply-To", errors);

        var recipients = new List<RecipientSpec>();
        CollectRecipients(request.To, RecipientKind.To, recipients, errors);
        CollectRecipients(request.Cc, RecipientKind.Cc, recipients, errors);
        CollectRecipients(request.Bcc, RecipientKind.Bcc, recipients, errors);

        if (recipients.Count == 0 && errors.Count == 0)
        {
            errors.Add("At least one To, Cc or Bcc recipient is required.");
        }

        if (recipients.Count > _options.MaxRecipientsPerMessage)
        {
            errors.Add($"A message may have at most {_options.MaxRecipientsPerMessage} recipients.");
        }

        CheckNoLineBreaks(request.Subject, "Subject", errors);
        if (string.IsNullOrEmpty(request.TextBody) && string.IsNullOrEmpty(request.HtmlBody))
        {
            errors.Add("A plain-text body, an HTML body, or both are required.");
        }

        var headers = CollectHeaders(request.Headers, errors);
        var attachments = CollectAttachments(request.Attachments, errors);

        if (errors.Count > 0)
        {
            throw new RequestValidationException(errors);
        }

        return new EmailMessageDraft
        {
            SmtpConfigurationId = configuration.Id,
            From = from!,
            FromDisplayName = fromName,
            ReplyTo = replyTo,
            Subject = request.Subject ?? string.Empty,
            TextBody = request.TextBody,
            HtmlBody = request.HtmlBody,
            Recipients = recipients,
            Attachments = attachments,
            Headers = headers,
            IdempotencyKey = request.IdempotencyKey
        };
    }

    private static EmailAddress? ParseAddress(string? value, string field, List<string> errors)
    {
        if (EmailAddress.TryParse(value, out var address, out var error))
        {
            return address;
        }

        errors.Add($"{field}: {error}");
        return null;
    }

    private void CheckSenderDomain(EmailAddress? from, SmtpConfiguration configuration, List<string> errors)
    {
        if (from is null || !_options.RestrictFromToSenderDomain)
        {
            return;
        }

        var allowedDomain = EmailAddress.Parse(configuration.SenderAddress).Domain;
        if (!string.Equals(from.Domain, allowedDomain, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"From: '{from.Value}' is not in the sender domain '{allowedDomain}' of configuration '{configuration.Name}'.");
        }
    }

    private static void CheckNoLineBreaks(string? value, string field, List<string> errors)
    {
        if (value is not null && Guard.ContainsLineBreakOrNull(value))
        {
            errors.Add($"{field} must not contain CR, LF or NUL characters (header injection attempt).");
        }
    }

    private static void CollectRecipients(IReadOnlyList<AddressDto>? source, RecipientKind kind, List<RecipientSpec> target, List<string> errors)
    {
        foreach (var dto in source ?? [])
        {
            var address = ParseAddress(dto.Address, kind.ToString(), errors);
            CheckNoLineBreaks(dto.Name, $"{kind} display name", errors);
            if (address is not null)
            {
                target.Add(new RecipientSpec(address, dto.Name, kind));
            }
        }
    }

    private static List<CustomHeader> CollectHeaders(IReadOnlyDictionary<string, string>? source, List<string> errors)
    {
        var headers = new List<CustomHeader>();
        foreach (var (name, value) in source ?? new Dictionary<string, string>())
        {
            try
            {
                headers.Add(new CustomHeader(name, value));
            }
            catch (DomainException ex)
            {
                errors.Add(ex.Message);
            }
        }

        return headers;
    }

    private List<AttachmentSpec> CollectAttachments(IReadOnlyList<AttachmentDto>? source, List<string> errors)
    {
        var attachments = new List<AttachmentSpec>();
        var items = source ?? [];
        if (items.Count > _options.MaxAttachmentCount)
        {
            errors.Add($"A message may have at most {_options.MaxAttachmentCount} attachments.");
            return attachments;
        }

        long total = 0;
        foreach (var dto in items)
        {
            var name = dto.FileName ?? string.Empty;
            var size = dto.Content?.LongLength ?? 0;
            total += size;

            if (size == 0)
            {
                errors.Add($"Attachment '{name}' is empty.");
                continue;
            }

            if (size > _options.MaxAttachmentSizeBytes)
            {
                errors.Add($"Attachment '{name}' is {size} bytes; the limit is {_options.MaxAttachmentSizeBytes} bytes.");
                continue;
            }

            if (_blockedExtensions.Contains(Path.GetExtension(name)))
            {
                errors.Add($"Attachment '{name}' has a blocked file type.");
                continue;
            }

            if (dto.IsInline && !(dto.ContentType ?? string.Empty).StartsWith(InlineMediaTypePrefix, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"Inline attachment '{name}' must be an image.");
                continue;
            }

            var contentError = AttachmentContentInspector.Inspect(name, dto.ContentType ?? string.Empty, dto.Content!);
            if (contentError is not null)
            {
                errors.Add(contentError);
                continue;
            }

            attachments.Add(new AttachmentSpec(name, dto.ContentType ?? string.Empty, dto.Content!, dto.IsInline, dto.ContentId));
        }

        if (total > _options.MaxTotalAttachmentSizeBytes)
        {
            errors.Add($"Attachments total {total} bytes; the limit is {_options.MaxTotalAttachmentSizeBytes} bytes.");
        }

        return attachments;
    }
}
