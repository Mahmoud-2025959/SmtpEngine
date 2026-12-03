using System.Globalization;
using SmtpEngine.Application.Smtp;

namespace SmtpEngine.Infrastructure.Smtp.Protocol;

/// <summary>
/// Extensions advertised in the EHLO reply. The first line is the server greeting; each following line is
/// "KEYWORD [params]". After STARTTLS the client must discard this knowledge and issue EHLO again (RFC 3207 §4.2).
/// </summary>
public sealed class SmtpCapabilities
{
    private const char Space = ' ';
    private const char LegacyAuthSeparator = '=';

    private readonly Dictionary<string, string> _extensions;

    private SmtpCapabilities(Dictionary<string, string> extensions, bool isExtended)
    {
        _extensions = extensions;
        IsExtended = isExtended;
    }

    public static SmtpCapabilities None { get; } = new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), false);

    /// <summary>False when the server only understood HELO (no extensions at all).</summary>
    public bool IsExtended { get; }

    public IReadOnlyCollection<string> Keywords => _extensions.Keys;

    public bool SupportsStartTls => Has(SmtpCapability.StartTls);

    public bool SupportsPipelining => Has(SmtpCapability.Pipelining);

    public bool SupportsSmtpUtf8 => Has(SmtpCapability.SmtpUtf8);

    public bool SupportsSize => Has(SmtpCapability.Size);

    /// <summary>Maximum message size from "SIZE n". Null when not advertised or 0 (= no fixed limit).</summary>
    public long? MaxSize =>
        _extensions.TryGetValue(SmtpCapability.Size, out var value)
        && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size > 0
            ? size
            : null;

    public IReadOnlyCollection<string> AuthMechanisms =>
        _extensions.TryGetValue(SmtpCapability.Auth, out var value)
            ? value.Split(Space, StringSplitOptions.RemoveEmptyEntries)
            : [];

    public static SmtpCapabilities FromEhloReply(SmtpReply reply)
    {
        var extensions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in reply.Lines.Skip(1))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var separator = trimmed.IndexOfAny([Space, LegacyAuthSeparator]);
            var keyword = separator < 0 ? trimmed : trimmed[..separator];
            var parameters = separator < 0 ? string.Empty : trimmed[(separator + 1)..].Trim();

            // Some servers advertise both "AUTH LOGIN PLAIN" and the legacy "AUTH=LOGIN"; merge them.
            extensions[keyword] = extensions.TryGetValue(keyword, out var existing) && existing.Length > 0
                ? string.Join(Space, existing.Split(Space).Union(parameters.Split(Space, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase))
                : parameters;
        }

        return new SmtpCapabilities(extensions, true);
    }

    public bool Has(string keyword) => _extensions.ContainsKey(keyword);

    public bool SupportsAuthMechanism(string mechanism) => AuthMechanisms.Contains(mechanism, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> Describe() =>
        _extensions.Select(e => e.Value.Length == 0 ? e.Key : $"{e.Key} {e.Value}").ToList();
}
