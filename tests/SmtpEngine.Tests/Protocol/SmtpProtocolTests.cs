using SmtpEngine.Application.Smtp;
using SmtpEngine.Domain.Enums;
using SmtpEngine.FakeSmtpServer;
using SmtpEngine.Infrastructure.Smtp.Protocol;
using SmtpEngine.Tests.Support;
using Xunit;

namespace SmtpEngine.Tests.Protocol;

public sealed class SmtpProtocolTests
{
    [Fact]
    public async Task T01_SuccessfulSmtpConnection_ReadsGreetingAndQuits()
    {
        await using var harness = SmtpTestHarness.Start();

        var probe = await harness.Transport.ProbeAsync(harness.Endpoint(tls: TlsMode.None, auth: SmtpAuthMechanism.None), CancellationToken.None);

        Assert.True(probe.Succeeded, probe.ErrorMessage);
        Assert.Contains("S: 220 fake.smtp.local", probe.Transcript);
        Assert.Contains("C: QUIT", probe.Transcript);
        Assert.Contains("S: 221", probe.Transcript);
        Assert.Equal(1, harness.Server.ConnectionCount);
    }

    [Fact]
    public async Task T02_EhloResponse_IsParsedIntoCapabilities()
    {
        await using var harness = SmtpTestHarness.Start(o => o.MaxSize = 1234567);

        var probe = await harness.Transport.ProbeAsync(harness.Endpoint(tls: TlsMode.None, auth: SmtpAuthMechanism.None), CancellationToken.None);

        Assert.True(probe.Succeeded, probe.ErrorMessage);
        Assert.Contains("SIZE 1234567", probe.Capabilities);
        Assert.Contains("STARTTLS", probe.Capabilities);
        Assert.Contains("AUTH PLAIN LOGIN", probe.Capabilities);
        Assert.Contains("PIPELINING", probe.Capabilities);
        Assert.Contains("C: EHLO client.smtp-engine.test", probe.Transcript);
    }

    [Fact]
    public void T02_EhloCapabilities_ExposeSizeAuthAndStartTls()
    {
        var reply = new SmtpResponseParser().Parse(
        [
            "250-mx.example.com Hello",
            "250-SIZE 35882577",
            "250-8BITMIME",
            "250-AUTH LOGIN PLAIN XOAUTH2",
            "250-AUTH=LOGIN",
            "250-STARTTLS",
            "250 SMTPUTF8"
        ]);

        var capabilities = SmtpCapabilities.FromEhloReply(reply);

        Assert.Equal(35882577, capabilities.MaxSize);
        Assert.True(capabilities.SupportsStartTls);
        Assert.True(capabilities.SupportsSmtpUtf8);
        Assert.True(capabilities.SupportsAuthMechanism("PLAIN"));
        Assert.True(capabilities.SupportsAuthMechanism("login"));
        Assert.False(capabilities.SupportsAuthMechanism("CRAM-MD5"));
    }

    [Fact]
    public void T03_MultilineResponse_IsParsedWithAllLinesAndEnhancedCode()
    {
        var reply = new SmtpResponseParser().Parse(
        [
            "550-5.7.1 Message rejected because of policy.",
            "550-5.7.1 Please see https://example.test/policy",
            "550 5.7.1 for more information."
        ]);

        Assert.Equal(550, reply.Code);
        Assert.Equal(3, reply.Lines.Count);
        Assert.Equal("5.7.1", reply.EnhancedStatusCode);
        Assert.True(reply.IsPermanentNegative);
        Assert.StartsWith("5.7.1 Please see", reply.Lines[1]);
    }

    [Theory]
    [InlineData("250-first", "251 second")]
    [InlineData("250 done", "250 extra")]
    [InlineData("25O typo", null)]
    [InlineData("250+bad separator", null)]
    public void T03_MalformedMultilineResponse_IsAProtocolViolation(string first, string? second)
    {
        var lines = second is null ? new[] { first } : new[] { first, second };

        var ex = Assert.Throws<SmtpSessionException>(() => new SmtpResponseParser().Parse(lines));

        Assert.Equal(SmtpFailureKind.ProtocolViolation, ex.Kind);
    }

