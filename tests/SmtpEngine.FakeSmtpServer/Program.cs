using SmtpEngine.FakeSmtpServer;

// Stand-alone fake SMTP server for the live demonstration.
//   dotnet run --project tests/SmtpEngine.FakeSmtpServer -- --port 2525 --scenario tempfail-once
// Scenarios:
//   normal            accept everything (STARTTLS + AUTH available; user demo / password demo)
//   tempfail-once     first message gets "450 4.2.0 Mailbox busy", the retry is accepted
//   tempfail-always   every message gets 450 (shows retries exhausting into the dead letter queue)
//   permfail          every message gets "550 5.1.1 Mailbox unavailable" (never retried)
//   drop-after-data   connection closed right after the end-of-data marker (unknown outcome)
//   drop-during-data  connection closed while the body is being transmitted (safe to retry)
//   slow              10 s delay before every reply (timeouts)
//   latency           150 ms before answering DATA, like a real remote server (spreads work across workers)
var port = ReadInt(args, "--port", 2525);
var scenario = Read(args, "--scenario") ?? "normal";
var user = Read(args, "--user") ?? "demo";
var password = Read(args, "--password") ?? "demo-password";

using var certificate = FakeCertificates.CreateSelfSigned("localhost", validDays: 30);
var options = new FakeSmtpServerOptions
{
    Certificate = certificate,
    Users = { [user] = password }
};

switch (scenario)
{
    case "tempfail-once":
        options.FinalDataReplies.Enqueue("450 4.2.0 Mailbox busy, try again later");
        break;
    case "tempfail-always":
        options.OnCommand = c => c.Verb == "DATA" ? FakeAction.Respond("450 4.2.0 Mailbox busy, try again later") : null;
        break;
    case "permfail":
        options.OnCommand = c => c.Verb == "RCPTTO" ? FakeAction.Respond("550 5.1.1 Mailbox unavailable") : null;
        break;
    case "drop-after-data":
        options.DropAfterEndOfData = true;
        break;
    case "drop-during-data":
        options.DropDuringDataBody = true;
        break;
    case "latency":
        options.OnCommand = c => c.Verb == "DATA" ? FakeAction.Hang(TimeSpan.FromMilliseconds(150)) : null;
        break;
    case "slow":
        options.OnCommand = _ => FakeAction.Hang(TimeSpan.FromSeconds(10));
        break;
}

await using var server = new FakeSmtpServer(options, port) { Log = Console.WriteLine };
server.Start();
Console.WriteLine($"Fake SMTP server listening on 127.0.0.1:{server.Port} (scenario: {scenario})");
Console.WriteLine($"STARTTLS certificate SHA-256 thumbprint (use as PinnedCertificateThumbprint): {FakeCertificates.Sha256Thumbprint(certificate)}");
Console.WriteLine($"AUTH user: {user}  (password given on the command line)");
Console.WriteLine("Press Ctrl+C to stop.");

var stop = new TaskCompletionSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.TrySetResult();
};
await stop.Task;

static string? Read(string[] arguments, string name)
{
    var index = Array.IndexOf(arguments, name);
    return index >= 0 && index + 1 < arguments.Length ? arguments[index + 1] : null;
}

static int ReadInt(string[] arguments, string name, int fallback) =>
    int.TryParse(Read(arguments, name), out var value) ? value : fallback;
