using System.ComponentModel.DataAnnotations;

namespace SmtpEngine.Infrastructure.Smtp;

/// <summary>Transport-wide settings (per-server settings live on each SMTP configuration). Section "SmtpEngine:Transport".</summary>
public sealed class SmtpTransportOptions
{
    public const string SectionName = "SmtpEngine:Transport";

    /// <summary>Check certificate revocation (CRL/OCSP) during TLS validation.</summary>
    public bool CheckCertificateRevocation { get; set; } = true;

    /// <summary>Upper bound of SMTP connections across all configurations in this process.</summary>
    [Range(1, 10_000)]
    public int MaxTotalConnections { get; set; } = 64;

    [Range(1, 10_000)]
    public int MaxReplyLines { get; set; } = 200;

    [Range(512, 1_048_576)]
    public int MaxReplyLineLength { get; set; } = 8192;

    [Range(1024, 10_485_760)]
    public int MaxTranscriptLength { get; set; } = 64 * 1024;

    /// <summary>How often idle pooled connections are checked for expiry.</summary>
    [Range(1, 3600)]
    public int IdleSweepIntervalSeconds { get; set; } = 15;

    /// <summary>A pooled connection idle for longer than this gets a NOOP health check before reuse.</summary>
    [Range(0, 3600)]
    public int HealthCheckAfterIdleSeconds { get; set; } = 5;

    /// <summary>Reuse authenticated connections between messages (see docs/connection-management.md for the trade-offs).</summary>
    public bool EnableConnectionReuse { get; set; } = true;

    /// <summary>Write every (redacted) transcript line to the logger at Debug level.</summary>
    public bool LogTranscript { get; set; }
}
