# Connection management and performance

## What the pool does

* **Per-configuration limit** – a semaphore of `MaxConcurrentConnections` per SMTP configuration. Since sessions are
  only created when no idle session is available, *open* sessions (active + idle) never exceed the limit, which is what
  servers enforce ("421 Too many connections from your IP"). Verified: `ConnectionPool_RespectsPerConfigurationConcurrencyLimit`
  and `T22_ConcurrentProcessing_DeliversAllMessagesWithinConnectionLimits` assert the fake server never saw more.
* **Process-wide limit** – `Transport:MaxTotalConnections` across all configurations.
* **Reuse** – after a successful transaction (or a negative reply followed by `RSET`) the authenticated TLS session is
  parked; the next message starts at `MAIL FROM`.
* **Idle timeout** – parked sessions older than the configuration's `IdleConnectionTimeoutSeconds` are closed (`QUIT`)
  by a sweeper every `IdleSweepIntervalSeconds` and are never handed out.
* **Health check** – a session idle for more than `HealthCheckAfterIdleSeconds` gets `NOOP` before reuse.
* **Stale connection** – if a reused session dies before `MAIL FROM` is accepted, the transaction is retried once on a
  fresh session (nothing was transmitted).
* **Retirement** – a session is closed after `MaxMessagesPerConnection` transactions (some providers cap it).
* **Configuration changes** – pools are keyed by configuration *version*; after an edit the old sessions drain.
* **Disposal** – leases are `IAsyncDisposable` (`await using`), so a session is always returned or closed; broken sessions
  (timeout, protocol violation, `421`) are always closed.
* **Rate limiting** – `MaxMessagesPerMinute` per configuration (sliding window); callers wait instead of failing.

## New connection per message vs reuse – trade-offs

| | New connection per message | Reuse (pool) |
|---|---|---|
| Latency per message | TCP + greeting + EHLO + STARTTLS + TLS handshake + EHLO + AUTH ≈ 6–7 round trips + crypto | only MAIL/RCPT/DATA ≈ 3–4 round trips |
| Throughput (measured, loopback) | ≈ 80–90 msg/s | ≈ 1 900–3 000 msg/s (24–33× faster) |
| Load on the server | a TLS handshake and an AUTH for every mail – may trigger anti-abuse throttling | minimal |
| Failure isolation | perfect: no state carried over | must make sure the session is clean (we only reuse after `250` or a successful `RSET`) |
| Idle resource use | none | open sockets until the idle timeout |
| Stale connections | n/a | server may close idle sessions → handled by NOOP check + one transparent retry |
| Credential changes | picked up immediately | pool keyed by configuration version → old sessions drained |
| Provider limits | many short sessions can hit "connections per minute" limits | must respect "messages per session" caps → `MaxMessagesPerConnection` |

**Decision:** reuse is on by default (`Transport:EnableConnectionReuse = true`) because the handshake dominates the cost
and providers prefer fewer, longer sessions; it can be switched off per environment for strict isolation or for debugging.

## Concurrency model

```
Worker process
 └─ N worker loops (QueueOptions.WorkerCount)          – each claims batches (BatchSize)
     └─ Parallel.ForEachAsync (MaxParallelism)          – one DI scope / DbContext per message
         └─ SmtpRateLimiter (per configuration)        – messages per minute
             └─ SmtpConnectionPool                      – per-configuration + global connection semaphores
```

Several worker processes can run against the same database; claiming is atomic, so adding processes is the way to
scale. Effective SMTP concurrency per configuration is always bounded by `MaxConcurrentConnections` *per process*.

Benchmark details: [performance.md](performance.md).
