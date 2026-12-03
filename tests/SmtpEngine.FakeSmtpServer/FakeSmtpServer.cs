using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace SmtpEngine.FakeSmtpServer;

/// <summary>What the fake server should do in reply to a command. Null from a hook = default behavior.</summary>
public sealed record FakeAction
{
    public string? Reply { get; init; }
    public TimeSpan Delay { get; init; }
    public bool CloseConnection { get; init; }

    public static FakeAction Respond(string reply) => new() { Reply = reply };

    public static FakeAction Drop() => new() { CloseConnection = true };

    public static FakeAction Hang(TimeSpan delay) => new() { Delay = delay };
}

/// <summary>Context passed to scripting hooks.</summary>
public sealed record FakeCommandContext(string Verb, string Argument, string RawLine, int ConnectionNumber, int MessageNumber, bool IsTls, bool IsAuthenticated);

public sealed record ReceivedMessage(string MailFrom, IReadOnlyList<string> Recipients, string Data, int ConnectionNumber, bool ReceivedOverTls, string? AuthenticatedUser);

public sealed class FakeSmtpServerOptions
{
    public string HostName { get; set; } = "fake.smtp.local";
    public X509Certificate2? Certificate { get; set; }
    public bool ImplicitTls { get; set; }
    public bool AdvertiseStartTls { get; set; } = true;
    public long MaxSize { get; set; } = 10 * 1024 * 1024;
    public string[] AuthMechanisms { get; set; } = ["PLAIN", "LOGIN"];
    public Dictionary<string, string> Users { get; set; } = new(StringComparer.Ordinal);
    public bool RequireAuthentication { get; set; }

    /// <summary>When true the server answers EHLO with 502 so the client must fall back to HELO.</summary>
    public bool RejectEhlo { get; set; }

    public TimeSpan GreetingDelay { get; set; }

    /// <summary>Per-recipient RCPT replies, e.g. ["unknown@x.test"] = "550 5.1.1 No such user".</summary>
    public Dictionary<string, string> RecipientReplies { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Replies to the end-of-data marker, consumed in order (then "250"). Lets a test script 450 → 250.</summary>
    public ConcurrentQueue<string> FinalDataReplies { get; } = new();

    /// <summary>Close the socket after the end-of-data marker without replying (the "unknown outcome" scenario).</summary>
    public bool DropAfterEndOfData { get; set; }

    /// <summary>Close the socket in the middle of receiving the message body (before the end marker).</summary>
    public bool DropDuringDataBody { get; set; }

    /// <summary>Generic hook evaluated before the default handling of every command.</summary>
    public Func<FakeCommandContext, FakeAction?>? OnCommand { get; set; }
}

/// <summary>
/// A small, scriptable SMTP server for tests and demos (RFC 5321 subset + STARTTLS + AUTH PLAIN/LOGIN).
/// It records every command and message so tests can assert on exactly what the client sent.
/// </summary>
public sealed class FakeSmtpServer : IAsyncDisposable
{
    private const string Crlf = "\r\n";
    private readonly TcpListener _listener;
    private TcpListener? _ipv6Listener;
    private Task? _ipv6AcceptLoop;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ConcurrentBag<Task> _sessions = [];
    private readonly ConcurrentQueue<ReceivedMessage> _messages = new();
    private readonly ConcurrentQueue<string> _commands = new();
    private Task? _acceptLoop;
    private int _connectionCounter;
    private int _messageCounter;
    private int _activeConnections;
    private int _maxConcurrentConnections;

    public FakeSmtpServer(FakeSmtpServerOptions? options = null, int port = 0)
    {
        Options = options ?? new FakeSmtpServerOptions();
        _listener = new TcpListener(IPAddress.Loopback, port);
    }

    public FakeSmtpServerOptions Options { get; }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public IReadOnlyList<ReceivedMessage> Messages => _messages.ToList();

    public IReadOnlyList<string> Commands => _commands.ToList();

    public int ConnectionCount => _connectionCounter;

    public int MaxConcurrentConnections => _maxConcurrentConnections;

    public Action<string>? Log { get; set; }

    public FakeSmtpServer Start()
    {
        _listener.Start();
        _acceptLoop = AcceptLoopAsync(_listener);

        // "localhost" resolves to ::1 first on Windows; without an IPv6 listener every new connection
        // waits ~2 s for the refused IPv6 attempt before falling back to 127.0.0.1.
        if (Socket.OSSupportsIPv6)
        {
            try
            {
                _ipv6Listener = new TcpListener(IPAddress.IPv6Loopback, Port);
                _ipv6Listener.Start();
                _ipv6AcceptLoop = AcceptLoopAsync(_ipv6Listener);
            }
            catch (SocketException)
            {
                _ipv6Listener = null;
            }
        }

        return this;
    }

