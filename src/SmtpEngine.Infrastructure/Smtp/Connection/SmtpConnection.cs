using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Logging;
using SmtpEngine.Application.Smtp;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Infrastructure.Smtp.Protocol;

namespace SmtpEngine.Infrastructure.Smtp.Connection;

/// <summary>A single TCP (optionally TLS) connection to an SMTP server, with timeouts on every operation.</summary>
public interface ISmtpConnection : IAsyncDisposable
{
    bool IsTlsActive { get; }

    string? TlsProtocol { get; }

    /// <summary>True after a timeout, socket error or protocol violation: the connection must be discarded.</summary>
    bool IsBroken { get; }

    SmtpTranscript Transcript { get; set; }

    Task UpgradeToTlsAsync(CancellationToken cancellationToken);

    Task<SmtpReply> ReadReplyAsync(CancellationToken cancellationToken);

    /// <param name="transcriptLine">What to record instead of <paramref name="line"/> (used to redact credentials).</param>
    Task WriteLineAsync(string line, string? transcriptLine, CancellationToken cancellationToken);

    Task WriteRawAsync(ReadOnlyMemory<byte> content, string transcriptNote, CancellationToken cancellationToken);
}

public interface ISmtpConnectionFactory
{
    Task<ISmtpConnection> ConnectAsync(SmtpEndpoint endpoint, SmtpTranscript transcript, CancellationToken cancellationToken);
}

public sealed class SmtpConnectionFactory : ISmtpConnectionFactory
{
    private readonly ISmtpResponseParser _parser;
    private readonly SmtpTransportOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<SmtpConnection> _logger;

    public SmtpConnectionFactory(ISmtpResponseParser parser, Microsoft.Extensions.Options.IOptions<SmtpTransportOptions> options, TimeProvider clock, ILogger<SmtpConnection> logger)
    {
        _parser = parser;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    public async Task<ISmtpConnection> ConnectAsync(SmtpEndpoint endpoint, SmtpTranscript transcript, CancellationToken cancellationToken) =>
        await SmtpConnection.OpenAsync(endpoint, _parser, transcript, _options, _clock, _logger, cancellationToken);
}

public sealed class SmtpConnection : ISmtpConnection
{
    private readonly TcpClient _client;
    private readonly SmtpEndpoint _endpoint;
    private readonly ISmtpResponseParser _parser;
    private readonly SmtpTransportOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly SmtpLineReader _reader;
    private Stream _stream;

    private SmtpConnection(
        TcpClient client,
        Stream stream,
        SmtpEndpoint endpoint,
        ISmtpResponseParser parser,
        SmtpTranscript transcript,
        SmtpTransportOptions options,
        TimeProvider clock,
        ILogger logger)
    {
        _client = client;
        _stream = stream;
        _endpoint = endpoint;
        _parser = parser;
        Transcript = transcript;
        _options = options;
        _clock = clock;
        _logger = logger;
        _reader = new SmtpLineReader(stream, options.MaxReplyLineLength);
    }

    public bool IsTlsActive => _stream is SslStream { IsAuthenticated: true };

    public string? TlsProtocol => (_stream as SslStream)?.SslProtocol.ToString();

    public bool IsBroken { get; private set; }

    public SmtpTranscript Transcript { get; set; }

