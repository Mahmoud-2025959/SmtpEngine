using System.Reflection;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Domain.Entities;
using SmtpEngine.Infrastructure.Smtp;
using Xunit;

namespace SmtpEngine.Tests.Architecture;

/// <summary>Clean Architecture dependency rules and the "no ready-made SMTP library" rule, enforced by tests.</summary>
public sealed class ArchitectureTests
{
    private static readonly Assembly Domain = typeof(EmailMessage).Assembly;
    private static readonly Assembly Application = typeof(ISmtpTransport).Assembly;
    private static readonly Assembly Infrastructure = typeof(SmtpTransport).Assembly;

    private static readonly string[] ForbiddenSmtpLibraries =
    [
        "MailKit", "MimeKit", "System.Net.Mail", "SendGrid", "Mailgun", "Postmark", "AWSSDK.SimpleEmail", "AWSSDK.SimpleEmailV2", "FluentEmail"
    ];

    [Fact]
    public void Domain_DependsOnNothingButTheBcl() =>
        Assert.DoesNotContain(References(Domain), name => name.StartsWith("SmtpEngine", StringComparison.Ordinal) || name.StartsWith("Microsoft.Extensions", StringComparison.Ordinal) || name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));

    [Fact]
    public void Application_DoesNotDependOnInfrastructureOrPersistence() =>
        Assert.DoesNotContain(References(Application), name => name is "SmtpEngine.Infrastructure" or "SmtpEngine.Persistence" || name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));

    [Fact]
    public void Infrastructure_DoesNotDependOnPersistence() =>
        Assert.DoesNotContain(References(Infrastructure), name => name == "SmtpEngine.Persistence" || name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));

    [Fact]
    public void NoAssembly_ReferencesAReadyMadeSmtpOrMimeLibrary()
    {
        foreach (var assembly in new[] { Domain, Application, Infrastructure })
        {
            Assert.DoesNotContain(References(assembly), name => ForbiddenSmtpLibraries.Any(f => name.StartsWith(f, StringComparison.OrdinalIgnoreCase)));
        }
    }

    [Fact]
    public void Infrastructure_UsesOnlyRawSocketAndTlsApisForSmtp()
    {
        var referenced = References(Infrastructure);

        Assert.Contains("System.Net.Sockets", referenced);
        Assert.Contains("System.Net.Security", referenced);
    }

    private static List<string> References(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToList();
}