    [Fact]
    public void T03_BareCodeLine_IsAValidSingleLineReply()
    {
        var reply = new SmtpResponseParser().Parse(["250"]);

        Assert.Equal(250, reply.Code);
        Assert.Null(reply.EnhancedStatusCode);
    }

    [Fact]
    public async Task T04_StartTls_UpgradesConnectionAndRepeatsEhlo()
    {
        await using var harness = SmtpTestHarness.Start();

        var probe = await harness.Transport.ProbeAsync(harness.Endpoint(auth: SmtpAuthMechanism.None), CancellationToken.None);

        Assert.True(probe.Succeeded, probe.ErrorMessage);
        Assert.True(probe.TlsEstablished);
        Assert.NotNull(probe.TlsProtocol);
        Assert.DoesNotContain("STARTTLS", probe.Capabilities);
        var transcript = probe.Transcript;
        var startTls = transcript.IndexOf("C: STARTTLS", StringComparison.Ordinal);
        var secondEhlo = transcript.IndexOf("C: EHLO", startTls, StringComparison.Ordinal);
        Assert.True(startTls > 0 && secondEhlo > startTls, "EHLO must be sent again after the TLS upgrade (RFC 3207).");
        Assert.Contains("TLS established", transcript);
    }

    [Fact]
    public async Task T04_ImplicitTls_HandshakesBeforeGreeting()
    {
        await using var harness = SmtpTestHarness.Start(o => o.ImplicitTls = true);

        var probe = await harness.Transport.ProbeAsync(harness.Endpoint(tls: TlsMode.ImplicitTls), CancellationToken.None);

        Assert.True(probe.Succeeded, probe.ErrorMessage);
        Assert.True(probe.TlsEstablished);
        Assert.DoesNotContain("C: STARTTLS", probe.Transcript);
    }

    [Fact]
    public async Task T05_InvalidTlsCertificate_IsRejectedAndNoCredentialsAreSent()
    {
        await using var harness = SmtpTestHarness.Start();

        var probe = await harness.Transport.ProbeAsync(harness.Endpoint(pin: false), CancellationToken.None);

        Assert.False(probe.Succeeded);
        Assert.Equal(SmtpFailureKind.TlsCertificateInvalid, probe.FailureKind);
        Assert.Equal(SmtpTransactionStage.StartTls, probe.StageReached);
        Assert.DoesNotContain(harness.Server.Commands, c => c.StartsWith("AUTH", StringComparison.Ordinal));
    }

    [Fact]
    public async Task T05_PinnedThumbprintMismatch_IsRejected()
    {
        await using var harness = SmtpTestHarness.Start();
        var endpoint = harness.Endpoint() with { PinnedCertificateThumbprint = new string('A', 64) };

        var probe = await harness.Transport.ProbeAsync(endpoint, CancellationToken.None);

        Assert.Equal(SmtpFailureKind.TlsCertificateInvalid, probe.FailureKind);
        Assert.Contains("does not match the pinned thumbprint", probe.ErrorMessage);
    }

    [Fact]
    public async Task T06_AuthLogin_SucceedsAndRedactsCredentials()
    {
        await using var harness = SmtpTestHarness.Start();

        var probe = await harness.Transport.ProbeAsync(harness.Endpoint(auth: SmtpAuthMechanism.Login), CancellationToken.None);

        Assert.True(probe.Succeeded, probe.ErrorMessage);
        Assert.Contains("C: AUTH LOGIN", probe.Transcript);
        Assert.Contains("S: 235", probe.Transcript);
        AssertNoSecrets(probe.Transcript);
    }

    [Fact]
    public async Task T06_AuthPlain_SucceedsAndRedactsCredentials()
    {
        await using var harness = SmtpTestHarness.Start();

        var probe = await harness.Transport.ProbeAsync(harness.Endpoint(auth: SmtpAuthMechanism.Plain), CancellationToken.None);

        Assert.True(probe.Succeeded, probe.ErrorMessage);
        Assert.Contains("C: AUTH PLAIN <redacted>", probe.Transcript);
        AssertNoSecrets(probe.Transcript);
    }

