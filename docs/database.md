# Database design

SQL Server in production, SQLite for integration tests (same EF Core model; all check constraints and filtered
indexes use syntax both accept). All timestamps are UTC (`DateTime` with a UTC value converter).

## ERD

```mermaid
erDiagram
    SmtpConfigurations ||--o{ EmailMessages : "sends via"
    SmtpConfigurations ||--o{ EmailDeliveryAttempts : "used by"
    EmailMessages ||--o{ EmailRecipients : has
    EmailMessages ||--o{ EmailAttachments : has
    EmailMessages ||--o{ EmailDeliveryAttempts : "attempted by"
    EmailMessages ||--|| EmailQueue : "scheduled by"
    EmailMessages ||--o{ DeadLetterMessages : "dead-lettered as"
    EmailMessages ||..o{ EmailAuditLogs : "audited (EntityId)"
    SmtpConfigurations ||..o{ EmailAuditLogs : "audited (EntityId)"

    SmtpConfigurations {
        uniqueidentifier Id PK
        nvarchar100 Name UK
        nvarchar255 Host
        int Port "CK 1..65535"
        nvarchar255 Username
        nvarchar1024 EncryptedPassword "AES-256-GCM v1:keyId:payload"
        int TlsMode "CK 0 None,1 StartTls,2 Implicit"
        int AuthMechanism "CK 0 None,1 Plain,2 Login"
        int ConnectionTimeoutSeconds
        int CommandTimeoutSeconds
        nvarchar254 SenderAddress
        nvarchar200 SenderDisplayName
        bigint MaxMessageSizeBytes
        int MaxConcurrentConnections
        int MaxMessagesPerConnection
        int IdleConnectionTimeoutSeconds
        int MaxMessagesPerMinute
        nvarchar255 ClientHostName
        nvarchar128 PinnedCertificateThumbprint
        bit IsEnabled
        datetime2 LastValidatedAtUtc
        bit LastValidationSucceeded
        nvarchar2000 LastValidationError
        datetime2 CreatedAtUtc
        datetime2 UpdatedAtUtc
    }
    EmailMessages {
        uniqueidentifier Id PK
        uniqueidentifier SmtpConfigurationId FK
        nvarchar100 IdempotencyKey "UK filtered (NOT NULL)"
        nvarchar254 FromAddress
        nvarchar200 FromDisplayName
        nvarchar254 ReplyToAddress
        nvarchar998 Subject
        nvarcharmax TextBody
        nvarcharmax HtmlBody
        nvarcharmax Headers "JSON custom headers"
        int Status "CK 0..9"
        nvarchar300 MessageIdHeader
        int LastSmtpCode
        int LastErrorCategory
        nvarchar2000 LastError
        datetime2 AcceptedAtUtc
        datetime2 CompletedAtUtc
        datetime2 CreatedAtUtc
        datetime2 UpdatedAtUtc
    }
    EmailRecipients {
        uniqueidentifier Id PK
        uniqueidentifier EmailMessageId FK
        nvarchar254 Address
        nvarchar200 DisplayName
        int Kind "To/Cc/Bcc"
        int Status "Pending/Accepted/Rejected/Deferred"
        int LastSmtpCode
        nvarchar2000 LastSmtpResponse
    }
    EmailAttachments {
        uniqueidentifier Id PK
        uniqueidentifier EmailMessageId FK
        nvarchar255 FileName
        nvarchar127 ContentType
        varbinarymax Content
        bigint SizeBytes "CK > 0"
        nchar64 Sha256
        bit IsInline
        nvarchar250 ContentId
    }
    EmailDeliveryAttempts {
        uniqueidentifier Id PK
        uniqueidentifier EmailMessageId FK
        uniqueidentifier SmtpConfigurationId FK
        int AttemptNumber "UK with EmailMessageId"
        nvarchar100 WorkerId
        datetime2 StartedAtUtc
        datetime2 CommitPointReachedAtUtc
        datetime2 CompletedAtUtc
        bigint DurationMilliseconds
        int Outcome
        int ErrorCategory
        int SmtpCode
        nvarchar16 EnhancedStatusCode
        nvarchar2000 SmtpResponse
        nvarchar2000 ErrorMessage
        nvarcharmax Transcript "redacted"
    }
    EmailQueue {
        uniqueidentifier Id PK
        uniqueidentifier EmailMessageId "FK, UK"
        int Status "Pending/Processing/Completed"
        datetime2 AvailableAtUtc
        int ClaimCount
        nvarchar100 LeaseOwner
        uniqueidentifier LeaseToken
        datetime2 LeaseExpiresAtUtc
        uniqueidentifier ConcurrencyStamp "concurrency token"
    }
    DeadLetterMessages {
        uniqueidentifier Id PK
        uniqueidentifier EmailMessageId "FK, UK filtered (active)"
        uniqueidentifier SmtpConfigurationId
        nvarchar2000 Reason
        int ErrorCategory
        int LastSmtpCode
        int AttemptCount
        datetime2 DeadLetteredAtUtc
        datetime2 RequeuedAtUtc
        nvarchar100 RequeuedBy
    }
    EmailAuditLogs {
        uniqueidentifier Id PK
        int Action
        nvarchar50 EntityType
        uniqueidentifier EntityId
        nvarchar100 Actor
        nvarchar2000 Details
        datetime2 OccurredAtUtc
    }
```

