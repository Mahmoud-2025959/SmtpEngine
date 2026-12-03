using System.Text.Json.Serialization;
using Microsoft.OpenApi.Models;
using SmtpEngine.API.Endpoints;
using SmtpEngine.API.Infrastructure;
using SmtpEngine.API.Security;
using SmtpEngine.Application;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Infrastructure;
using SmtpEngine.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddSmtpEngineApplication(builder.Configuration)
    .AddSmtpEngineInfrastructure(builder.Configuration)
    .AddSmtpEnginePersistence(builder.Configuration)
    .AddApiSecurity(builder.Configuration);

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IActorContext, HttpActorContext>();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "SMTP Engine API",
        Version = "v1",
        Description = "Queue, deliver, track and monitor emails through a hand-written SMTP client. " +
                      "Authenticate with the X-Api-Key header. 'Accepted' means accepted by the SMTP server, not delivered to the inbox."
    });
    var scheme = new OpenApiSecurityScheme
    {
        Name = ApiKeyAuthenticationOptions.HeaderName,
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.ApiKey,
        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = ApiKeyAuthenticationOptions.SchemeName }
    };
    options.AddSecurityDefinition(ApiKeyAuthenticationOptions.SchemeName, scheme);
    options.AddSecurityRequirement(new OpenApiSecurityRequirement { [scheme] = [] });
});

var app = builder.Build();

await DatabaseInitializer.InitializeAsync(app.Services);

app.UseExceptionHandler();
app.UseSwagger();
app.UseSwaggerUI(options => options.DocumentTitle = "SMTP Engine API");
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapEmailEndpoints();
app.MapSmtpConfigurationEndpoints();
app.MapDeadLetterEndpoints();
app.MapMonitoringEndpoints();
app.MapAuditEndpoints();
app.MapHealthChecks("/health");

await app.RunAsync();

/// <summary>Exposed for WebApplicationFactory-based tests.</summary>
public partial class Program;