    [Fact]
    public async Task T07_FailedAuthentication_Returns535AndIsReported()
    {
        await using var harness = SmtpTestHarness.Start();

        var probe = await harness.Transport.ProbeAsync(harness.Endpoint(password: "wrong-password"), CancellationToken.None);

        Assert.False(probe.Succeeded);
        Assert.Equal(SmtpTransactionStage.Authentication, probe.StageReached);
        Assert.Equal(535, probe.LastReply?.Code);
        Assert.DoesNotContain("wrong-password", probe.Transcript);
    }

    [Fact]
    public async Task T07_AuthOverPlaintext_IsRefusedBeforeSendingCredentials()
    {
        await using var harness = SmtpTestHarness.Start();

        var probe = await harness.Transport.ProbeAsync(harness.Endpoint(tls: TlsMode.None, auth: SmtpAuthMechanism.Login), CancellationToken.None);

        Assert.Equal(SmtpFailureKind.InsecureAuthenticationRefused, probe.FailureKind);
        Assert.DoesNotContain(harness.Server.Commands, c => c.StartsWith("AUTH", StringComparison.Ordinal));
    }

    [Fact]
    public async Task T07_StartTlsRequiredButNotAdvertised_FailsAsConfiguration()
    {
        await using var harness = SmtpTestHarness.Start(o => o.AdvertiseStartTls = false);

        var probe = await harness.Transport.ProbeAsync(harness.Endpoint(), CancellationToken.None);

        Assert.Equal(SmtpFailureKind.TlsNotSupportedByServer, probe.FailureKind);
    }

    [Fact]
    public async Task T15_ConnectionTimeout_WhenServerNeverGreets()
    {
        await using var harness = SmtpTestHarness.Start(o => o.GreetingDelay = TimeSpan.FromSeconds(10));

        var started = DateTime.UtcNow;
        var probe = await harness.Transport.ProbeAsync(harness.Endpoint(tls: TlsMode.None, auth: SmtpAuthMechanism.None, commandTimeoutSeconds: 1), CancellationToken.None);

        Assert.Equal(SmtpFailureKind.Timeout, probe.FailureKind);
        Assert.Equal(SmtpTransactionStage.Greeting, probe.StageReached);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task T15_ConnectionRefused_IsANetworkFailure()
    {
        await using var harness = SmtpTestHarness.Start();
        var closedPort = harness.Endpoint() with { Port = 1 };

        var probe = await harness.Transport.ProbeAsync(closedPort with { TlsMode = TlsMode.None, AuthMechanism = SmtpAuthMechanism.None }, CancellationToken.None);

        Assert.False(probe.Succeeded);
        Assert.Contains(probe.FailureKind, new[] { SmtpFailureKind.ConnectionRefused, SmtpFailureKind.Timeout, SmtpFailureKind.ConnectionLost });
        Assert.Equal(SmtpTransactionStage.Connecting, probe.StageReached);
    }

    [Fact]
    public async Task HeloFallback_WhenServerRejectsEhlo()
    {
        await using var harness = SmtpTestHarness.Start(o => o.RejectEhlo = true);

        var probe = await harness.Transport.ProbeAsync(harness.Endpoint(tls: TlsMode.None, auth: SmtpAuthMechanism.None), CancellationToken.None);

        Assert.True(probe.Succeeded, probe.ErrorMessage);
        Assert.Contains("C: HELO client.smtp-engine.test", probe.Transcript);
        Assert.Empty(probe.Capabilities);
    }

    private static void AssertNoSecrets(string transcript)
    {
        Assert.DoesNotContain(SmtpTestHarness.Password, transcript);
        Assert.DoesNotContain(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(SmtpTestHarness.Password)), transcript);
        Assert.DoesNotContain(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(SmtpTestHarness.User)), transcript);
    }
}