    public async ValueTask DisposeAsync()
    {
        await _shutdown.CancelAsync();
        _listener.Stop();
        _ipv6Listener?.Stop();
        try
        {
            if (_acceptLoop is not null)
            {
                await _acceptLoop;
            }

            if (_ipv6AcceptLoop is not null)
            {
                await _ipv6AcceptLoop;
            }

            await Task.WhenAll(_sessions);
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException or IOException)
        {
            // Shutting down.
        }

        _shutdown.Dispose();
    }

    private async Task AcceptLoopAsync(TcpListener listener)
    {
        while (!_shutdown.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(_shutdown.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            var number = Interlocked.Increment(ref _connectionCounter);
            _sessions.Add(Task.Run(() => RunSessionAsync(client, number)));
        }
    }

    private async Task RunSessionAsync(TcpClient client, int connectionNumber)
    {
        var active = Interlocked.Increment(ref _activeConnections);
        UpdateMax(active);
        var session = new Session(this, client, connectionNumber);
        try
        {
            await session.RunAsync(_shutdown.Token);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException or System.Security.Authentication.AuthenticationException)
        {
            Log?.Invoke($"[conn {connectionNumber}] closed: {ex.GetType().Name}");
        }
        finally
        {
            Interlocked.Decrement(ref _activeConnections);
            client.Dispose();
        }
    }

    private void UpdateMax(int active)
    {
        int current;
        while (active > (current = _maxConcurrentConnections))
        {
            Interlocked.CompareExchange(ref _maxConcurrentConnections, active, current);
        }
    }

    private sealed class Session
    {
        private readonly FakeSmtpServer _server;
        private readonly TcpClient _client;
        private readonly int _connectionNumber;
        private Stream _stream;
        private readonly byte[] _buffer = new byte[4096];
        private int _bufferStart;
        private int _bufferEnd;
        private bool _isTls;
        private string? _authenticatedUser;
        private string? _mailFrom;
        private readonly List<string> _recipients = [];

        public Session(FakeSmtpServer server, TcpClient client, int connectionNumber)
        {
            _server = server;
            _client = client;
            _connectionNumber = connectionNumber;
            _stream = client.GetStream();
        }

        private FakeSmtpServerOptions Options => _server.Options;

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            if (Options.ImplicitTls)
            {
                await UpgradeAsync(cancellationToken);
            }

            if (Options.GreetingDelay > TimeSpan.Zero)
            {
                await Task.Delay(Options.GreetingDelay, cancellationToken);
            }

            await WriteAsync($"220 {Options.HostName} ESMTP FakeSmtpServer ready", cancellationToken);
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    return;
                }

                _server._commands.Enqueue(Redact(line));
                _server.Log?.Invoke($"[conn {_connectionNumber}] C: {Redact(line)}");
                var space = line.IndexOf(' ', StringComparison.Ordinal);
                var verb = (space < 0 ? line : line[..space]).ToUpperInvariant();
                var argument = space < 0 ? string.Empty : line[(space + 1)..];
                if (verb is "MAIL" or "RCPT")
                {
                    var colon = line.IndexOf(':', StringComparison.Ordinal);
                    verb = colon > 0 ? line[..colon].ToUpperInvariant().Replace(" ", string.Empty, StringComparison.Ordinal) : verb;
                    argument = colon > 0 ? line[(colon + 1)..].Trim() : argument;
                }

                var context = new FakeCommandContext(verb, argument, line, _connectionNumber, _server._messageCounter, _isTls, _authenticatedUser is not null);
                var custom = Options.OnCommand?.Invoke(context);
                if (custom is not null)
                {
                    if (custom.Delay > TimeSpan.Zero)
                    {
                        await Task.Delay(custom.Delay, cancellationToken);
                    }

                    if (custom.CloseConnection)
                    {
                        return;
                    }

                    if (custom.Reply is not null)
                    {
                        await WriteAsync(custom.Reply, cancellationToken);
                        if (verb == "QUIT")
                        {
                            return;
                        }

                        continue;
                    }
                }

                if (!await HandleAsync(verb, argument, cancellationToken))
                {
                    return;
                }
            }
        }