    public static async Task<SmtpConnection> OpenAsync(
        SmtpEndpoint endpoint,
        ISmtpResponseParser parser,
        SmtpTranscript transcript,
        SmtpTransportOptions options,
        TimeProvider clock,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var client = new TcpClient { NoDelay = true };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(endpoint.ConnectionTimeout);
        try
        {
            transcript.Info($"Connecting to {endpoint.Host}:{endpoint.Port} ({endpoint.TlsMode})");
            await client.ConnectAsync(endpoint.Host, endpoint.Port, timeout.Token);
            Stream stream = client.GetStream();
            var connection = new SmtpConnection(client, stream, endpoint, parser, transcript, options, clock, logger);
            if (endpoint.TlsMode == TlsMode.ImplicitTls)
            {
                await connection.NegotiateTlsAsync(timeout.Token);
            }

            return connection;
        }
        catch (Exception ex) when (ex is not SmtpSessionException)
        {
            client.Dispose();
            throw MapConnectException(ex, endpoint, timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested, cancellationToken);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public async Task UpgradeToTlsAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_endpoint.ConnectionTimeout);
        try
        {
            await NegotiateTlsAsync(timeout.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            IsBroken = true;
            throw new SmtpSessionException(SmtpFailureKind.Timeout, "The TLS handshake timed out.", null, ex);
        }
    }

    public Task<SmtpReply> ReadReplyAsync(CancellationToken cancellationToken) =>
        RunWithCommandTimeoutAsync(async token =>
        {
            var reply = await _parser.ReadReplyAsync(_reader, token);
            for (var i = 0; i < reply.Lines.Count; i++)
            {
                var separator = i == reply.Lines.Count - 1 ? SmtpWire.ReplyLastLine : SmtpWire.ReplyContinuation;
                RecordServer($"{reply.Code}{separator}{reply.Lines[i]}");
            }

            return reply;
        }, cancellationToken);

    public Task WriteLineAsync(string line, string? transcriptLine, CancellationToken cancellationToken) =>
        RunWithCommandTimeoutAsync(async token =>
        {
            RecordClient(transcriptLine ?? line);
            var bytes = Encoding.UTF8.GetBytes(line + SmtpWire.LineTerminator);
            await _stream.WriteAsync(bytes, token);
            await _stream.FlushAsync(token);
            return true;
        }, cancellationToken);

    public Task WriteRawAsync(ReadOnlyMemory<byte> content, string transcriptNote, CancellationToken cancellationToken) =>
        RunWithCommandTimeoutAsync(async token =>
        {
            RecordClient(transcriptNote);
            await _stream.WriteAsync(content, token);
            await _stream.FlushAsync(token);
            return true;
        }, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        IsBroken = true;
        try
        {
            await _stream.DisposeAsync();
        }
        catch (IOException)
        {
            // The peer may already have gone away; nothing else to release.
        }

        _client.Dispose();
    }

    private async Task NegotiateTlsAsync(CancellationToken cancellationToken)
    {
        _reader.SwitchStream(Stream.Null);
        var validator = new TlsCertificateValidator(_endpoint.PinnedCertificateThumbprint, _clock);
        var sslStream = new SslStream(_stream, leaveInnerStreamOpen: false);
        var authentication = new SslClientAuthenticationOptions
        {
            TargetHost = _endpoint.Host,
            RemoteCertificateValidationCallback = validator.Validate,
            CertificateRevocationCheckMode = _options.CheckCertificateRevocation ? X509RevocationMode.Online : X509RevocationMode.NoCheck,
            EnabledSslProtocols = SslProtocols.None
        };

        try
        {
            await sslStream.AuthenticateAsClientAsync(authentication, cancellationToken);
        }
        catch (AuthenticationException ex)
        {
            IsBroken = true;
            await sslStream.DisposeAsync();
            var invalidCertificate = validator.FailureReason is not null;
            Transcript.Info(invalidCertificate ? $"TLS certificate rejected: {validator.FailureReason}" : $"TLS handshake failed: {ex.Message}");
            throw new SmtpSessionException(
                invalidCertificate ? SmtpFailureKind.TlsCertificateInvalid : SmtpFailureKind.TlsHandshakeFailed,
                invalidCertificate ? $"TLS certificate validation failed: {validator.FailureReason}" : $"TLS handshake failed: {ex.Message}",
                null,
                ex);
        }
        catch (IOException ex)
        {
            IsBroken = true;
            await sslStream.DisposeAsync();
            throw new SmtpSessionException(SmtpFailureKind.TlsHandshakeFailed, $"TLS handshake failed: {ex.Message}", null, ex);
        }

        _stream = sslStream;
        _reader.SwitchStream(sslStream);
        Transcript.Info($"TLS established ({sslStream.SslProtocol}, {sslStream.NegotiatedCipherSuite}); certificate subject: {sslStream.RemoteCertificate?.Subject}");
    }

    private async Task<T> RunWithCommandTimeoutAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        if (IsBroken)
        {
            throw new SmtpSessionException(SmtpFailureKind.ConnectionLost, "The connection is no longer usable.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_endpoint.CommandTimeout);
        try
        {
            return await operation(timeout.Token);
        }
        catch (SmtpSessionException ex)
        {
            IsBroken |= ex.ConnectionUnusable;
            throw;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            IsBroken = true;
            Transcript.Info($"No response within the command timeout ({_endpoint.CommandTimeout.TotalSeconds:0}s).");
            throw new SmtpSessionException(SmtpFailureKind.Timeout, $"The server did not respond within {_endpoint.CommandTimeout.TotalSeconds:0} seconds.", null, ex);
        }
        catch (OperationCanceledException ex)
        {
            IsBroken = true;
            throw new SmtpSessionException(SmtpFailureKind.Cancelled, "The operation was cancelled.", null, ex);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            IsBroken = true;
            Transcript.Info($"Connection lost: {ex.Message}");
            throw new SmtpSessionException(SmtpFailureKind.ConnectionLost, $"The connection was lost: {ex.Message}", null, ex);
        }
    }

    private void RecordClient(string line)
    {
        Transcript.Client(line);
        if (_options.LogTranscript)
        {
            _logger.LogDebug("SMTP {Host} C: {Line}", _endpoint.Host, line);
        }
    }

    private void RecordServer(string line)
    {
        Transcript.Server(line);
        if (_options.LogTranscript)
        {
            _logger.LogDebug("SMTP {Host} S: {Line}", _endpoint.Host, line);
        }
    }

    private static SmtpSessionException MapConnectException(Exception ex, SmtpEndpoint endpoint, bool timedOut, CancellationToken cancellationToken)
    {
        if (ex is OperationCanceledException)
        {
            return cancellationToken.IsCancellationRequested
                ? new SmtpSessionException(SmtpFailureKind.Cancelled, "Connecting was cancelled.", null, ex)
                : new SmtpSessionException(SmtpFailureKind.Timeout, $"Could not connect to {endpoint.Host}:{endpoint.Port} within {endpoint.ConnectionTimeout.TotalSeconds:0} seconds.", null, ex);
        }

        if (ex is SocketException socket)
        {
            var kind = socket.SocketErrorCode switch
            {
                SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => SmtpFailureKind.HostNotFound,
                SocketError.ConnectionRefused => SmtpFailureKind.ConnectionRefused,
                SocketError.TimedOut => SmtpFailureKind.Timeout,
                _ => SmtpFailureKind.ConnectionLost
            };
            return new SmtpSessionException(kind, $"Could not connect to {endpoint.Host}:{endpoint.Port}: {socket.SocketErrorCode}.", null, ex);
        }

        return new SmtpSessionException(timedOut ? SmtpFailureKind.Timeout : SmtpFailureKind.ConnectionLost, $"Could not connect to {endpoint.Host}:{endpoint.Port}: {ex.Message}", null, ex);
    }
}