## Indexes and why

| Table | Index | Serves |
|---|---|---|
| EmailQueue | `(Status, AvailableAtUtc)` | the claim query: due pending rows in order |
| EmailQueue | `(Status, LeaseExpiresAtUtc)` | lease recovery: expired processing rows |
| EmailQueue | `EmailMessageId` **unique** | one queue row per message (no double enqueue) |
| EmailQueue | `LeaseToken` | reading back the rows a worker just claimed |
| EmailMessages | `IdempotencyKey` **unique, filtered `IS NOT NULL`** | idempotent submission |
| EmailMessages | `(Status, CreatedAtUtc)`, `(SmtpConfigurationId, CreatedAtUtc)`, `CreatedAtUtc` | monitoring filters by status / configuration / date |
| EmailRecipients | `EmailMessageId`, `Address` | joins, recipient filter |
| EmailDeliveryAttempts | `(EmailMessageId, AttemptNumber)` **unique** | retry tracking integrity |
| EmailDeliveryAttempts | `(SmtpConfigurationId, StartedAtUtc)`, `StartedAtUtc`, `SmtpCode` | SMTP timing, response-code and health reports |
| DeadLetterMessages | `EmailMessageId` **unique, filtered `RequeuedAtUtc IS NULL`** | at most one active DLQ entry per message |
| SmtpConfigurations | `Name` **unique** | human-friendly lookup / default configuration |
| EmailAuditLogs | `(EntityId, OccurredAtUtc)`, `OccurredAtUtc`, `Action` | audit search |

## Constraints

* Status / enum columns have `CHECK` constraints with their allowed values.
* `CK_SmtpConfigurations_CredentialsNeedTls`: a configuration with an AUTH mechanism must have TLS and an encrypted password.
* `CK_EmailQueue_Lease`: a `Processing` row must carry lease owner, token and expiry.
* `CK_EmailMessages_Body`: text or HTML body required.
* FKs: children cascade from `EmailMessages`; configurations are `RESTRICT` (history must not disappear).

## Important decisions

1. **Queue separate from messages** – the hot table that workers poll stays narrow and indexed for the claim query;
   message bodies and attachments are only read by the worker that won the claim.
2. **Atomic claim by conditional UPDATE + lease token** – no long transactions or table locks; works identically on SQL
   Server and SQLite; crashed workers are detected by lease expiry.
3. **Optimistic concurrency on the queue row** (`ConcurrencyStamp`, changed by every modification including the claim)
   – an API cancel racing with a claim fails with 409 instead of silently winning.
4. **Attempts are rows, not counters** – every attempt keeps its outcome, SMTP code, timing, worker id, commit point
   and redacted transcript: the delivery history is auditable and powers the monitoring endpoints.
5. **Commit point column** – `CommitPointReachedAtUtc` is what makes crash recovery and the unknown-outcome rule safe.
6. **Credentials** – only the AES-GCM envelope is stored; no column ever holds a plaintext password.
7. **Custom headers as JSON** – a value collection owned by the message, never queried independently.
8. **Attachments in the database** (bounded by size limits) – the message is self-contained and every retry sends the
   identical bytes; a blob store can replace `Content` later without changing the domain.

## Migrations

The initial migration is in `src/SmtpEngine.Persistence/Migrations` (`InitialCreate`) and the reviewable SQL Server script in
[`database/schema.sql`](database/schema.sql). `scripts/verify.ps1` regenerates the script, builds and runs all tests.

```bash
dotnet tool restore                       # dotnet-ef 8.0.11 from .config/dotnet-tools.json
dotnet tool run dotnet-ef migrations add InitialCreate --project src/SmtpEngine.Persistence --output-dir Migrations
dotnet tool run dotnet-ef database update --project src/SmtpEngine.Persistence      # or ApplyMigrationsOnStartup = true
dotnet tool run dotnet-ef migrations script --project src/SmtpEngine.Persistence -o docs/database/schema.sql   # reviewable SQL
```
