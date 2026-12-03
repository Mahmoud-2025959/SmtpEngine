using System.Globalization;
using SmtpEngine.Application.Abstractions;
using SmtpEngine.Application.Smtp;
using SmtpEngine.Domain.Enums;
using SmtpEngine.Infrastructure.Smtp.Authentication;
using SmtpEngine.Infrastructure.Smtp.Connection;
using SmtpEngine.Infrastructure.Smtp.Protocol;

namespace SmtpEngine.Infrastructure.Smtp.Client;

/// <summary>An SMTP client session: connection setup (greeting, EHLO, STARTTLS, AUTH) and mail transactions.</summary>
public interface ISmtpClient : IAsyncDisposable
{
    SmtpTransactionStage Stage { get; }

    SmtpCapabilities Capabilities { get; }

    bool IsTlsActive { get; }

    string? TlsProtocol { get; }

    /// <summary>The connection is open, authenticated (if required) and not broken.</summary>
    bool IsUsable { get; }

    int TransactionsCompleted { get; }

    SmtpTranscript Transcript { get; set; }

    /// <summary>Replies to RCPT TO in the current / last transaction.</summary>
    IReadOnlyList<RecipientReply> RecipientReplies { get; }

    bool CommitPointReached { get; }

    Task OpenAsync(CancellationToken cancellationToken);

    /// <summary>MAIL FROM → RCPT TO (each) → DATA → content → "." → final reply. Throws <see cref="SmtpSessionException"/> on failure.</summary>
    Task<SmtpReply> SendMailAsync(SmtpEnvelope envelope, ReadOnlyMemory<byte> content, IDeliveryCheckpoint checkpoint, CancellationToken cancellationToken);

    Task ResetAsync(CancellationToken cancellationToken);

    Task<bool> NoopAsync(CancellationToken cancellationToken);

    Task QuitAsync(CancellationToken cancellationToken);
}

public sealed class SmtpClientSession : ISmtpClient
{
    private static readonly int[] HeloFallbackCodes =
    [
        SmtpReplyCode.SyntaxError, SmtpReplyCode.CommandNotImplemented, SmtpReplyCode.ParameterNotImplemented
    ];

    private readonly SmtpEndpoint _endpoint;
    private readonly ISmtpConnectionFactory _connectionFactory;
    private readonly ISmtpAuthenticatorFactory _authenticatorFactory;
    private readonly List<RecipientReply> _recipientReplies = [];
    private ISmtpConnection? _connection;
    private ISmtpCommandExecutor? _executor;
    private bool _authenticated;
    private SmtpTranscript _transcript;

    public SmtpClientSession(SmtpEndpoint endpoint, ISmtpConnectionFactory connectionFactory, ISmtpAuthenticatorFactory authenticatorFactory, SmtpTranscript transcript)
    {
        _endpoint = endpoint;
        _connectionFactory = connectionFactory;
        _authenticatorFactory = authenticatorFactory;
        _transcript = transcript;
    }

    public SmtpTransactionStage Stage { get; private set; } = SmtpTransactionStage.NotStarted;

    public SmtpCapabilities Capabilities { get; private set; } = SmtpCapabilities.None;

    public bool IsTlsActive => _connection?.IsTlsActive ?? false;

    public string? TlsProtocol => _connection?.TlsProtocol;

    public bool IsUsable => _connection is { IsBroken: false } && (_authenticated || _endpoint.AuthMechanism == SmtpAuthMechanism.None);

    public int TransactionsCompleted { get; private set; }

    public bool CommitPointReached { get; private set; }

    public IReadOnlyList<RecipientReply> RecipientReplies => _recipientReplies;

    public SmtpTranscript Transcript
    {
        get => _transcript;
        set
        {
            _transcript = value;
            if (_connection is not null)
            {
                _connection.Transcript = value;
            }
        }
    }

    public async Task OpenAsync(CancellationToken cancellationToken)
    {
        Stage = SmtpTransactionStage.Connecting;
        _connection = await _connectionFactory.ConnectAsync(_endpoint, Transcript, cancellationToken);
        _executor = new SmtpCommandExecutor(_connection);

        Stage = SmtpTransactionStage.Greeting;
        var greeting = await _executor.ReadAsync(cancellationToken);
        if (greeting.Code != SmtpReplyCode.ServiceReady)
        {
            throw SmtpSessionException.Unexpected("greeting", greeting);
        }

        Stage = SmtpTransactionStage.Ehlo;
        await HelloAsync(cancellationToken);

        if (_endpoint.TlsMode == TlsMode.StartTls)
        {
            await StartTlsAsync(cancellationToken);
        }

        if (_endpoint.AuthMechanism != SmtpAuthMechanism.None)
        {
            await AuthenticateAsync(cancellationToken);
        }
    }

