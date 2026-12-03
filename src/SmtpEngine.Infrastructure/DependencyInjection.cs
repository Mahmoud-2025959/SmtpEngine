using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Infrastructure.Mime;
using SmtpEngine.Infrastructure.Security;
using SmtpEngine.Infrastructure.Smtp;
using SmtpEngine.Infrastructure.Smtp.Authentication;
using SmtpEngine.Infrastructure.Smtp.Client;
using SmtpEngine.Infrastructure.Smtp.Connection;
using SmtpEngine.Infrastructure.Smtp.Protocol;

namespace SmtpEngine.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddSmtpEngineInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<SmtpTransportOptions>().Bind(configuration.GetSection(SmtpTransportOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<CredentialEncryptionOptions>().Bind(configuration.GetSection(CredentialEncryptionOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ICredentialProtector, AesGcmCredentialProtector>();
        services.AddSingleton<IMimeMessageBuilder, MimeMessageBuilder>();

        services.AddSingleton<ISmtpResponseParser>(sp => new SmtpResponseParser(
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<SmtpTransportOptions>>().Value.MaxReplyLines));
        services.AddSingleton<ISmtpConnectionFactory, SmtpConnectionFactory>();
        services.AddSingleton<ISmtpAuthenticator, PlainAuthenticator>();
        services.AddSingleton<ISmtpAuthenticator, LoginAuthenticator>();
        services.AddSingleton<ISmtpAuthenticatorFactory, SmtpAuthenticatorFactory>();
        services.AddSingleton<ISmtpClientFactory, SmtpClientFactory>();
        services.AddSingleton<ISmtpConnectionPool, SmtpConnectionPool>();
        services.AddSingleton<ISmtpTransport, SmtpTransport>();
        services.AddSingleton<ISmtpRateLimiter, SmtpRateLimiter>();
        return services;
    }
}
