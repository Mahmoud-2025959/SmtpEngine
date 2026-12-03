using System.Globalization;
using System.Text;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Domain.Entities;
using SmtpEngine.Domain.Enums;

namespace SmtpEngine.Infrastructure.Mime;

/// <summary>
/// Builds an RFC 5322 message with MIME structure, without any MIME library:
/// <code>
/// multipart/mixed                     (only when there are regular attachments)
/// ├── multipart/related               (only when there are inline images)
/// │   ├── multipart/alternative       (only when both text and HTML exist)
/// │   │   ├── text/plain; charset=utf-8   base64
/// │   │   └── text/html;  charset=utf-8   base64   ← last = preferred
/// │   └── image/png  Content-ID: &lt;logo&gt;   inline, base64
/// └── application/pdf                 attachment, base64
/// </code>
/// Every header is 7-bit (RFC 2047 / 2231 for non-ASCII), every body part is base64, so no SMTPUTF8 or 8BITMIME is needed.
/// BCC recipients never appear in the headers.
/// </summary>
public sealed class MimeMessageBuilder : IMimeMessageBuilder
{
    private const string FileNameParameter = "filename";
    private const string NameParameter = "name";
    private const string ParameterSeparator = ";\r\n ";

    public MimeBuildResult Build(EmailMessage message)
    {
        var root = BuildBody(message);
        var writer = new MimeWriter();
        foreach (var header in BuildTopLevelHeaders(message))
        {
            writer.WriteLine(header);
        }

        root.WriteTo(writer);
        return new MimeBuildResult(writer.ToArray(), RequiresSmtpUtf8: false);
    }

    private static IEnumerable<string> BuildTopLevelHeaders(EmailMessage message)
    {
        yield return MimeHeaderEncoder.Field(MimeHeader.Date, message.CreatedAtUtc.ToString(MimeValue.RfcDateFormat, CultureInfo.InvariantCulture));
        yield return MimeHeaderEncoder.Field(MimeHeader.From, MimeHeaderEncoder.EncodeMailbox(message.FromAddress, message.FromDisplayName));

        if (message.ReplyToAddress is not null)
        {
            yield return MimeHeaderEncoder.Field(MimeHeader.ReplyTo, MimeHeaderEncoder.EncodeMailbox(message.ReplyToAddress, null));
        }

        var to = Mailboxes(message, RecipientKind.To);
        if (to.Count > 0)
        {
            yield return MimeHeaderEncoder.Field(MimeHeader.To, MimeHeaderEncoder.EncodeMailboxList(to));
        }

        var cc = Mailboxes(message, RecipientKind.Cc);
        if (cc.Count > 0)
        {
            yield return MimeHeaderEncoder.Field(MimeHeader.Cc, MimeHeaderEncoder.EncodeMailboxList(cc));
        }

        yield return MimeHeaderEncoder.Field(MimeHeader.Subject, MimeHeaderEncoder.EncodeUnstructured(MimeHeader.Subject, message.Subject));
        yield return MimeHeaderEncoder.Field(MimeHeader.MessageId, message.MessageIdHeader);
        yield return MimeHeaderEncoder.Field(MimeHeader.MimeVersion, MimeValue.MimeVersion);

        foreach (var header in message.Headers)
        {
            yield return MimeHeaderEncoder.Field(header.Name, MimeHeaderEncoder.EncodeUnstructured(header.Name, header.Value));
        }
    }

    private static List<(string Address, string? DisplayName)> Mailboxes(EmailMessage message, RecipientKind kind) =>
        message.Recipients.Where(r => r.Kind == kind).Select(r => (r.Address, r.DisplayName)).ToList();

    private static MimeEntity BuildBody(EmailMessage message)
    {
        var content = BuildContent(message.TextBody, message.HtmlBody);

        var inline = message.Attachments.Where(a => a.IsInline).ToList();
        if (inline.Count > 0)
        {
            var related = new MimeMultipart(MimeValue.MultipartRelated, RootContentType(message));
            related.Add(content);
            inline.ForEach(a => related.Add(BuildAttachment(a)));
            content = related;
        }

        var attachments = message.Attachments.Where(a => !a.IsInline).ToList();
        if (attachments.Count > 0)
        {
            var mixed = new MimeMultipart(MimeValue.MultipartMixed);
            mixed.Add(content);
            attachments.ForEach(a => mixed.Add(BuildAttachment(a)));
            content = mixed;
        }

        return content;
    }

    private static MimeEntity BuildContent(string? text, string? html)
    {
        var hasText = !string.IsNullOrEmpty(text);
        var hasHtml = !string.IsNullOrEmpty(html);
        if (hasText && hasHtml)
        {
            return new MimeMultipart(MimeValue.MultipartAlternative)
                .Add(TextPart(MimeValue.TextPlain, text!))
                .Add(TextPart(MimeValue.TextHtml, html!));
        }

        return hasHtml ? TextPart(MimeValue.TextHtml, html!) : TextPart(MimeValue.TextPlain, text ?? string.Empty);
    }

    private static string RootContentType(EmailMessage message) =>
        !string.IsNullOrEmpty(message.TextBody) && !string.IsNullOrEmpty(message.HtmlBody)
            ? MimeValue.MultipartAlternative
            : string.IsNullOrEmpty(message.HtmlBody) ? MimeValue.TextPlain : MimeValue.TextHtml;

    private static MimeLeaf TextPart(string mediaType, string body) =>
        new($"{mediaType}; charset={MimeValue.Utf8Charset}", Encoding.UTF8.GetBytes(NormalizeLineEndings(body)));

    private static MimeLeaf BuildAttachment(EmailAttachment attachment)
    {
        var contentType = attachment.ContentType + ParameterSeparator + MimeHeaderEncoder.EncodeLegacyParameter(NameParameter, attachment.FileName);
        var leaf = new MimeLeaf(contentType, attachment.Content);
        var disposition = (attachment.IsInline ? MimeValue.Inline : MimeValue.Attachment) + ParameterSeparator + MimeHeaderEncoder.EncodeParameter(FileNameParameter, attachment.FileName);
        leaf.AddHeader(MimeHeader.ContentDisposition, disposition);
        if (attachment.IsInline)
        {
            leaf.AddHeader(MimeHeader.ContentId, $"<{attachment.ContentId}>");
        }

        return leaf;
    }

    /// <summary>Text bodies are canonicalized to CRLF before encoding (RFC 2046 §4.1.1).</summary>
    private static string NormalizeLineEndings(string body) =>
        body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace("\n", "\r\n", StringComparison.Ordinal);
}
