# Performance test results

## Benchmark: new connection per message vs connection reuse

Test: `tests/SmtpEngine.Tests/Performance/ConnectionReusePerformanceTests.cs`
— 200 messages, parallelism 4, STARTTLS + TLS 1.3 + AUTH LOGIN on every new session, fake SMTP server on loopback,
2 vCPU Linux container, .NET 8.0. Same transport code; only `Transport:EnableConnectionReuse` differs.

| Run | Strategy | Total | Throughput | TCP connections | Avg per message |
|---|---|---|---|---|---|
| 1 | New connection per message | 2 544 ms | 78.6 msg/s | 200 | 49.2 ms |
| 1 | Pooled / reused | 107 ms | 1 877.4 msg/s | 4 | 2.1 ms |
| 2 | New connection per message | 2 162 ms | 92.5 msg/s | 200 | 42.2 ms |
| 2 | Pooled / reused | 65 ms | 3 073.0 msg/s | 4 | 1.3 ms |

**Speed-up: 24× – 33×.** The test also asserts the pooled run never opens more connections than the concurrency limit.

### Analysis

* A fresh session costs TCP connect + greeting + EHLO + STARTTLS + a full TLS handshake (asymmetric crypto) + EHLO +
  AUTH (2–3 round trips) before the first `MAIL FROM`. On loopback the TLS handshake dominates (~40 ms of the ~45 ms).
* Over a real network every round trip adds the RTT (e.g. 30–80 ms to Gmail / Microsoft 365 from Cairo), so the
  difference grows: ~7 extra round trips per message without reuse vs ~4 total with reuse.
* Providers also rate-limit *connections* and *authentications*, so reuse avoids throttling, not just latency.
* Reuse cost: idle sockets (bounded by `MaxConcurrentConnections` and closed after `IdleConnectionTimeoutSeconds`) and
  the need to detect stale sessions (NOOP + one transparent retry before MAIL FROM).

## Concurrency / correctness under load

| Test | Load | Result |
|---|---|---|
| `T19_DuplicateQueueProcessing_ConcurrentWorkersNeverClaimTheSameMessage` | 8 workers racing for 20 messages | 20 deliveries, every message exactly 1 attempt |
| `T22_ConcurrentProcessing_DeliversAllMessagesWithinConnectionLimits` | 30 messages, 3 workers, server delays DATA 50 ms, limit 3 connections | 30 delivered, server never saw > 3 concurrent connections, connections reused |
| `ConnectionPool_RespectsPerConfigurationConcurrencyLimit` | 8 parallel sends, limit 2, 150 ms DATA delay | max 2 concurrent connections observed |
| `T19_ConcurrentClaims_OnTheDatabaseNeverOverlap` (SQLite) | 10 claimers × batch 10 over 40 rows | 40 distinct claims, no overlap |

## Tuning knobs

| Setting | Effect |
|---|---|
| `Queue:BatchSize`, `Queue:MaxParallelism`, `Queue:WorkerCount`, number of Worker processes | throughput of the queue |
| `MaxConcurrentConnections` (per configuration) | parallel SMTP sessions to one server – keep within the provider's limit |
| `MaxMessagesPerConnection` | provider caps on messages per session |
| `MaxMessagesPerMinute` | provider sending quotas |
| `Transport:EnableConnectionReuse` | 24–33× on loopback; larger over real networks |

## How to reproduce

```bash
dotnet test --filter "FullyQualifiedName~ConnectionReusePerformanceTests" --logger "console;verbosity=detailed"
```
