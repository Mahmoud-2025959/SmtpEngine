using System.Text;
using SmtpEngine.Domain.Entities;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Domain.Exceptions;
using SmtpEngine.Domain.ValueObjects;
using SmtpEngine.Infrastructure.Mime;
using SmtpEngine.Tests.Support;
using Xunit;

namespace SmtpEngine.Tests.Mime;

public sealed class MimeMessageBuilderTests
{
    private static readonly byte[] TinyPng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
    private readonly MimeMessageBuilder _builder = new();

    [Fact]
    public void T10_HtmlAndPlainText_ProduceMultipartAlternativeWithHtmlLast()
    {
        var message = Create(d => d with { TextBody = "Plain version", HtmlBody = "<p>HTML <b>version</b></p>" });

        var root = ParsedMimePart.Parse(Build(message));

        Assert.Equal("1.0", root.Headers["MIME-Version"]);
        Assert.Equal("multipart/alternative", root.ContentType);
        Assert.Equal(2, root.Parts.Count);
        Assert.Equal("text/plain", root.Parts[0].ContentType);
        Assert.Equal("text/html", root.Parts[1].ContentType);
        Assert.Contains("charset=utf-8", root.Parts[1].Headers["Content-Type"]);
        Assert.Equal("Plain version", root.Parts[0].DecodedText);
        Assert.Equal("<p>HTML <b>version</b></p>", root.Parts[1].DecodedText);
    }

    [Fact]
    public void T10_HtmlOnly_IsASinglePart()
    {
        var message = Create(d => d with { TextBody = null, HtmlBody = "<h1>Only HTML</h1>" });

        var root = ParsedMimePart.Parse(Build(message));

        Assert.Equal("text/html", root.ContentType);
        Assert.Equal("<h1>Only HTML</h1>", root.DecodedText);
    }

    [Fact]
    public void T11_Attachment_IsBase64EncodedInMultipartMixed()
    {
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n" + new string('A', 300));
        var message = Create(d => d with
        {
            HtmlBody = "<p>See attached</p>",
            Attachments = [new AttachmentSpec("report.pdf", "application/pdf", pdf, false, null)]
        });

        var raw = Build(message);
        var root = ParsedMimePart.Parse(raw);

        Assert.Equal("multipart/mixed", root.ContentType);
        var attachment = root.Parts[1];
        Assert.Equal("application/pdf", attachment.ContentType);
        Assert.Equal("base64", attachment.Headers["Content-Transfer-Encoding"]);
        Assert.StartsWith("attachment", attachment.Headers["Content-Disposition"]);
        Assert.Contains("filename=\"report.pdf\"", attachment.Headers["Content-Disposition"]);
        Assert.Equal(pdf, attachment.DecodedBody);
        Assert.All(attachment.RawBody.Split("\r\n", StringSplitOptions.RemoveEmptyEntries), line => Assert.True(line.Length <= 76));
    }

    [Fact]
    public void T11_InlineImage_IsInMultipartRelatedWithContentId()
    {
        var message = Create(d => d with
        {
            TextBody = "Logo below",
            HtmlBody = "<img src=\"cid:logo123\">",
            Attachments = [new AttachmentSpec("logo.png", "image/png", TinyPng, true, "logo123")]
        });

        var root = ParsedMimePart.Parse(Build(message));

        Assert.Equal("multipart/related", root.ContentType);
        Assert.Contains("type=\"multipart/alternative\"", root.Headers["Content-Type"]);
        Assert.Equal("multipart/alternative", root.Parts[0].ContentType);
        var image = root.Parts[1];
        Assert.Equal("<logo123>", image.Headers["Content-ID"]);
        Assert.StartsWith("inline", image.Headers["Content-Disposition"]);
        Assert.Equal(TinyPng, image.DecodedBody);
    }