    public async Task<SmtpReply> SendMailAsync(SmtpEnvelope envelope, ReadOnlyMemory<byte> content, IDeliveryCheckpoint checkpoint, CancellationToken cancellationToken)
    {
        var executor = _executor ?? throw new InvalidOperationException("The session is not open.");
        _recipientReplies.Clear();
        CommitPointReached = false;

        Stage = SmtpTransactionStage.MailFrom;
        var encoded = SmtpDataEncoder.Encode(content.Span);
        EnsureSizeAllowed(encoded.LongLength);
        await executor.ExpectAsync(BuildMailFrom(envelope, encoded.LongLength), null, cancellationToken, SmtpReplyCode.Ok);

        Stage = SmtpTransactionStage.RcptTo;
        await SendRecipientsAsync(executor, envelope.Recipients, cancellationToken);

        Stage = SmtpTransactionStage.Data;
        await executor.ExpectAsync(SmtpCommand.Data, null, cancellationToken, SmtpReplyCode.StartMailInput);

        Stage = SmtpTransactionStage.SendingContent;
        await _connection!.WriteRawAsync(encoded, $"<message content: {encoded.Length.ToString(CultureInfo.InvariantCulture)} bytes, dot-stuffed>", cancellationToken);

        try
        {
            await checkpoint.MarkCommitPointAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not SmtpSessionException)
        {
            // Without a persisted commit point we must not let the server accept the message: abandon the connection
            // before the end-of-data marker. RFC 5321 §4.1.1.4 – an unterminated DATA section is discarded.
            await _connection.DisposeAsync();
            throw new SmtpSessionException(SmtpFailureKind.CheckpointFailed, "The commit point could not be persisted; the message was not submitted.", null, ex);
        }

        // From here on the server may accept at any moment. Cancellation is ignored: only the command timeout applies,
        // so a shutdown does not turn a likely-accepted message into an unknown outcome.
        CommitPointReached = true;
        Stage = SmtpTransactionStage.AwaitingFinalReply;
        await _connection.WriteRawAsync(SmtpWire.EndOfData, ".", CancellationToken.None);
        var finalReply = await executor.ReadAsync(CancellationToken.None);

        Stage = SmtpTransactionStage.Completed;
        if (finalReply.Code != SmtpReplyCode.Ok)
        {
            throw SmtpSessionException.Unexpected("end of DATA", finalReply);
        }

        TransactionsCompleted++;
        return finalReply;
    }

    public async Task ResetAsync(CancellationToken cancellationToken)
    {
        var executor = _executor ?? throw new InvalidOperationException("The session is not open.");
        await executor.ExpectAsync(SmtpCommand.Reset, null, cancellationToken, SmtpReplyCode.Ok);
        _recipientReplies.Clear();
        CommitPointReached = false;
        Stage = SmtpTransactionStage.NotStarted;
    }

    public async Task<bool> NoopAsync(CancellationToken cancellationToken)
    {
        if (_executor is null || _connection is not { IsBroken: false })
        {
            return false;
        }

        try
        {
            return (await _executor.ExecuteAsync(SmtpCommand.Noop, null, cancellationToken)).Code == SmtpReplyCode.Ok;
        }
        catch (SmtpSessionException)
        {
            return false;
        }
    }

