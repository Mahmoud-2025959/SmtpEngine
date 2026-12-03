# Architecture

## 1. Layers (Clean Architecture)

```mermaid
flowchart LR
    API[SmtpEngine.API<br/>Minimal APIs, auth, rate limiting] --> APP
    WRK[SmtpEngine.Worker<br/>BackgroundService loops] --> APP
    API --> INF
    API --> PER
    WRK --> INF
    WRK --> PER
    APP[SmtpEngine.Application<br/>use cases, queue processor,<br/>classifier, retry policy, ports] --> DOM[SmtpEngine.Domain<br/>entities, invariants,<br/>state transitions]
    INF[SmtpEngine.Infrastructure<br/>SMTP client, MIME, AES-GCM,<br/>pool, rate limiter] --> APP
    PER[SmtpEngine.Persistence<br/>EF Core, atomic claim, queries] --> APP
```

Dependencies point inwards only. `ArchitectureTests` enforces it: the Domain references nothing of ours,
Application references neither Infrastructure nor Persistence nor EF Core, Infrastructure does not reference
Persistence, and no assembly references MailKit / MimeKit / `System.Net.Mail` / provider SDKs.

| Layer | Owns | Why it is separate |
|---|---|---|
| Domain | `EmailMessage` aggregate (recipients, attachments, attempts, custom headers), `EmailQueueItem`, `SmtpConfiguration`, `DeadLetterMessage`, `EmailAuditLog`, `EmailAddress` | Business rules (allowed status transitions, commit-point semantics, CRLF guards) must hold no matter who calls them. |
| Application | `EmailDeliveryService`, `EmailOperationsService`, `SmtpConfigurationService`, `EmailQueueProcessor`, `MessageDeliveryHandler`, `LeaseRecoveryService`, `SmtpErrorClassifier`, `ExponentialBackoffRetryPolicy`, request validation | Orchestrates the workflow against interfaces; can be tested with in-memory adapters (the in-memory test suite does exactly that). |
| Infrastructure | Protocol (`SmtpConnection`, `SmtpResponseParser`, `SmtpCommandExecutor`, `SmtpClientSession`, authenticators), `SmtpConnectionPool`, `SmtpTransport`, `MimeMessageBuilder`, `AesGcmCredentialProtector`, `SmtpRateLimiter` | Everything that touches sockets, TLS, bytes and crypto. Only BCL APIs. |
| Persistence | `SmtpEngineDbContext`, entity mappings, `EfEmailQueue`, repositories, read/monitoring queries | Swappable storage; SQL Server in production, SQLite in integration tests. |
| API / Worker | Composition roots | Two processes so delivery can scale independently of the HTTP surface. |

## 2. Abstractions and their single responsibility

Every interface below has exactly one production implementation and a reason to exist (testability or a real
variation point); none is a placeholder.

| Abstraction | Implementation | Responsibility |
|---|---|---|
| `ISmtpTransport` (Application) | `SmtpTransport` | "Deliver these bytes to this endpoint" – never throws for SMTP/network failures, returns a `SmtpTransactionResult` (stage, failing reply, per-recipient replies, commit point, transcript). |
| `ISmtpConnectionPool` | `SmtpConnectionPool` | Session leasing, reuse, per-configuration and global limits, idle expiry, health check. |
| `ISmtpClient` | `SmtpClientSession` | One SMTP session: greeting → EHLO → STARTTLS → EHLO → AUTH, then MAIL/RCPT/DATA transactions, RSET, NOOP, QUIT. Tracks the stage and the commit point. |
| `ISmtpConnection` / `ISmtpConnectionFactory` | `SmtpConnection` | TCP connect, TLS handshake (implicit or upgrade), line I/O with per-command timeouts, transcript recording. |
| `ISmtpCommandExecutor` | `SmtpCommandExecutor` | Send a command, read the reply, validate the code before continuing. |
| `ISmtpResponseParser` | `SmtpResponseParser` | RFC 5321 reply grammar, multiline replies, enhanced status codes, DoS limits. |
| `ISmtpAuthenticator` (strategy) + `ISmtpAuthenticatorFactory` | `PlainAuthenticator`, `LoginAuthenticator` | One SASL mechanism each; adding CRAM-MD5 / XOAUTH2 = one new class. |
| `IMimeMessageBuilder` | `MimeMessageBuilder` | RFC 5322 / MIME serialization of the aggregate. |
| `IEmailQueue` | `EfEmailQueue` | Enqueue, atomic batch claim with lease token, expired-lease lookup. |
| `IEmailDeliveryRepository`, `ISmtpConfigurationRepository`, `IDeadLetterRepository`, `IAuditLogRepository`, `IUnitOfWork` | EF repositories / `SmtpEngineDbContext` | Aggregate persistence; one transaction per use case. |
| `IEmailReadQueries`, `IMonitoringQueries` | `EmailReadQueries` | No-tracking projections with filters for the monitoring API. |
| `IRetryPolicy` | `ExponentialBackoffRetryPolicy` | Retry / dead-letter / do-not-retry decision and delay. |
| `ISmtpErrorClassifier` | `SmtpErrorClassifier` | The single place that maps codes + failure kinds to Transient / Permanent / Authentication / Configuration / Network / UnknownOutcome. |
| `ICredentialProtector` | `AesGcmCredentialProtector` | Encrypt/decrypt passwords at rest; key rotation. |
| `ISmtpRateLimiter` | `SmtpRateLimiter` | Messages-per-minute per configuration. |
| `IDeliveryCheckpoint` | `MessageDeliveryHandler.AttemptCheckpoint` | Persists "end-of-data is about to be sent" so a crash afterwards is recognised as an unknown outcome. |
| `IActorContext` | `HttpActorContext`, `WorkerIdentity` | Who is acting, for the audit log. |