    [Fact]
    public void T11_FullStructure_MixedRelatedAlternative()
    {
        var message = Create(d => d with
        {
            TextBody = "text",
            HtmlBody = "<img src=\"cid:img\">",
            Attachments =
            [
                new AttachmentSpec("img.png", "image/png", TinyPng, true, "img"),
                new AttachmentSpec("data.csv", "text/csv", Encoding.UTF8.GetBytes("a,b\n1,2"), false, null)
            ]
        });

        var root = ParsedMimePart.Parse(Build(message));

        Assert.Equal("multipart/mixed", root.ContentType);
        Assert.Equal("multipart/related", root.Parts[0].ContentType);
        Assert.Equal("multipart/alternative", root.Parts[0].Parts[0].ContentType);
        Assert.Equal("text/csv", root.Parts[1].ContentType);
    }

    [Fact]
    public void T12_ArabicSubjectBodyAndNames_AreEncodedAsUtf8()
    {
        const string subject = "تقرير المشروع الشهري – ديسمبر ٢٠٢٦";
        const string body = "مرحباً، هذا نص الرسالة باللغة العربية.";
        var message = Create(d => d with
        {
            Subject = subject,
            TextBody = body,
            HtmlBody = $"<p dir=\"rtl\">{body}</p>",
            FromDisplayName = "محمود كمال",
            Attachments = [new AttachmentSpec("تقرير.pdf", "application/pdf", Encoding.ASCII.GetBytes("%PDF-1.4 x"), false, null)]
        });

        var raw = Build(message);
        var root = ParsedMimePart.Parse(raw);

        Assert.True(raw.All(c => c < 128), "Every byte on the wire must be 7-bit ASCII.");
        Assert.StartsWith("=?UTF-8?B?", root.Headers["Subject"]);
        Assert.Equal(subject, ParsedMimePart.DecodeEncodedWords(root.Headers["Subject"]));
        Assert.Contains("محمود كمال", ParsedMimePart.DecodeEncodedWords(root.Headers["From"]));
        var alternative = root.Parts[0];
        Assert.Equal(body, alternative.Parts[0].DecodedText);
        Assert.Contains(body, alternative.Parts[1].DecodedText);
        Assert.Contains("filename*=UTF-8''", root.Parts[1].Headers["Content-Disposition"]);
        Assert.Contains("%D8%AA", root.Parts[1].Headers["Content-Disposition"]);
    }

    [Fact]
    public void T12_EncodedWords_AreAtMost75CharactersAndLinesAreFolded()
    {
        var message = Create(d => d with { Subject = string.Concat(Enumerable.Repeat("رسالة طويلة جداً ", 12)) });

        var raw = Build(message);
        var subjectLines = ParsedMimePart.Parse(raw).RawHeaderLines.SkipWhile(l => !l.StartsWith("Subject:", StringComparison.Ordinal))
            .TakeWhile((l, i) => i == 0 || l.StartsWith(' ')).ToList();

        Assert.True(subjectLines.Count > 1);
        Assert.All(subjectLines, line => Assert.True(line.Length <= 78, $"Line too long ({line.Length}): {line}"));
        Assert.All(subjectLines.SelectMany(l => System.Text.RegularExpressions.Regex.Matches(l, @"=\?UTF-8\?B\?[^?]*\?=").Select(m => m.Value)),
            word => Assert.True(word.Length <= 75));
    }

    [Fact]
    public void T09_BccRecipients_AreNeverWrittenToHeaders()
    {
        var message = Create(d => d with
        {
            Recipients =
            [
                new RecipientSpec(EmailAddress.Parse("to@example.test"), "To Person", RecipientKind.To),
                new RecipientSpec(EmailAddress.Parse("cc@example.test"), null, RecipientKind.Cc),
                new RecipientSpec(EmailAddress.Parse("hidden@example.test"), null, RecipientKind.Bcc)
            ]
        });

        var raw = Build(message);
        var root = ParsedMimePart.Parse(raw);

        Assert.Contains("to@example.test", root.Headers["To"]);
        Assert.Contains("cc@example.test", root.Headers["Cc"]);
        Assert.False(root.Headers.ContainsKey("Bcc"));
        Assert.DoesNotContain("hidden@example.test", raw);
        Assert.Equal(3, message.Recipients.Count);
    }

