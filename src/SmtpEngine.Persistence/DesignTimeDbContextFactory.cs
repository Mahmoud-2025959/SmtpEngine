using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SmtpEngine.Persistence;

/// <summary>
/// Lets "dotnet ef migrations add" build the context without starting the API.
/// The connection string is only used for design-time operations; override with SMTPENGINE_DESIGN_CONNECTION.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<SmtpEngineDbContext>
{
    private const string ConnectionVariable = "SMTPENGINE_DESIGN_CONNECTION";
    private const string DefaultDesignConnection = "Server=(localdb)\\MSSQLLocalDB;Database=SmtpEngine;Trusted_Connection=True;TrustServerCertificate=False";

    public SmtpEngineDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionVariable) ?? DefaultDesignConnection;
        var options = new DbContextOptionsBuilder<SmtpEngineDbContext>()
            .UseSqlServer(connectionString, sql => sql.MigrationsAssembly(typeof(SmtpEngineDbContext).Assembly.FullName))
            .Options;
        return new SmtpEngineDbContext(options);
    }
}