## 3. Design patterns used (where they add value)

| Pattern | Where | Benefit |
|---|---|---|
| Strategy | `ISmtpAuthenticator` (PLAIN / LOGIN), `IRetryPolicy` | New mechanisms / policies without touching the session. |
| Factory | `SmtpClientFactory`, `SmtpConnectionFactory`, `SmtpAuthenticatorFactory`, `SmtpEndpointFactory` | Object creation with configuration in one place; the pool creates sessions through a factory. |
| Object pool | `SmtpConnectionPool` + `PooledSmtpClient` lease (`IAsyncDisposable`) | Reuse expensive TLS+AUTH sessions; `await using` guarantees return/close. |
| Composite | `MimeEntity` → `MimeLeaf` / `MimeMultipart` | Any MIME tree (mixed › related › alternative) is built and written recursively. |
| Aggregate + state machine | `EmailMessage`, `EmailQueueItem` | Illegal transitions throw `InvalidStateException`; invariants cannot be bypassed. |
| Unit of Work / Repository | `SmtpEngineDbContext` / repositories | One transaction per use case; persistence is swappable (SQL Server, SQLite, in-memory test adapter). |
| Template of a transaction ("checkpoint" callback) | `IDeliveryCheckpoint` | Transport stays storage-agnostic but the commit point is still persisted before the irreversible step. |
| Options pattern with validation | `*Options` classes, `ValidateDataAnnotations().ValidateOnStart()` | No magic values in code; misconfiguration fails at startup. |

## 4. Decision log

| # | Decision | Alternatives | Reason |
|---|---|---|---|
| D1 | **`Accepted`, never `Delivered`** | One "Sent/Delivered" state | A `250` after DATA only means the server took responsibility (RFC 5321 §6.1). Bounces, spam filtering and mailbox rules happen later. Status descriptions say so explicitly. |
| D2 | **Commit point persisted before `CRLF.CRLF`** | Retry every failure; or never retry after DATA | The only moment delivery can happen is after the end-of-data marker. Persisting the checkpoint first lets us (a) retry safely when we die before it and (b) mark `Unknown` when we die after it – no duplicates, no silent loss. |
| D3 | `Unknown` requires `acceptPossibleDuplicate=true` to retry | Automatic retry | A duplicate e-mail is a business decision (an OTP may be fine, an invoice is not). |
| D4 | Atomic conditional `UPDATE … WHERE Status = Pending` + lease token for claiming | `SELECT … FOR UPDATE SKIP LOCKED` / `UPDLOCK, READPAST` hints; a broker | Provider-agnostic (identical on SQL Server and SQLite), proven by a 10-worker race test; no extra infrastructure. |
| D5 | One queue row per message (unique `EmailMessageId`) + idempotency key unique index | Queue rows per attempt | Natural idempotency anchor: a message can never be enqueued twice; resubmission with the same key returns the original. |
| D6 | Transient = 4xx and network errors **before** the commit point; Permanent = 5xx; AUTH codes and 5xx before MAIL FROM are Authentication / Configuration | Code-class only | Retrying a bad password or an untrusted certificate never succeeds and can lock accounts. |
| D7 | Partial recipient acceptance: accepted recipients are final; 4xx-deferred recipients are retried alone | Retry the whole message | Avoids duplicates to recipients who already accepted. |
| D8 | Connection pool keyed by configuration **version** | Keyed by id | Editing a configuration (password, host) drains old sessions instead of reusing stale credentials. |
| D9 | Stale pooled connection that fails before MAIL FROM is retried once on a fresh connection | Fail the attempt | Servers close idle connections; nothing was transmitted, so the retry is free and safe. |
| D10 | Every body part base64, every header RFC 2047/2231 | 8BITMIME / SMTPUTF8 | Works with every server; Arabic content needs no server extension. |
| D11 | Credentials: AES-256-GCM with key id in the envelope, keys from secrets | DPAPI / Data Protection API | Portable across Windows/Linux containers, authenticated encryption, explicit rotation. |
| D12 | Pinned SHA-256 thumbprint for private-CA servers instead of a "skip validation" switch | `ServerCertificateValidationCallback = true` | The task forbids disabling validation; pinning is stricter than trusting a CA. |
| D13 | API and Worker are separate processes; workers scale horizontally | Worker inside the API | Independent scaling and failure isolation; the database coordinates them. |
| D14 | Minimal APIs + Swagger, no dashboard UI | Angular dashboard | Agreed scope; every metric is available as JSON with filters. |
| D15 | `TimeProvider` everywhere | `DateTime.UtcNow` | Deterministic tests: retries are proven by advancing a manual clock, not by sleeping. |