    [Fact]
    public void Headers_ContainDateMessageIdAndQuotedDisplayNames()
    {
        var message = Create(d => d with { FromDisplayName = "Kamal, Mahmoud \"Dev\"" });

        var root = ParsedMimePart.Parse(Build(message));

        Assert.Matches(@"^[A-Z][a-z]{2}, \d{2} [A-Z][a-z]{2} \d{4} \d{2}:\d{2}:\d{2} \+0000$", root.Headers["Date"]);
        Assert.Equal(message.MessageIdHeader, root.Headers["Message-ID"]);
        Assert.Equal("\"Kamal, Mahmoud \\\"Dev\\\"\" <sender@example.test>", root.Headers["From"]);
    }

    [Fact]
    public void Boundaries_AreUniqueAndNeverAppearInsideEncodedContent()
    {
        var message = Create(d => d with
        {
            TextBody = "text",
            HtmlBody = "html",
            Attachments = [new AttachmentSpec("a.csv", "text/csv", Encoding.UTF8.GetBytes("--=_SmtpEngine_ looks like a boundary"), false, null)]
        });

        var raw = Build(message);
        var boundaries = System.Text.RegularExpressions.Regex.Matches(raw, "boundary=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();

        Assert.Equal(2, boundaries.Distinct().Count());
        Assert.All(boundaries, b => Assert.True(b.Length <= 70));
        Assert.All(boundaries, b => Assert.Contains($"\r\n--{b}--\r\n", raw));
    }

    [Fact]
    public void T21_HeaderInjection_InSubjectIsRejected()
    {
        var ex = Assert.Throws<DomainException>(() => Create(d => d with { Subject = "Hello\r\nBcc: victim@evil.test" }));

        Assert.Contains("CR, LF", ex.Message);
    }

    [Theory]
    [InlineData("X-Custom", "value\r\nBcc: attacker@evil.test")]
    [InlineData("X-Bad\r\nBcc", "value")]
    [InlineData("Bcc", "attacker@evil.test")]
    [InlineData("Content-Type", "text/html")]
    [InlineData("X Space", "value")]
    public void T21_HeaderInjection_InCustomHeadersIsRejected(string name, string value)
    {
        Assert.Throws<DomainException>(() => new CustomHeader(name, value));
    }

    [Theory]
    [InlineData("victim@example.test\r\nRCPT TO:<attacker@evil.test>")]
    [InlineData("victim@example.test>\r\nDATA")]
    [InlineData("a@b.test\nX")]
    public void T21_SmtpCommandInjection_ThroughAddressesIsRejected(string address)
    {
        Assert.False(EmailAddress.TryParse(address, out _, out _));
    }

    [Fact]
    public void T21_DisplayNameInjection_IsRejected()
    {
        Assert.Throws<DomainException>(() => Create(d => d with { FromDisplayName = "Name\r\nBcc: x@evil.test" }));
    }

    [Fact]
    public void CustomHeaders_AreWrittenAndNonAsciiValuesEncoded()
    {
        var message = Create(d => d with { Headers = [new CustomHeader("X-Campaign", "حملة ديسمبر"), new CustomHeader("X-Trace-Id", "abc-123")] });

        var root = ParsedMimePart.Parse(Build(message));

        Assert.Equal("abc-123", root.Headers["X-Trace-Id"]);
        Assert.Equal("حملة ديسمبر", ParsedMimePart.DecodeEncodedWords(root.Headers["X-Campaign"]));
    }

    private string Build(EmailMessage message) => Encoding.ASCII.GetString(_builder.Build(message).Content);

    internal static EmailMessage Create(Func<EmailMessageDraft, EmailMessageDraft>? customize = null)
    {
        var draft = new EmailMessageDraft
        {
            SmtpConfigurationId = Guid.NewGuid(),
            From = EmailAddress.Parse("sender@example.test"),
            FromDisplayName = "Sender",
            Subject = "Test subject",
            TextBody = "Body",
            Recipients = [new RecipientSpec(EmailAddress.Parse("to@example.test"), "To", RecipientKind.To)]
        };
        return EmailMessage.Create(Guid.NewGuid(), customize?.Invoke(draft) ?? draft, "tests.local", new DateTime(2026, 12, 2, 10, 30, 0, DateTimeKind.Utc));
    }
}
