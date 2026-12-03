using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Smtp;
using SmtpEngine.Domain.Enums;
using SmtpEngine.FakeSmtpServer;
using SmtpEngine.Infrastructure.Smtp;
using SmtpEngine.Infrastructure.Smtp.Authentication;
using SmtpEngine.Infrastructure.Smtp.Client;
using SmtpEngine.Infrastructure.Smtp.Connection;
using SmtpEngine.Infrastructure.Smtp.Protocol;

namespace SmtpEngine.Tests.Support;

/// <summary>Protocol-level harness: the real SMTP transport (pool, client, connection) against a fake server.</summary>
public sealed class SmtpTestHarness : IAsyncDisposable
{
    public const string User = "smtp-user";
    public const string Password = "Pa55-w0rd-Secret";

    private SmtpTestHarness(FakeSmtpServer.FakeSmtpServer server, SmtpTransport transport, SmtpConnectionPool pool, SmtpClientFactory clientFactory, string thumbprint)
    {
        Server = server;
        Transport = transport;
        Pool = pool;
        ClientFactory = clientFactory;
        Thumbprint = thumbprint;
    }

    public FakeSmtpServer.FakeSmtpServer Server { get; }

    public SmtpTransport Transport { get; }

    public SmtpConnectionPool Pool { get; }

    public SmtpClientFactory ClientFactory { get; }

    public string Thumbprint { get; }

    public static SmtpTestHarness Start(Action<FakeSmtpServerOptions>? configure = null, Action<SmtpTransportOptions>? transport = null)
    {
        var certificate = FakeCertificates.CreateSelfSigned();
        var options = new FakeSmtpServerOptions { Certificate = certificate, Users = { [User] = Password } };
        configure?.Invoke(options);
        var server = new FakeSmtpServer.FakeSmtpServer(options).Start();

        var transportOptions = new SmtpTransportOptions { CheckCertificateRevocation = false };
        transport?.Invoke(transportOptions);
        var wrapped = Options.Create(transportOptions);
        var connectionFactory = new SmtpConnectionFactory(new SmtpResponseParser(), wrapped, TimeProvider.System, NullLogger<SmtpConnection>.Instance);
        var clientFactory = new SmtpClientFactory(connectionFactory, new SmtpAuthenticatorFactory([new PlainAuthenticator(), new LoginAuthenticator()]));
        var pool = new SmtpConnectionPool(clientFactory, wrapped, TimeProvider.System, NullLogger<SmtpConnectionPool>.Instance);
        var smtpTransport = new SmtpTransport(pool, clientFactory, wrapped, NullLogger<SmtpTransport>.Instance);
        return new SmtpTestHarness(server, smtpTransport, pool, clientFactory, FakeCertificates.Sha256Thumbprint(certificate));
    }

    public SmtpEndpoint Endpoint(
        TlsMode tls = TlsMode.StartTls,
        SmtpAuthMechanism auth = SmtpAuthMechanism.Login,
        bool pin = true,
        string? password = null,
        int commandTimeoutSeconds = 5,
        int maxConcurrent = 4,
        long maxSize = 5_000_000,
        Guid? configurationId = null) => new()
        {
            ConfigurationId = configurationId ?? Guid.NewGuid(),
            ConfigurationVersion = 1,
            Host = "localhost",
            Port = Server.Port,
            TlsMode = tls,
            AuthMechanism = auth,
            Credentials = auth == SmtpAuthMechanism.None ? null : new SmtpCredentials(User, password ?? Password),
            ConnectionTimeout = TimeSpan.FromSeconds(5),
            CommandTimeout = TimeSpan.FromSeconds(commandTimeoutSeconds),
            ClientHostName = "client.smtp-engine.test",
            MaxMessageSizeBytes = maxSize,
            MaxConcurrentConnections = maxConcurrent,
            MaxMessagesPerConnection = 50,
            IdleConnectionTimeout = TimeSpan.FromSeconds(30),
            MaxMessagesPerMinute = 10_000,
            PinnedCertificateThumbprint = pin ? Thumbprint : null
        };

    public Task<SmtpTransactionResult> SendAsync(SmtpEndpoint endpoint, string body, params string[] recipients) =>
        Transport.SendAsync(
            endpoint,
            new SmtpEnvelope("sender@smtp-engine.test", recipients.Length == 0 ? ["rcpt@example.test"] : recipients),
            System.Text.Encoding.UTF8.GetBytes(body),
            new RecordingCheckpoint(),
            CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        await Pool.DisposeAsync();
        await Server.DisposeAsync();
    }
}

public sealed class RecordingCheckpoint : IDeliveryCheckpoint
{
    public int Calls { get; private set; }

    public Task MarkCommitPointAsync(CancellationToken cancellationToken)
    {
        Calls++;
        return Task.CompletedTask;
    }
}
