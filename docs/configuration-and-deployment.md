# Configuration and deployment guide

## 1. Settings (appsettings + environment variables)

Everything is bound to validated options classes (`ValidateDataAnnotations().ValidateOnStart()`), so an invalid value
stops the process at startup. Environment variables override JSON with `__` as separator
(e.g. `SmtpEngine__Queue__WorkerCount=4`).

| Section | Key | Default | Meaning |
|---|---|---|---|
| `ConnectionStrings` | `SmtpEngine` | LocalDB | Database connection string |
| `SmtpEngine:Database` | `Provider` | `SqlServer` | `SqlServer` or `Sqlite` |
| | `ApplyMigrationsOnStartup` | `true` | migrate (SQL Server) / create (SQLite) at startup |
| `SmtpEngine:Messages` | `DefaultSmtpConfigurationName` | – | used when a request names no configuration |
| | `MessageIdDomain` | `smtp-engine.local` | right side of generated `Message-ID`s – set your domain |
| | `RestrictFromToSenderDomain` | `true` | From overrides must stay in the configuration sender's domain |
| | `MaxRecipientsPerMessage` / `MaxMessagesPerBulkRequest` | 100 / 500 | |
| | `MaxAttachmentCount` / `MaxAttachmentSizeBytes` / `MaxTotalAttachmentSizeBytes` | 20 / 10 MB / 25 MB | |
| | `BlockedAttachmentExtensions` | executables & scripts | |
| `SmtpEngine:Retry` | `MaxAttempts` / `BaseDelaySeconds` / `MaxDelaySeconds` / `JitterFactor` | 5 / 30 / 3600 / 0.2 | exponential backoff |
| `SmtpEngine:Queue` | `BatchSize` / `MaxParallelism` | 20 / 8 | per worker loop |
| | `WorkerCount` | 1 | loops per worker process |
| | `LeaseDurationSeconds` | 600 | must exceed the longest SMTP transaction |
| | `PollingIntervalSeconds` | 2 | idle polling (±25 % jitter) |
| | `DisabledConfigurationDelaySeconds` | 300 | |
| `SmtpEngine:Transport` | `CheckCertificateRevocation` | `true` | |
| | `MaxTotalConnections` | 64 | process-wide cap |
| | `EnableConnectionReuse` | `true` | pool on/off |
| | `IdleSweepIntervalSeconds` / `HealthCheckAfterIdleSeconds` | 15 / 5 | |
| | `LogTranscript` | `false` | log redacted transcript lines at Debug |
| `SmtpEngine:Security:CredentialEncryption` | `ActiveKeyId`, `Keys:{id}` | `k1`, – | **secret** – base64 256-bit keys |
| `SmtpEngine:Api` | `Keys[]` (`Name`, `KeySha256`, `Roles`) | dev keys in Development only | API clients |
| | `RateLimit:PermitLimit` / `WindowSeconds` | 120 / 60 | per client on submission endpoints |

Per-server settings (host, port, TLS mode, auth, timeouts, sender, size limit, concurrency, rate, pin) are **data**, managed
through `/api/smtp-configurations` – nothing provider-specific is hard-coded.

## 2. Secrets

| Environment | Where |
|---|---|
| Development | `dotnet user-secrets` (API and Worker share the same `UserSecretsId`) |
| Docker | `.env` file (not committed) → environment variables |
| Production | Azure Key Vault / AWS Secrets Manager / Kubernetes secrets → environment variables |

Generate a key: `[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))` (PowerShell 7)
or `openssl rand -base64 32`. **API and Worker must use the same keys** (both decrypt passwords).

## 3. Example SMTP configurations

| Provider | Host | Port | TlsMode | Auth | Notes |
|---|---|---|---|---|---|
| Local dev (fake server / smtp4dev / Papercut) | `localhost` | 2525 / 25 | `None` or `StartTls` + pin | `None` | the fake server prints its certificate pin |
| Internal company relay | `smtp.corp.local` | 25 / 587 | `StartTls` | `None` (IP allow-list) or `Login` | private CA → `PinnedCertificateThumbprint` |
| Gmail | `smtp.gmail.com` | 587 / 465 | `StartTls` / `ImplicitTls` | `Plain` or `Login` | requires 2-Step Verification + an **App Password**; ~2 000 msgs/day limit |
| Microsoft 365 | `smtp.office365.com` | 587 | `StartTls` | `Login` | SMTP AUTH must be enabled for the mailbox; tenants may require OAuth (XOAUTH2 = one new `ISmtpAuthenticator`) |
| Hosting provider | e.g. `mail.example.com` | 465 / 587 | `ImplicitTls` / `StartTls` | `Login` | |

## 4. Running locally

```powershell
dotnet user-secrets --project src/SmtpEngine.API    set "SmtpEngine:Security:CredentialEncryption:Keys:k1" "<key>"
dotnet user-secrets --project src/SmtpEngine.Worker set "SmtpEngine:Security:CredentialEncryption:Keys:k1" "<key>"
dotnet run --project src/SmtpEngine.API
dotnet run --project src/SmtpEngine.Worker
dotnet run --project tests/SmtpEngine.FakeSmtpServer -- --port 2525 --scenario normal
```

Multiple workers: start the Worker project twice (or set `SmtpEngine__Queue__WorkerCount=3`); each attempt records the
`WorkerId`, so the distribution is visible in `/api/emails/{id}/attempts`.

## 5. Docker

```bash
cp .env.example .env              # set SA password + encryption key
docker compose up --build         # sqlserver, api (http://localhost:8080/swagger), worker x2, fake-smtp
```

The compose file builds `src/SmtpEngine.API/Dockerfile` and `src/SmtpEngine.Worker/Dockerfile` (multi-stage, non-root
runtime image). The fake SMTP server is reachable from the containers as host `fake-smtp`, port 2525.

## 6. Production checklist

* SQL Server with the migration applied (or `ApplyMigrationsOnStartup` for a single deployer).
* Encryption keys and API key hashes from a secret store; development keys removed.
* `MessageIdDomain` = your sending domain; SPF / DKIM / DMARC configured at the DNS / relay level.
* `LeaseDurationSeconds` > `ConnectionTimeout + CommandTimeout × (commands per message)`.
* Health check `/health` wired to the orchestrator; logs shipped centrally (transcripts are redacted).
* Monitor `/api/monitoring/summary` for `Unknown`, `DeadLettered`, `ConnectionFailures`, `AuthenticationFailures`.