    public async Task QuitAsync(CancellationToken cancellationToken)
    {
        if (_executor is null || _connection is not { IsBroken: false })
        {
            return;
        }

        Stage = SmtpTransactionStage.Quit;
        try
        {
            await _executor.ExecuteAsync(SmtpCommand.Quit, null, cancellationToken);
        }
        catch (SmtpSessionException)
        {
            // QUIT is a courtesy; the connection is closed either way.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
    }

    private async Task HelloAsync(CancellationToken cancellationToken)
    {
        var executor = _executor!;
        var reply = await executor.ExecuteAsync($"{SmtpCommand.Ehlo} {_endpoint.ClientHostName}", null, cancellationToken);
        if (reply.Code == SmtpReplyCode.Ok)
        {
            Capabilities = SmtpCapabilities.FromEhloReply(reply);
            return;
        }

        if (!HeloFallbackCodes.Contains(reply.Code))
        {
            throw SmtpSessionException.Unexpected(SmtpCommand.Ehlo, reply);
        }

        // Pre-ESMTP server: HELO works but no extensions (no STARTTLS, no AUTH, no SIZE).
        await executor.ExpectAsync($"{SmtpCommand.Helo} {_endpoint.ClientHostName}", null, cancellationToken, SmtpReplyCode.Ok);
        Capabilities = SmtpCapabilities.None;
    }

    private async Task StartTlsAsync(CancellationToken cancellationToken)
    {
        Stage = SmtpTransactionStage.StartTls;
        if (!Capabilities.SupportsStartTls)
        {
            throw new SmtpSessionException(SmtpFailureKind.TlsNotSupportedByServer, "TLS is required by the configuration but the server does not advertise STARTTLS.");
        }

        await _executor!.ExpectAsync(SmtpCommand.StartTls, null, cancellationToken, SmtpReplyCode.ServiceReady);
        await _connection!.UpgradeToTlsAsync(cancellationToken);

        // RFC 3207 §4.2: forget everything learned before TLS and greet again.
        Capabilities = SmtpCapabilities.None;
        Stage = SmtpTransactionStage.Ehlo;
        await HelloAsync(cancellationToken);
    }

    private async Task AuthenticateAsync(CancellationToken cancellationToken)
    {
        Stage = SmtpTransactionStage.Authentication;
        if (!IsTlsActive)
        {
            throw new SmtpSessionException(SmtpFailureKind.InsecureAuthenticationRefused, "Refusing to send credentials over an unencrypted connection.");
        }

        var credentials = _endpoint.Credentials
            ?? throw new SmtpSessionException(SmtpFailureKind.AuthMechanismNotSupported, "Authentication is configured but no credentials are available.");
        var authenticator = _authenticatorFactory.Get(_endpoint.AuthMechanism);
        if (!Capabilities.SupportsAuthMechanism(authenticator.Keyword))
        {
            var advertised = Capabilities.AuthMechanisms.Count == 0 ? "none" : string.Join(", ", Capabilities.AuthMechanisms);
            throw new SmtpSessionException(SmtpFailureKind.AuthMechanismNotSupported, $"The server does not support AUTH {authenticator.Keyword} (advertised: {advertised}).");
        }

        await authenticator.AuthenticateAsync(_executor!, credentials, cancellationToken);
        _authenticated = true;
    }

    private void EnsureSizeAllowed(long size)
    {
        if (size > _endpoint.MaxMessageSizeBytes)
        {
            throw new SmtpSessionException(SmtpFailureKind.MessageTooLarge, $"The message is {size} bytes; the configuration allows {_endpoint.MaxMessageSizeBytes}.");
        }

        if (Capabilities.MaxSize is { } serverMax && size > serverMax)
        {
            throw new SmtpSessionException(SmtpFailureKind.MessageTooLarge, $"The message is {size} bytes; the server advertises SIZE {serverMax}.");
        }
    }

    private string BuildMailFrom(SmtpEnvelope envelope, long size)
    {
        var command = $"{SmtpCommand.MailFrom}<{envelope.MailFrom}>";
        if (Capabilities.SupportsSize)
        {
            command += $" {SmtpParameter.Size}{size.ToString(CultureInfo.InvariantCulture)}";
        }

        if (envelope.RequiresUtf8)
        {
            if (!Capabilities.SupportsSmtpUtf8)
            {
                throw new SmtpSessionException(SmtpFailureKind.ProtocolViolation, "The message needs SMTPUTF8 but the server does not support it.");
            }

            command += $" {SmtpParameter.SmtpUtf8}";
        }

        return command;
    }

    private async Task SendRecipientsAsync(ISmtpCommandExecutor executor, IReadOnlyList<string> recipients, CancellationToken cancellationToken)
    {
        foreach (var recipient in recipients)
        {
            var reply = await executor.ExecuteAsync($"{SmtpCommand.RcptTo}<{recipient}>", null, cancellationToken);
            _recipientReplies.Add(new RecipientReply(recipient, reply));
            if (reply.Code == SmtpReplyCode.ServiceUnavailable)
            {
                throw SmtpSessionException.Unexpected(SmtpCommand.RcptTo, reply);
            }
        }

        if (_recipientReplies.All(r => !SmtpReplyCode.IsAcceptedRecipient(r.Reply.Code)))
        {
            await TryResetAsync(cancellationToken);
            var last = _recipientReplies[^1].Reply;
            throw new SmtpSessionException(SmtpFailureKind.AllRecipientsRejected, $"Every recipient was refused (last: {last}).", last);
        }
    }

    private async Task TryResetAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _executor!.ExpectAsync(SmtpCommand.Reset, null, cancellationToken, SmtpReplyCode.Ok);
        }
        catch (SmtpSessionException)
        {
            // The transaction is abandoned anyway; the pool will discard a broken connection.
        }
    }
}
