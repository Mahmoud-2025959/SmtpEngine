using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SmtpEngine.Application;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Infrastructure;
using SmtpEngine.Persistence;
using SmtpEngine.Worker;

var builder = Host.CreateApplicationBuilder(args);

builder.Services
    .AddSmtpEngineApplication(builder.Configuration)
    .AddSmtpEngineInfrastructure(builder.Configuration)
    .AddSmtpEnginePersistence(builder.Configuration);

builder.Services.AddSingleton<WorkerIdentity>();
builder.Services.AddSingleton<IActorContext>(sp => sp.GetRequiredService<WorkerIdentity>());
builder.Services.AddHostedService<QueueWorkerService>();

// Give in-flight SMTP transactions time to finish on shutdown (after the commit point cancellation is ignored).
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(90));

var host = builder.Build();
await DatabaseInitializer.InitializeAsync(host.Services);
await host.RunAsync();
