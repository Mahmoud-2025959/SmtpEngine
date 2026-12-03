using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SmtpEngine.Application.Common;
using SmtpEngine.Application.Configurations;
using SmtpEngine.Application.Delivery;
using SmtpEngine.Application.Emails;
using SmtpEngine.Application.Options;

namespace SmtpEngine.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddSmtpEngineApplication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<MessageOptions>().Bind(configuration.GetSection(MessageOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<RetryOptions>().Bind(configuration.GetSection(RetryOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<QueueOptions>().Bind(configuration.GetSection(QueueOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ISmtpErrorClassifier, SmtpErrorClassifier>();
        services.AddSingleton<IRetryPolicy, ExponentialBackoffRetryPolicy>();
        services.AddSingleton<ISendEmailRequestValidator, SendEmailRequestValidator>();
        services.AddSingleton<IEmailQueueProcessor, EmailQueueProcessor>();
        services.AddSingleton<ILeaseRecoveryService, LeaseRecoveryService>();

        services.AddScoped<ISmtpEndpointFactory, SmtpEndpointFactory>();
        services.AddScoped<IAuditTrail, AuditTrail>();
        services.AddScoped<IEmailDeliveryService, EmailDeliveryService>();
        services.AddScoped<IEmailOperationsService, EmailOperationsService>();
        services.AddScoped<ISmtpConfigurationService, SmtpConfigurationService>();
        services.AddScoped<IMessageDeliveryHandler, MessageDeliveryHandler>();
        return services;
    }
}
