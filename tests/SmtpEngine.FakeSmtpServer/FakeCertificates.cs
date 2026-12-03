using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SmtpEngine.FakeSmtpServer;

/// <summary>Creates throw-away TLS certificates for the fake server.</summary>
public static class FakeCertificates
{
    private const int KeySizeBits = 2048;
    private const string ServerAuthOid = "1.3.6.1.5.5.7.3.1";

    public static X509Certificate2 CreateSelfSigned(string hostName = "localhost", int validDays = 7)
    {
        using var rsa = RSA.Create(KeySizeBits);
        var request = new CertificateRequest($"CN={hostName}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(hostName);
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ServerAuthOid)], critical: false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: false));

        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(validDays));

        // Round-trip through PFX so the private key is usable by SslStream on every platform.
        return X509CertificateLoader(certificate.Export(X509ContentType.Pfx));
    }

    /// <summary>SHA-256 thumbprint in the format the engine expects for pinning.</summary>
    public static string Sha256Thumbprint(X509Certificate2 certificate) =>
        Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256));

#pragma warning disable SYSLIB0057 // X509CertificateLoader is .NET 9+; this project targets .NET 8.
    private static X509Certificate2 X509CertificateLoader(byte[] pfx) => new(pfx, (string?)null, X509KeyStorageFlags.Exportable);
#pragma warning restore SYSLIB0057
}
