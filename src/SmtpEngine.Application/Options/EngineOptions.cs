using System.ComponentModel.DataAnnotations;

namespace SmtpEngine.Application.Options;

/// <summary>Message-level limits and defaults. Bound from the "SmtpEngine:Messages" section.</summary>
public sealed class MessageOptions
{
    public const string SectionName = "SmtpEngine:Messages";
    private const long Megabyte = 1024 * 1024;

    /// <summary>Used when a send request does not name an SMTP configuration.</summary>
    public string? DefaultSmtpConfigurationName { get; set; }

    /// <summary>Right-hand side of generated Message-ID headers.</summary>
    [Required]
    public string MessageIdDomain { get; set; } = "smtp-engine.local";

    /// <summary>
    /// When true (default) a request may override From only with an address in the same domain as the
    /// configuration's sender address – prevents using the engine to spoof other domains.
    /// </summary>
    public bool RestrictFromToSenderDomain { get; set; } = true;

    [Range(1, 1000)]
    public int MaxRecipientsPerMessage { get; set; } = 100;

    [Range(1, 1000)]
    public int MaxMessagesPerBulkRequest { get; set; } = 500;

    [Range(0, 100)]
    public int MaxAttachmentCount { get; set; } = 20;

    [Range(1, long.MaxValue)]
    public long MaxAttachmentSizeBytes { get; set; } = 10 * Megabyte;

    [Range(1, long.MaxValue)]
    public long MaxTotalAttachmentSizeBytes { get; set; } = 25 * Megabyte;

    /// <summary>Executable / script extensions that are refused as attachments.</summary>
    public string[] BlockedAttachmentExtensions { get; set; } =
    [
        ".exe", ".bat", ".cmd", ".com", ".scr", ".pif", ".msi", ".msp", ".vbs", ".vbe",
        ".js", ".jse", ".wsf", ".wsh", ".ps1", ".psm1", ".jar", ".cpl", ".hta", ".lnk", ".reg", ".dll"
    ];
}

/// <summary>Retry behavior for transient failures. Bound from "SmtpEngine:Retry".</summary>
public sealed class RetryOptions
{
    public const string SectionName = "SmtpEngine:Retry";

    /// <summary>Total delivery attempts, including the first one. Exhausting them moves the message to the DLQ.</summary>
    [Range(1, 50)]
    public int MaxAttempts { get; set; } = 5;

    [Range(0, 86_400)]
    public int BaseDelaySeconds { get; set; } = 30;

    [Range(1, 86_400)]
    public int MaxDelaySeconds { get; set; } = 3600;

    /// <summary>± fraction applied to every delay so retries from many messages do not hit the server together.</summary>
    [Range(0.0, 1.0)]
    public double JitterFactor { get; set; } = 0.2;
}

/// <summary>Queue / worker behavior. Bound from "SmtpEngine:Queue".</summary>
public sealed class QueueOptions
{
    public const string SectionName = "SmtpEngine:Queue";

    [Range(1, 1000)]
    public int BatchSize { get; set; } = 20;

    /// <summary>Messages processed in parallel by one worker loop (further capped per SMTP configuration).</summary>
    [Range(1, 200)]
    public int MaxParallelism { get; set; } = 8;

    /// <summary>
    /// How long a claim is valid. Must comfortably exceed the longest possible SMTP transaction;
    /// an expired lease is treated as a crashed worker.
    /// </summary>
    [Range(30, 86_400)]
    public int LeaseDurationSeconds { get; set; } = 600;

    [Range(1, 3600)]
    public int PollingIntervalSeconds { get; set; } = 2;

    /// <summary>Re-check delay for messages whose SMTP configuration is disabled (no attempt is consumed).</summary>
    [Range(1, 86_400)]
    public int DisabledConfigurationDelaySeconds { get; set; } = 300;

    /// <summary>Number of independent worker loops hosted by one Worker process.</summary>
    [Range(1, 64)]
    public int WorkerCount { get; set; } = 1;

    [Range(1, 10_000)]
    public int MaxLeaseRecoveriesPerCycle { get; set; } = 100;
}