        private async Task<bool> HandleAsync(string verb, string argument, CancellationToken cancellationToken)
        {
            switch (verb)
            {
                case "EHLO":
                    if (Options.RejectEhlo)
                    {
                        await WriteAsync("502 5.5.1 EHLO not implemented", cancellationToken);
                        return true;
                    }

                    ResetTransaction();
                    await WriteMultilineAsync(250, BuildEhloLines(argument), cancellationToken);
                    return true;
                case "HELO":
                    ResetTransaction();
                    await WriteAsync($"250 {Options.HostName}", cancellationToken);
                    return true;
                case "STARTTLS":
                    if (Options.Certificate is null || _isTls)
                    {
                        await WriteAsync("454 4.7.0 TLS not available", cancellationToken);
                        return true;
                    }

                    await WriteAsync("220 2.0.0 Ready to start TLS", cancellationToken);
                    await UpgradeAsync(cancellationToken);
                    ResetTransaction();
                    return true;
                case "AUTH":
                    await AuthenticateAsync(argument, cancellationToken);
                    return true;
                case "MAILFROM":
                    if (Options.RequireAuthentication && _authenticatedUser is null)
                    {
                        await WriteAsync("530 5.7.0 Authentication required", cancellationToken);
                        return true;
                    }

                    ResetTransaction();
                    _mailFrom = ExtractPath(argument);
                    await WriteAsync("250 2.1.0 Sender OK", cancellationToken);
                    return true;
                case "RCPTTO":
                    if (_mailFrom is null)
                    {
                        await WriteAsync("503 5.5.1 Need MAIL first", cancellationToken);
                        return true;
                    }

                    var recipient = ExtractPath(argument);
                    if (Options.RecipientReplies.TryGetValue(recipient, out var custom))
                    {
                        await WriteAsync(custom, cancellationToken);
                        return true;
                    }

                    _recipients.Add(recipient);
                    await WriteAsync("250 2.1.5 Recipient OK", cancellationToken);
                    return true;
                case "DATA":
                    return await ReceiveDataAsync(cancellationToken);
                case "RSET":
                    ResetTransaction();
                    await WriteAsync("250 2.0.0 Reset OK", cancellationToken);
                    return true;
                case "NOOP":
                    await WriteAsync("250 2.0.0 OK", cancellationToken);
                    return true;
                case "QUIT":
                    await WriteAsync("221 2.0.0 Bye", cancellationToken);
                    return false;
                default:
                    await WriteAsync("500 5.5.2 Command not recognized", cancellationToken);
                    return true;
            }
        }

        private List<string> BuildEhloLines(string clientName)
        {
            var lines = new List<string> { $"{Options.HostName} greets {clientName}", "PIPELINING", $"SIZE {Options.MaxSize}", "8BITMIME", "ENHANCEDSTATUSCODES" };
            if (Options.Certificate is not null && Options.AdvertiseStartTls && !_isTls && !Options.ImplicitTls)
            {
                lines.Add("STARTTLS");
            }

            if (Options.AuthMechanisms.Length > 0)
            {
                lines.Add("AUTH " + string.Join(' ', Options.AuthMechanisms));
            }

            return lines;
        }

        private async Task AuthenticateAsync(string argument, CancellationToken cancellationToken)
        {
            var parts = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var mechanism = parts.Length > 0 ? parts[0].ToUpperInvariant() : string.Empty;
            string? user = null;
            string? password = null;

            if (mechanism == "PLAIN")
            {
                var payload = parts.Length > 1 ? parts[1] : await PromptAsync(string.Empty, cancellationToken);
                var decoded = Decode(payload)?.Split('\0');
                if (decoded is { Length: 3 })
                {
                    user = decoded[1];
                    password = decoded[2];
                }
            }
            else if (mechanism == "LOGIN")
            {
                user = Decode(await PromptAsync(Convert.ToBase64String("Username:"u8.ToArray()), cancellationToken));
                password = Decode(await PromptAsync(Convert.ToBase64String("Password:"u8.ToArray()), cancellationToken));
            }
            else
            {
                await WriteAsync("504 5.5.4 Unrecognized authentication type", cancellationToken);
                return;
            }

            if (user is not null && Options.Users.TryGetValue(user, out var expected) && expected == password)
            {
                _authenticatedUser = user;
                await WriteAsync("235 2.7.0 Authentication successful", cancellationToken);
            }
            else
            {
                await WriteAsync("535 5.7.8 Authentication credentials invalid", cancellationToken);
            }
        }

