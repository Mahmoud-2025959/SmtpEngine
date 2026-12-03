using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Persistence.Queries;
using SmtpEngine.Persistence.Repositories;

namespace SmtpEngine.Persistence;

public enum DatabaseProvider
{
    SqlServer = 0,
    Sqlite = 1
}

/// <summary>Section "SmtpEngine:Database". The connection string itself comes from "ConnectionStrings:SmtpEngine".</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "SmtpEngine:Database";
    public const string ConnectionStringName = "SmtpEngine";

    public DatabaseProvider Provider { get; set; } = DatabaseProvider.SqlServer;

    /// <summary>Apply pending migrations at startup (SQL Server) / create the schema (SQLite).</summary>
    public bool ApplyMigrationsOnStartup { get; set; }

    [Range(1, 600)]
    public int CommandTimeoutSeconds { get; set; } = 30;
}

public static class DependencyInjection
{
    public static IServiceCollection AddSmtpEnginePersistence(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(DatabaseOptions.SectionName).Get<DatabaseOptions>() ?? new DatabaseOptions();
        var connectionString = configuration.GetConnectionString(DatabaseOptions.ConnectionStringName)
            ?? throw new InvalidOperationException($"Connection string '{DatabaseOptions.ConnectionStringName}' is not configured.");

        services.AddOptions<DatabaseOptions>().Bind(configuration.GetSection(DatabaseOptions.SectionName)).ValidateDataAnnotations();
        services.AddDbContext<SmtpEngineDbContext>(builder => Configure(builder, options, connectionString));
        return services.AddSmtpEngineRepositories();
    }

    /// <summary>Registers repositories and queries over an already registered <see cref="SmtpEngineDbContext"/> (used by tests).</summary>
    public static IServiceCollection AddSmtpEngineRepositories(this IServiceCollection services)
    {
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<SmtpEngineDbContext>());
        services.AddScoped<ISmtpConfigurationRepository, SmtpConfigurationRepository>();
        services.AddScoped<IEmailDeliveryRepository, EmailDeliveryRepository>();
        services.AddScoped<IEmailQueue, EfEmailQueue>();
        services.AddScoped<IDeadLetterRepository, DeadLetterRepository>();
        services.AddScoped<IAuditLogRepository, AuditLogRepository>();
        services.AddScoped<EmailReadQueries>();
        services.AddScoped<IEmailReadQueries>(sp => sp.GetRequiredService<EmailReadQueries>());
        services.AddScoped<IMonitoringQueries>(sp => sp.GetRequiredService<EmailReadQueries>());
        return services;
    }

    private static void Configure(DbContextOptionsBuilder builder, DatabaseOptions options, string connectionString)
    {
        switch (options.Provider)
        {
            case DatabaseProvider.Sqlite:
                builder.UseSqlite(connectionString, sqlite => sqlite.CommandTimeout(options.CommandTimeoutSeconds));
                break;
            default:
                builder.UseSqlServer(connectionString, sql =>
                {
                    sql.CommandTimeout(options.CommandTimeoutSeconds);
                    sql.MigrationsAssembly(typeof(SmtpEngineDbContext).Assembly.FullName);
                });
                break;
        }
    }
}

/// <summary>Startup helper: migrate (SQL Server) or create (SQLite) the schema.</summary>
public static class DatabaseInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var options = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<DatabaseOptions>>().Value;
        if (!options.ApplyMigrationsOnStartup)
        {
            return;
        }

        var db = scope.ServiceProvider.GetRequiredService<SmtpEngineDbContext>();
        if (options.Provider == DatabaseProvider.Sqlite)
        {
            await db.Database.EnsureCreatedAsync(cancellationToken);
        }
        else
        {
            await db.Database.MigrateAsync(cancellationToken);
        }
    }
}
