using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SmtpEngine.Infrastructure.Smtp.Connection;

/// <summary>
/// Server certificate validation. Validation is never switched off:
/// <list type="bullet">
/// <item>Normal case: the OS chain + host name validation must report no error.</item>
/// <item>Pinned case (internal servers with a private CA / self-signed certificate): an untrusted chain is tolerated
/// only if the certificate's SHA-256 thumbprint equals the configured pin, the host name matches and the certificate
/// is within its validity period.</item>
/// </list>
/// </summary>
public sealed class TlsCertificateValidator
{
    private readonly string? _pinnedThumbprint;
    private readonly TimeProvider _clock;

    public TlsCertificateValidator(string? pinnedThumbprint, TimeProvider clock)
    {
        _pinnedThumbprint = pinnedThumbprint;
        _clock = clock;
    }

    /// <summary>Human readable reason of the last rejection (null when the certificate was accepted).</summary>
    public string? FailureReason { get; private set; }

    public bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
        {
            FailureReason = null;
            return true;
        }

        if (certificate is null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
        {
            return Reject("The server did not present a certificate.");
        }

        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            return Reject($"The certificate subject '{certificate.Subject}' does not match the SMTP host name.");
        }

        if (_pinnedThumbprint is null)
        {
            return Reject($"The certificate chain is not trusted ({DescribeChain(chain)}).");
        }

        using var certificate2 = new X509Certificate2(certificate);
        var thumbprint = Convert.ToHexString(certificate2.GetCertHash(HashAlgorithmName.SHA256));
        if (!string.Equals(thumbprint, _pinnedThumbprint, StringComparison.OrdinalIgnoreCase))
        {
            return Reject($"The certificate is not trusted and its SHA-256 thumbprint {thumbprint} does not match the pinned thumbprint.");
        }

        var now = _clock.GetLocalNow().DateTime;
        if (now < certificate2.NotBefore || now > certificate2.NotAfter)
        {
            return Reject("The pinned certificate is outside its validity period.");
        }

        FailureReason = null;
        return true;
    }

    private bool Reject(string reason)
    {
        FailureReason = reason;
        return false;
    }

    private static string DescribeChain(X509Chain? chain)
    {
        if (chain is null || chain.ChainStatus.Length == 0)
        {
            return "no chain information";
        }

        return string.Join(", ", chain.ChainStatus.Select(s => s.Status.ToString()).Distinct());
    }
}