        private async Task<string> PromptAsync(string challenge, CancellationToken cancellationToken)
        {
            await WriteAsync($"334 {challenge}".TrimEnd(), cancellationToken);
            var line = await ReadLineAsync(cancellationToken) ?? string.Empty;
            _server._commands.Enqueue("<auth payload>");
            return line;
        }

        private async Task<bool> ReceiveDataAsync(CancellationToken cancellationToken)
        {
            if (_mailFrom is null || _recipients.Count == 0)
            {
                await WriteAsync("503 5.5.1 Need RCPT first", cancellationToken);
                return true;
            }

            await WriteAsync("354 Start mail input; end with <CRLF>.<CRLF>", cancellationToken);
            var body = new StringBuilder();
            var lineCount = 0;
            while (true)
            {
                var line = await ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    return false;
                }

                if (Options.DropDuringDataBody && ++lineCount >= 3)
                {
                    return false;
                }

                if (line == ".")
                {
                    break;
                }

                body.Append(line.StartsWith("..", StringComparison.Ordinal) ? line[1..] : line).Append(Crlf);
            }

            var number = Interlocked.Increment(ref _server._messageCounter);
            if (Options.DropAfterEndOfData)
            {
                // The server got the whole message (and may well deliver it) but the client never hears back.
                _server._messages.Enqueue(new ReceivedMessage(_mailFrom, _recipients.ToList(), body.ToString(), _connectionNumber, _isTls, _authenticatedUser));
                return false;
            }

            var reply = Options.FinalDataReplies.TryDequeue(out var scripted) ? scripted : $"250 2.0.0 OK queued as FAKE{number:D6}";
            if (reply.StartsWith('2'))
            {
                _server._messages.Enqueue(new ReceivedMessage(_mailFrom, _recipients.ToList(), body.ToString(), _connectionNumber, _isTls, _authenticatedUser));
            }

            await WriteAsync(reply, cancellationToken);
            ResetTransaction();
            return !reply.StartsWith("421", StringComparison.Ordinal);
        }

        private async Task UpgradeAsync(CancellationToken cancellationToken)
        {
            var ssl = new SslStream(_stream, leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = Options.Certificate }, cancellationToken);
            _stream = ssl;
            _bufferStart = _bufferEnd = 0;
            _isTls = true;
            _authenticatedUser = null;
        }

        private void ResetTransaction()
        {
            _mailFrom = null;
            _recipients.Clear();
        }

        private async Task WriteAsync(string line, CancellationToken cancellationToken)
        {
            _server.Log?.Invoke($"[conn {_connectionNumber}] S: {line}");
            var bytes = Encoding.UTF8.GetBytes(line + Crlf);
            await _stream.WriteAsync(bytes, cancellationToken);
            await _stream.FlushAsync(cancellationToken);
        }

        private async Task WriteMultilineAsync(int code, IReadOnlyList<string> lines, CancellationToken cancellationToken)
        {
            var builder = new StringBuilder();
            for (var i = 0; i < lines.Count; i++)
            {
                builder.Append(code).Append(i == lines.Count - 1 ? ' ' : '-').Append(lines[i]).Append(Crlf);
            }

            _server.Log?.Invoke($"[conn {_connectionNumber}] S: {builder.ToString().TrimEnd()}");
            await _stream.WriteAsync(Encoding.UTF8.GetBytes(builder.ToString()), cancellationToken);
            await _stream.FlushAsync(cancellationToken);
        }

        private async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            var line = new List<byte>();
            while (true)
            {
                if (_bufferStart == _bufferEnd)
                {
                    _bufferStart = 0;
                    _bufferEnd = await _stream.ReadAsync(_buffer, cancellationToken);
                    if (_bufferEnd == 0)
                    {
                        return null;
                    }
                }

                var b = _buffer[_bufferStart++];
                if (b == (byte)'\n')
                {
                    if (line.Count > 0 && line[^1] == (byte)'\r')
                    {
                        line.RemoveAt(line.Count - 1);
                    }

                    return Encoding.UTF8.GetString(line.ToArray());
                }

                line.Add(b);
            }
        }

        private static string ExtractPath(string argument)
        {
            var start = argument.IndexOf('<', StringComparison.Ordinal);
            var end = argument.IndexOf('>', StringComparison.Ordinal);
            return start >= 0 && end > start ? argument[(start + 1)..end] : argument.Split(' ')[0];
        }

        private static string? Decode(string base64)
        {
            try
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(base64.Trim()));
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private static string Redact(string line) =>
            line.StartsWith("AUTH PLAIN ", StringComparison.OrdinalIgnoreCase) ? "AUTH PLAIN <redacted>" : line;
    }
}
