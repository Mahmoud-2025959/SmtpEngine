using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using SmtpEngine.Application.Common;
using SmtpEngine.Application.Emails;
using SmtpEngine.Application.Options;
using SmtpEngine.Application.Security;
using SmtpEngine.Domain.Entities;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Domain.Exceptions;
using SmtpEngine.Domain.ValueObjects;
using SmtpEngine.Infrastructure.Security;
using Xunit;

namespace SmtpEngine.Tests.Security;

public sealed class SecurityTests
{
    private static AesGcmCredentialProtector Protector(string keyId = "k1", Dictionary<string, string>? keys = null) =>
        new(Options.Create(new CredentialEncryptionOptions { ActiveKeyId = keyId, Keys = keys ?? new() { ["k1"] = AesGcmCredentialProtector.GenerateKey() } }));

    [Fact]
    public void CredentialProtector_RoundTripsAndNeverStoresPlaintext()
    {
        var protector = Protector();

        var encrypted = protector.Protect("my-smtp-password");

        Assert.StartsWith("v1:k1:", encrypted);
        Assert.DoesNotContain("my-smtp-password", encrypted);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes("my-smtp-password")), encrypted);
        Assert.Equal("my-smtp-password", protector.Unprotect(encrypted));
    }

    [Fact]
    public void CredentialProtector_UsesARandomNoncePerEncryption()
    {
        var protector = Protector();

        Assert.NotEqual(protector.Protect("same"), protector.Protect("same"));
    }

    [Fact]
    public void CredentialProtector_DetectsTampering()
    {
        var protector = Protector();
        var encrypted = protector.Protect("secret");
        var payload = Convert.FromBase64String(encrypted.Split(':')[2]);
        payload[^1] ^= 0xFF;
        var tampered = $"v1:k1:{Convert.ToBase64String(payload)}";

        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(tampered));
    }

    [Fact]
    public void CredentialProtector_SupportsKeyRotation()
    {
        var keys = new Dictionary<string, string> { ["old"] = AesGcmCredentialProtector.GenerateKey(), ["new"] = AesGcmCredentialProtector.GenerateKey() };
        var encryptedWithOld = Protector("old", keys).Protect("rotating");

        var rotated = Protector("new", keys);

        Assert.Equal("rotating", rotated.Unprotect(encryptedWithOld));
        Assert.StartsWith("v1:new:", rotated.Protect("rotating"));
    }

    [Fact]
    public void CredentialProtector_RejectsMissingOrShortKeys()
    {
        Assert.Throws<InvalidOperationException>(() => Protector("missing"));
        Assert.Throws<InvalidOperationException>(() => Protector("k1", new() { ["k1"] = Convert.ToBase64String(new byte[16]) }));
    }

    [Fact]
    public void SmtpCredentials_ToStringDoesNotRevealThePassword()
    {
        var credentials = new SmtpEngine.Application.Smtp.SmtpCredentials("user", "hunter2");

        Assert.DoesNotContain("hunter2", credentials.ToString());
    }

    [Fact]
    public void Configuration_RefusesCredentialsWithoutTls()
    {
        var details = ValidDetails() with { TlsMode = TlsMode.None, AuthMechanism = SmtpAuthMechanism.Login, Username = "u" };

        var ex = Assert.Throws<DomainException>(() => SmtpConfiguration.Create(Guid.NewGuid(), details, "v1:k:x", DateTime.UtcNow));

        Assert.Contains("unencrypted", ex.Message);
    }

    [Theory]
    [InlineData("user@example.com", true)]
    [InlineData("first.last+tag@sub.example.co.uk", true)]
    [InlineData("user@مثال.مصر", true)]
    [InlineData("user@localhost", true)]
    [InlineData("no-at-sign", false)]
    [InlineData("two@@example.com", false)]
    [InlineData(".leading@example.com", false)]
    [InlineData("double..dot@example.com", false)]
    [InlineData("space in@example.com", false)]
    [InlineData("user@-bad-.com", false)]
    [InlineData("<user@example.com>", false)]
    public void EmailAddress_ValidationRules(string input, bool valid)
    {
        Assert.Equal(valid, EmailAddress.TryParse(input, out _, out _));
    }

    [Fact]
    public void EmailAddress_InternationalDomainIsConvertedToPunycode()
    {
        Assert.Equal("user@xn--mgbh0fb.xn--wgbh1c", EmailAddress.Parse("user@مثال.مصر").Value);
    }

    [Fact]
    public void AttachmentInspector_BlocksDisguisedExecutables()
    {
        var pe = new byte[128];
        pe[0] = (byte)'M';
        pe[1] = (byte)'Z';
        BitConverter.GetBytes(64).CopyTo(pe, 0x3C);
        "PE\0\0"u8.ToArray().CopyTo(pe, 64);

        Assert.NotNull(AttachmentContentInspector.Inspect("photo.png", "image/png", pe));
        Assert.NotNull(AttachmentContentInspector.Inspect("notes.txt", "text/plain", pe));
        Assert.NotNull(AttachmentContentInspector.Inspect("fake.pdf", "application/pdf", "not a pdf"u8.ToArray()));
        Assert.Null(AttachmentContentInspector.Inspect("names.csv", "text/csv", "MZ Corp,Cairo"u8.ToArray()));
    }

    [Fact]
    public void Validator_CollectsEveryErrorIncludingInjectionAndAttachmentRules()
    {
        var validator = new SendEmailRequestValidator(Options.Create(new MessageOptions { MaxAttachmentSizeBytes = 10 }));
        var configuration = SmtpConfiguration.Create(Guid.NewGuid(), ValidDetails(), null, DateTime.UtcNow);
        var request = new SendEmailRequest
        {
            To = [new AddressDto("bad address"), new AddressDto("ok@example.test", "Name\r\nBcc: x@evil.test")],
            Subject = "Hi\nBcc: x@evil.test",
            TextBody = "body",
            Attachments = [new AttachmentDto("big.pdf", "application/pdf", new byte[100]), new AttachmentDto("run.exe", "application/octet-stream", new byte[5])]
        };

        var ex = Assert.Throws<RequestValidationException>(() => validator.ToDraft(request, configuration));

        Assert.Contains(ex.Errors, e => e.StartsWith("To:", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, e => e.Contains("display name", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, e => e.StartsWith("Subject", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, e => e.Contains("big.pdf", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, e => e.Contains("blocked file type", StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_RefusesFromAddressOutsideTheConfigurationSenderDomain()
    {
        var configuration = SmtpConfiguration.Create(Guid.NewGuid(), ValidDetails(), null, DateTime.UtcNow);
        var request = new SendEmailRequest { From = new AddressDto("ceo@bank.example"), To = [new AddressDto("a@example.test")], Subject = "s", TextBody = "b" };

        var strict = new SendEmailRequestValidator(Options.Create(new MessageOptions()));
        var relaxed = new SendEmailRequestValidator(Options.Create(new MessageOptions { RestrictFromToSenderDomain = false }));

        var ex = Assert.Throws<RequestValidationException>(() => strict.ToDraft(request, configuration));
        Assert.Contains(ex.Errors, e => e.Contains("sender domain", StringComparison.Ordinal));
        Assert.Equal("ceo@bank.example", relaxed.ToDraft(request, configuration).From.Value);
        Assert.Equal("noreply@example.test", strict.ToDraft(request with { From = new AddressDto("noreply@example.test") }, configuration).From.Value);
    }

    internal static SmtpConfigurationDetails ValidDetails() => new()
    {
        Name = "test",
        Host = "smtp.example.test",
        Port = 587,
        TlsMode = TlsMode.StartTls,
        AuthMechanism = SmtpAuthMechanism.None,
        ConnectionTimeoutSeconds = 10,
        CommandTimeoutSeconds = 10,
        SenderAddress = "sender@example.test",
        MaxMessageSizeBytes = 1_000_000,
        MaxConcurrentConnections = 2,
        MaxMessagesPerConnection = 10,
        IdleConnectionTimeoutSeconds = 30,
        MaxMessagesPerMinute = 60
    };
}
