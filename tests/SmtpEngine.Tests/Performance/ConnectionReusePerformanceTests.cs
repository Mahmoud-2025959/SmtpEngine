using System.Diagnostics;
using SmtpEngine.Application.Smtp;
using SmtpEngine.Tests.Support;
using Xunit;

namespace SmtpEngine.Tests.Performance;

/// <summary>
/// Measures the cost of opening a new SMTP session (TCP + greeting + EHLO + STARTTLS + TLS handshake + EHLO + AUTH)
/// for every message versus reusing pooled sessions. Results are printed and documented in docs/performance.md.
/// </summary>
public sealed class ConnectionReusePerformanceTests
{
    private const int Messages = 200;
    private const int Parallelism = 4;
    private const string Body = "Subject: perf\r\n\r\nPerformance test body.\r\n";

    [Fact]
    public async Task ConnectionReuse_IsFasterThanANewConnectionPerMessage()
    {
        var fresh = await MeasureAsync(reuse: false);
        var pooled = await MeasureAsync(reuse: true);

        var report = $"""
            SMTP connection strategy benchmark ({Messages} messages, parallelism {Parallelism}, STARTTLS + AUTH LOGIN, loopback fake server)
              New connection per message : {fresh.Elapsed.TotalMilliseconds,8:0} ms total | {fresh.MessagesPerSecond,7:0.0} msg/s | {fresh.Connections,4} TCP connections | avg {fresh.AverageMs,6:0.0} ms/message
              Pooled / reused connections: {pooled.Elapsed.TotalMilliseconds,8:0} ms total | {pooled.MessagesPerSecond,7:0.0} msg/s | {pooled.Connections,4} TCP connections | avg {pooled.AverageMs,6:0.0} ms/message
              Speed-up: {fresh.Elapsed.TotalMilliseconds / pooled.Elapsed.TotalMilliseconds:0.0}x
            """;
        Console.WriteLine(report);

        Assert.Equal(Messages, fresh.Accepted);
        Assert.Equal(Messages, pooled.Accepted);
        Assert.True(pooled.Connections <= Parallelism, $"Pooled run opened {pooled.Connections} connections.");
        Assert.Equal(Messages, fresh.Connections);
        Assert.True(pooled.Elapsed < fresh.Elapsed, report);
    }

    private static async Task<BenchmarkResult> MeasureAsync(bool reuse)
    {
        await using var harness = SmtpTestHarness.Start(transport: o => o.EnableConnectionReuse = reuse);
        var endpoint = harness.Endpoint(maxConcurrent: Parallelism) with { MaxMessagesPerConnection = Messages };
        var durations = new List<double>();
        var accepted = 0;
        var gate = new object();

        var stopwatch = Stopwatch.StartNew();
        await Parallel.ForEachAsync(Enumerable.Range(0, Messages), new ParallelOptions { MaxDegreeOfParallelism = Parallelism }, async (i, _) =>
        {
            SmtpTransactionResult result = await harness.SendAsync(endpoint, Body, $"perf{i}@example.test");
            lock (gate)
            {
                durations.Add(result.Duration.TotalMilliseconds);
                accepted += result.MessageAccepted ? 1 : 0;
            }
        });
        stopwatch.Stop();

        return new BenchmarkResult(stopwatch.Elapsed, accepted, harness.Server.ConnectionCount, durations.Average());
    }

    private sealed record BenchmarkResult(TimeSpan Elapsed, int Accepted, int Connections, double AverageMs)
    {
        public double MessagesPerSecond => Accepted / Elapsed.TotalSeconds;
    }
}
