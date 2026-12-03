# SMTP Engine — built from scratch in C# / .NET 8

A standalone engine that **sends, queues, retries, tracks and monitors e-mail** by speaking SMTP itself over
`TcpClient` / `NetworkStream` / `SslStream`. No MailKit, no MimeKit, no `System.Net.Mail`, no provider SDKs —
the SMTP command sequence, response parsing, STARTTLS, AUTH, MIME construction and the delivery workflow are all
implemented in this repository (an architecture test fails the build if a forbidden library is referenced).

| | |
|---|---|
| **Protocol** | EHLO/HELO fallback, STARTTLS + implicit TLS, AUTH PLAIN / LOGIN / anonymous, MAIL FROM (SIZE), RCPT TO, DATA with dot-stuffing, RSET, NOOP, QUIT, multiline replies, enhanced status codes, timeouts on every command |
| **MIME** | RFC 5322 headers, `multipart/mixed › related › alternative`, base64 (76-col), RFC 2047 encoded words (Arabic subjects/names), RFC 2231 file names, inline images (`cid:`), BCC never in headers |
| **Reliability** | persistent queue, atomic multi-worker claiming, exponential backoff + jitter, transient vs permanent classification, dead-letter queue, manual retry, safe cancellation, crash recovery, **unknown-outcome handling (no blind retry after DATA)**, idempotency keys |
| **Performance** | per-configuration connection pool with reuse (≈ 24–33× faster than one connection per message on loopback), per-configuration & global connection limits, per-configuration rate limiting |
| **Security** | TLS certificate validation (+ optional SHA-256 pinning, never disabled), AES-256-GCM credentials at rest with key rotation, redacted transcripts, CRLF / header-injection protection, attachment size / type / signature checks, API-key auth with roles, request rate limiting, audit log |
| **Ops** | REST API + Swagger, monitoring endpoints (status counts, response codes, SMTP timings, configuration health, pool statistics) filterable by date / configuration / status / recipient |

## Solution layout

```
src/
  SmtpEngine.Domain          Entities, value objects, state transitions. No dependencies.
  SmtpEngine.Application     Use cases (send, bulk, validate, status, cancel, retry), queue processor,
                             retry policy, central SMTP error classifier, ports (interfaces).
  SmtpEngine.Infrastructure  The SMTP client (connection, parser, command executor, authenticators,
                             session, pool, transport), MIME builder, AES-GCM protector, rate limiter.
  SmtpEngine.Persistence     EF Core (SQL Server / SQLite): DbContext, mappings, atomic queue claim, queries.
  SmtpEngine.API             Minimal APIs, API-key auth, rate limiting, problem details, Swagger.
  SmtpEngine.Worker          Background service hosting N worker loops (scale out with more processes).
tests/
  SmtpEngine.Tests           T01–T25 + unit / architecture / SQLite / performance tests.
  SmtpEngine.FakeSmtpServer  Scriptable SMTP server (STARTTLS, AUTH, 4xx/5xx, drops, delays) – also a demo CLI.
docs/                        Architecture, protocol, database/ERD, security, API, deployment, tests, performance, demo.
```

## Quick start (local)

Prerequisites: .NET 8 SDK, SQL Server LocalDB (or Docker for SQL Server).

```powershell
# 1. Credential-encryption key (once) – kept in user-secrets, never in appsettings
$key = [Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))   # PowerShell 7+
dotnet user-secrets --project src/SmtpEngine.API    set "SmtpEngine:Security:CredentialEncryption:Keys:k1" $key
dotnet user-secrets --project src/SmtpEngine.Worker set "SmtpEngine:Security:CredentialEncryption:Keys:k1" $key

# 2. Database (applies migrations on startup when ApplyMigrationsOnStartup = true)
dotnet run --project src/SmtpEngine.API        # https://localhost:7180/swagger   (dev key: dev-admin-key-change-me)
dotnet run --project src/SmtpEngine.Worker     # in a second terminal

# 3. A local SMTP server to talk to (or use smtp4dev / Papercut / a real provider)
dotnet run --project tests/SmtpEngine.FakeSmtpServer -- --port 2525 --scenario normal
```

Then follow [`docs/demo-script.md`](docs/demo-script.md) (or [`docs/requests.http`](docs/requests.http)):
create a configuration → validate it (see the redacted SMTP conversation) → send HTML + attachment / Arabic
mail → watch status and attempts.

Docker: `docker compose up --build` starts SQL Server, the API, two workers and the fake SMTP server — see
[`docs/configuration-and-deployment.md`](docs/configuration-and-deployment.md).

## Tests

```bash
dotnet test                                   # unit + protocol + engine + SQLite integration tests
dotnet test --filter "FullyQualifiedName~T17" # one scenario
```

`scripts/verify.ps1` runs restore → build → migration script → all tests and writes logs to `.verify/`.
All 25 required scenarios (T01–T25) are mapped to concrete tests in [`docs/test-report.md`](docs/test-report.md).
The real-provider test runs when the `SMTPENGINE_REAL_*` environment variables are set (test account + controlled recipient).

## Documentation

| Document | Contents |
|---|---|
| [architecture.md](docs/architecture.md) | Layers, abstractions and why each exists, design patterns, decision log |
| [smtp-protocol.md](docs/smtp-protocol.md) | Sequence diagram, real transcript, every step explained, reply-code handling |
| [delivery-reliability.md](docs/delivery-reliability.md) | Queue, claiming, retries, DLQ, idempotency, connection loss after DATA |
| [connection-management.md](docs/connection-management.md) | Pooling, limits, reuse vs new connection trade-offs |
| [database.md](docs/database.md) | ERD, tables, indexes, constraints, key decisions |
| [security.md](docs/security.md) | TLS, credential encryption, redaction, injection protection, API security |
| [api.md](docs/api.md) | Endpoints, roles, examples |
| [configuration-and-deployment.md](docs/configuration-and-deployment.md) | Settings, secrets, providers (Gmail, M365, …), Docker |
| [test-report.md](docs/test-report.md) | T01–T25 mapping and execution results |
| [performance.md](docs/performance.md) | Benchmark results and analysis |
| [demo-script.md](docs/demo-script.md) | Step-by-step mandatory demonstration |
| [review-qa.md](docs/review-qa.md) | Answers to the review questions |
