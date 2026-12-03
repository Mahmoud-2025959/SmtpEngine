using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SmtpEngine.Application;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Configurations;
using SmtpEngine.Application.Delivery;
using SmtpEngine.Application.Emails;
using SmtpEngine.Domain.Enums;
using SmtpEngine.FakeSmtpServer;
using SmtpEngine.Infrastructure;
using SmtpEngine.Infrastructure.Security;

namespace SmtpEngine.Tests.Support;

/// <summary>
/// Full engine (Application + Infrastructure) wired against a fake SMTP server and a pluggable persistence.
/// Uses a manual clock so retry delays can be skipped deterministically.
/// </summary>
public sealed class EngineHarness : IAsyncDisposable
{
    public const string TestUser = "engine-user";
    public const string TestPassword = "S3cret-P@ss!";

    private readonly ServiceProvider _provider;

    private EngineHarness(ServiceProvider provider, FakeSmtpServer.FakeSmtpServer server, ManualTimeProvider clock, string thumbprint, CapturingLoggerProvider logs)
    {
        _provider = provider;
        Logs = logs;
        Server = server;
        Clock = clock;
        CertificateThumbprint = thumbprint;
    }

    public FakeSmtpServer.FakeSmtpServer Server { get; }

    public ManualTimeProvider Clock { get; }

    public string CertificateThumbprint { get; }

    public IServiceProvider Services => _provider;

    public CapturingLoggerProvider Logs { get; }

    public static async Task<EngineHarness> StartAsync(
        Action<IServiceCollection> persistence,
        Action<FakeSmtpServerOptions>? configureServer = null,
        IDictionary<string, string?>? settings = null,
        Func<IServiceProvider, Task>? initialize = null)
    {
        var certificate = FakeCertificates.CreateSelfSigned();
        var serverOptions = new FakeSmtpServerOptions { Certificate = certificate, Users = { [TestUser] = TestPassword } };
        configureServer?.Invoke(serverOptions);
        var server = new FakeSmtpServer.FakeSmtpServer(serverOptions).Start();

        var values = new Dictionary<string, string?>
        {
            ["SmtpEngine:Security:CredentialEncryption:ActiveKeyId"] = "test",
            ["SmtpEngine:Security:CredentialEncryption:Keys:test"] = AesGcmCredentialProtector.GenerateKey(),
            ["SmtpEngine:Transport:CheckCertificateRevocation"] = "false",
            ["SmtpEngine:Retry:MaxAttempts"] = "3",
            ["SmtpEngine:Retry:BaseDelaySeconds"] = "30",
            ["SmtpEngine:Retry:JitterFactor"] = "0",
            ["SmtpEngine:Queue:LeaseDurationSeconds"] = "120",
            ["SmtpEngine:Messages:MessageIdDomain"] = "tests.smtp-engine.local"
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            values[key] = value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var harnessLogs = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(harnessLogs).SetMinimumLevel(LogLevel.Debug));
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IActorContext>(new FixedActor("tests"));
        services.AddSmtpEngineApplication(configuration);
        services.AddSmtpEngineInfrastructure(configuration);
        persistence(services);

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        if (initialize is not null)
        {
            await initialize(provider);
        }

        return new EngineHarness(provider, server, clock, FakeCertificates.Sha256Thumbprint(certificate), harnessLogs);
    }

    public SmtpConfigurationRequest ConfigurationRequest(string name = "fake", SmtpAuthMechanism auth = SmtpAuthMechanism.Login) => new()
    {
        Name = name,
        Host = "localhost",
        Port = Server.Port,
        Username = auth == SmtpAuthMechanism.None ? null : TestUser,
        Password = auth == SmtpAuthMechanism.None ? null : TestPassword,
        TlsMode = TlsMode.StartTls,
        AuthMechanism = auth,
        ConnectionTimeoutSeconds = 5,
        CommandTimeoutSeconds = 5,
        SenderAddress = "sender@smtp-engine.test",
        SenderDisplayName = "SMTP Engine",
        PinnedCertificateThumbprint = CertificateThumbprint,
        MaxConcurrentConnections = 4
    };

    public async Task<SmtpConfigurationDto> CreateConfigurationAsync(SmtpConfigurationRequest? request = null) =>
        await InScopeAsync<ISmtpConfigurationService, SmtpConfigurationDto>(s => s.CreateAsync(request ?? ConfigurationRequest(), CancellationToken.None));

    public async Task<SubmissionResult> SendAsync(SendEmailRequest request) =>
        await InScopeAsync<IEmailDeliveryService, SubmissionResult>(s => s.SendEmailAsync(request, CancellationToken.None));

    public async Task<DeliveryStatusDto> StatusAsync(Guid messageId) =>
        await InScopeAsync<IEmailDeliveryService, DeliveryStatusDto>(s => s.GetDeliveryStatusAsync(messageId, CancellationToken.None));

    public Task<int> ProcessOnceAsync(string workerId = "worker-1") =>
        Services.GetRequiredService<IEmailQueueProcessor>().ProcessOnceAsync(workerId, CancellationToken.None);

    public static SendEmailRequest SimpleRequest(Guid configurationId, string to = "recipient@example.test", string? key = null) => new()
    {
        SmtpConfigurationId = configurationId,
        To = [new AddressDto(to, "Recipient")],
        Subject = "Engine test",
        TextBody = "Hello from the SMTP engine tests.",
        IdempotencyKey = key
    };

    public async Task<TResult> InScopeAsync<TService, TResult>(Func<TService, Task<TResult>> action)
        where TService : notnull
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TService>());
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        await Server.DisposeAsync();
    }

    private sealed class FixedActor(string name) : IActorContext
    {
        public string ActorName => name;
    }
}
