namespace SmtpEngine.Domain.Common;

/// <summary>Hard limits that come from the standards (RFC 5321 / RFC 5322) or from the storage schema.</summary>
public static class DomainLimits
{
    /// <summary>RFC 5321 §4.5.3.1.3 – maximum path length is 256 octets including the angle brackets.</summary>
    public const int MaxEmailAddressLength = 254;

    /// <summary>RFC 5321 §4.5.3.1.1.</summary>
    public const int MaxLocalPartLength = 64;

    /// <summary>RFC 5321 §4.5.3.1.2.</summary>
    public const int MaxDomainLength = 255;

    public const int MaxDisplayNameLength = 200;
    public const int MaxSubjectLength = 998;
    public const int MaxHostLength = 255;
    public const int MaxConfigurationNameLength = 100;
    public const int MaxFileNameLength = 255;
    public const int MaxContentTypeLength = 127;
    public const int MaxContentIdLength = 250;
    public const int MaxIdempotencyKeyLength = 100;
    public const int MaxHeaderNameLength = 76;
    public const int MaxHeaderValueLength = 998;
    public const int MaxSmtpResponseLength = 2000;
    public const int MaxErrorMessageLength = 2000;
    public const int MaxWorkerIdLength = 100;
    public const int MaxActorLength = 100;
    public const int MaxThumbprintLength = 128;
    public const int MinPort = 1;
    public const int MaxPort = 65535;
}
