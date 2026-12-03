using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace SmtpEngine.API.Security;

public static class ApiRoles
{
    /// <summary>Manages SMTP configurations, dead letters, manual retries; reads transcripts and audit logs.</summary>
    public const string Admin = "Admin";

    /// <summary>Submits emails, reads their status, cancels queued ones.</summary>
    public const string Sender = "Sender";

    /// <summary>Read-only monitoring.</summary>
    public const string Monitor = "Monitor";
}

public static class ApiPolicies
{
    public const string Send = "send";
    public const string Manage = "manage";
    public const string Monitor = "monitor";
}

/// <summary>One API client. Only the SHA-256 hash of the key is configured, never the key itself.</summary>
public sealed class ApiKeyClient
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Upper-case hex SHA-256 of the raw key.</summary>
    public string KeySha256 { get; set; } = string.Empty;

    public string[] Roles { get; set; } = [];
}

public sealed class ApiKeyAuthenticationOptions : AuthenticationSchemeOptions
{
    public const string SchemeName = "ApiKey";
    public const string HeaderName = "X-Api-Key";
    public const string SectionName = "SmtpEngine:Api:Keys";

    public List<ApiKeyClient> Clients { get; set; } = [];
}

/// <summary>
/// Authenticates the X-Api-Key header by hashing it and comparing in constant time with the configured hashes.
/// </summary>
public sealed class ApiKeyAuthenticationHandler : AuthenticationHandler<ApiKeyAuthenticationOptions>
{
    public ApiKeyAuthenticationHandler(IOptionsMonitor<ApiKeyAuthenticationOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(ApiKeyAuthenticationOptions.HeaderName, out var values) || string.IsNullOrWhiteSpace(values.ToString()))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var presentedHash = SHA256.HashData(Encoding.UTF8.GetBytes(values.ToString()));
        var client = Options.Clients.FirstOrDefault(c => Matches(c.KeySha256, presentedHash));
        if (client is null)
        {
            return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));
        }

        var claims = new List<Claim> { new(ClaimTypes.Name, client.Name) };
        claims.AddRange(client.Roles.Select(r => new Claim(ClaimTypes.Role, r)));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }

    private static bool Matches(string configuredHex, byte[] presentedHash)
    {
        byte[] configured;
        try
        {
            configured = Convert.FromHexString(configuredHex);
        }
        catch (FormatException)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(configured, presentedHash);
    }
}
