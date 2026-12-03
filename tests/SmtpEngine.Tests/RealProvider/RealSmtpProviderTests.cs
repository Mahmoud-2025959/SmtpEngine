using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmtpEngine.Application.Smtp;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Domain.ValueObjects;
using SmtpEngine.Infrastructure.Mime;
using SmtpEngine.Infrastructure.Smtp;
using SmtpEngine.Infrastructure.Smtp.Authentication;
using SmtpEngine.Infrastructure.Smtp.Client;
using SmtpEngine.Infrastructure.Smtp.Connection;
using SmtpEngine.Infrastructure.Smtp.Protocol;
using SmtpEngine.Tests.Support;
using Xunit;

namespace SmtpEngine.Tests.RealProvider;

/// <summary>
/// Runs only when the SMTPENGINE_REAL_* environment variables are set (test account + controlled recipient), e.g. Gmail:
/// <code>
/// SMTPENGINE_REAL_HOST=smtp.gmail.com  SMTPENGINE_REAL_PORT=587  SMTPENGINE_REAL_TLS=StartTls  SMTPENGINE_REAL_AUTH=Login
/// SMTPENGINE_REAL_USER=you@gmail.com   SMTPENGINE_REAL_PASSWORD=&lt;app password&gt;
/// SMTPENGINE_REAL_FROM=you@gmail.com   SMTPENGINE_REAL_TO=controlled-inbox@example.com
/// </code>
/// </summary>
public sealed class RealSmtpFactAttribute : FactAttribute
{
    public RealSmtpFactAttribute()
    {
        if (RealSmtpSettings.Load() is null)
        {
            Skip = "Set the SMTPENGINE_REAL_* environment variables to run the real-provider test.";
        }
    }
}

public sealed record RealSmtpSettings(string Host, int Port, TlsMode Tls, SmtpAuthMechanism Auth, string User, string Password, string From, string To)
{
    private const string Prefix = "SMTPENGINE_REAL_";

    public static RealSmtpSettings? Load()
    {
        string? Get(string name) => Environment.GetEnvironmentVariable(Prefix + name);
        var host = Get("HOST");
        var user = Get("USER");
        var password = Get("PASSWORD");
        var to = Get("TO");
        if (host is null || user is null || password is null || to is null)
        {
            return null;
        }

        return new RealSmtpSettings(
            host,
            int.TryParse(Get("PORT"), out var port) ? port : 587,
            Enum.TryParse<TlsMode>(Get("TLS"), true, out var tls) ? tls : TlsMode.StartTls,
            Enum.TryParse<SmtpAuthMechanism>(Get("AUTH"), true, out var auth) ? auth : SmtpAuthMechanism.Login,
            user,
            password,
            Get("FROM") ?? user,
            to);
    }
}

public sealed class RealSmtpProviderTests
{
    [RealSmtpFact]
    public async Task RealProvider_HtmlArabicEmailWithAttachment_IsAcceptedOverTls()
    {
        var settings = RealSmtpSettings.Load()!;
        var options = Options.Create(new SmtpTransportOptions());
        var clientFactory = new SmtpClientFactory(
            new SmtpConnectionFactory(new SmtpResponseParser(), options, TimeProvider.System, NullLogger<SmtpConnection>.Instance),
            new SmtpAuthenticatorFactory([new PlainAuthenticator(), new LoginAuthenticator()]));
        await using var pool = new SmtpConnectionPool(clientFactory, options, TimeProvider.System, NullLogger<SmtpConnectionPool>.Instance);
        var transport = new SmtpTransport(pool, clientFactory, options, NullLogger<SmtpTransport>.Instance);
        var endpoint = new SmtpEndpoint
        {
            ConfigurationId = Guid.NewGuid(),
            ConfigurationVersion = 1,
            Host = settings.Host,
            Port = settings.Port,
            TlsMode = settings.Tls,
            AuthMechanism = settings.Auth,
            Credentials = new SmtpCredentials(settings.User, settings.Password),
            ConnectionTimeout = TimeSpan.FromSeconds(30),
            CommandTimeout = TimeSpan.FromSeconds(60),
            ClientHostName = "smtp-engine.test",
            MaxMessageSizeBytes = 25 * 1024 * 1024,
            MaxConcurrentConnections = 1,
            MaxMessagesPerConnection = 10,
            IdleConnectionTimeout = TimeSpan.FromSeconds(30),
            MaxMessagesPerMinute = 10
        };

        var probe = await transport.ProbeAsync(endpoint, CancellationToken.None);
        Assert.True(probe.Succeeded, probe.ErrorMessage + Environment.NewLine + probe.Transcript);
        Assert.True(probe.TlsEstablished);

        var message = SmtpEngine.Domain.Entities.EmailMessage.Create(
            Guid.NewGuid(),
            new EmailMessageDraft
            {
                SmtpConfigurationId = endpoint.ConfigurationId,
                From = EmailAddress.Parse(settings.From),
                FromDisplayName = "SMTP Engine – اختبار",
                Subject = $"SMTP Engine real-provider test – اختبار عربي {DateTime.UtcNow:O}",
                TextBody = "Plain text part. هذا نص عربي للتجربة.",
                HtmlBody = "<h2>SMTP Engine</h2><p dir=\"rtl\">رسالة اختبار <b>HTML</b> مع مرفق.</p>",
                Recipients = [new RecipientSpec(EmailAddress.Parse(settings.To), null, RecipientKind.To)],
                Attachments = [new AttachmentSpec("تقرير-test.txt", "text/plain", Encoding.UTF8.GetBytes("Attachment content – محتوى المرفق"), false, null)]
            },
            "smtp-engine.test",
            DateTime.UtcNow);
        var mime = new MimeMessageBuilder().Build(message);

        var result = await transport.SendAsync(endpoint, new SmtpEnvelope(settings.From, [settings.To]), mime.Content, new RecordingCheckpoint(), CancellationToken.None);

        Assert.True(result.MessageAccepted, result.ErrorMessage + Environment.NewLine + result.Transcript);
        Assert.DoesNotContain(settings.Password, result.Transcript);
    }
}
