# API

Base URL (dev): `https://localhost:7180` — Swagger UI at `/swagger`. All endpoints require `X-Api-Key`.
Enums are serialized as strings. Errors are RFC 7807 problem details (`400` validation with an `errors` array,
`404`, `409` invalid state / concurrent change, `429` rate limited).

## Emails

| Method | Route | Role | Description |
|---|---|---|---|
| POST | `/api/emails` | Sender | Validate, persist and queue one email → `202` `{ messageId, status, isDuplicate }` |
| POST | `/api/emails/bulk` | Sender | Array of requests; each validated independently → per-item results |
| GET | `/api/emails/{id}` | Sender | Delivery status, recipients, attempt summaries, next attempt time |
| GET | `/api/emails/{id}/attempts?includeTranscript=true` | Admin | Attempts with the redacted SMTP conversation |
| GET | `/api/emails?fromUtc=&toUtc=&smtpConfigurationId=&status=&recipient=&page=&pageSize=` | Monitor | Search |
| POST | `/api/emails/{id}/cancel` | Sender | Cancel while still queued (409 if a worker holds it) |
| POST | `/api/emails/{id}/retry?acceptPossibleDuplicate=false` | Admin | Manual retry (Failed / Rejected / DeadLettered / Unknown) |

### Send request

```json
{
  "smtpConfigurationId": "8a6c…",
  "from": { "address": "noreply@company.com", "name": "Company" },
  "replyTo": { "address": "support@company.com" },
  "to":  [ { "address": "alice@example.com", "name": "Alice" } ],
  "cc":  [ { "address": "bob@example.com" } ],
  "bcc": [ { "address": "audit@company.com" } ],
  "subject": "تقرير المشروع – December",
  "textBody": "Plain text version",
  "htmlBody": "<p>HTML version <img src=\"cid:logo\"></p>",
  "attachments": [
    { "fileName": "report.pdf", "contentType": "application/pdf", "content": "<base64>" },
    { "fileName": "logo.png", "contentType": "image/png", "content": "<base64>", "isInline": true, "contentId": "logo" }
  ],
  "headers": { "X-Campaign-Id": "dec-2026" },
  "idempotencyKey": "invoice-2026-000123"
}
```

`from` defaults to the configuration's sender; `smtpConfigurationId` defaults to `Messages:DefaultSmtpConfigurationName`.

### Status response

```json
{
  "messageId": "…",
  "status": "Accepted",
  "statusDescription": "Accepted by the SMTP server. This confirms hand-off to the server, not delivery to the recipient's inbox.",
  "isFinal": true,
  "attemptCount": 2,
  "lastSmtpCode": 250,
  "lastErrorCategory": "None",
  "recipients": [ { "address": "alice@example.com", "kind": "To", "status": "Accepted", "lastSmtpCode": 250 } ],
  "attempts": [
    { "attemptNumber": 1, "outcome": "TransientFailure", "errorCategory": "Transient", "smtpCode": 450, "commitPointReached": true },
    { "attemptNumber": 2, "outcome": "Accepted", "errorCategory": "None", "smtpCode": 250, "commitPointReached": true }
  ]
}
```

## SMTP configurations (Admin)

| Method | Route | Description |
|---|---|---|
| GET | `/api/smtp-configurations` | List (never includes passwords, only `hasPassword`) |
| GET | `/api/smtp-configurations/{id}` | One configuration |
| POST | `/api/smtp-configurations` | Create (password encrypted before storage) |
| PUT | `/api/smtp-configurations/{id}` | Update (omit `password` to keep it) |
| PUT | `/api/smtp-configurations/{id}/password` | `{ "password": "…" }` write-only |
| POST | `/api/smtp-configurations/{id}/enable` · `/disable` | Toggle; disabled configurations defer queued mail |
| POST | `/api/smtp-configurations/{id}/validate` | Connect → EHLO → STARTTLS → AUTH → QUIT; returns stage, capabilities, TLS protocol, redacted transcript |

```json
{
  "name": "gmail",
  "host": "smtp.gmail.com", "port": 587, "tlsMode": "StartTls",
  "authMechanism": "Login", "username": "me@gmail.com", "password": "<app password>",
  "senderAddress": "me@gmail.com", "senderDisplayName": "SMTP Engine",
  "connectionTimeoutSeconds": 30, "commandTimeoutSeconds": 60,
  "maxMessageSizeBytes": 26214400, "maxConcurrentConnections": 2, "maxMessagesPerConnection": 50,
  "idleConnectionTimeoutSeconds": 60, "maxMessagesPerMinute": 20,
  "clientHostName": null, "pinnedCertificateThumbprint": null
}
```

## Dead letter queue (Admin)

| Method | Route | Description |
|---|---|---|
| GET | `/api/dead-letters?fromUtc=&toUtc=&smtpConfigurationId=&includeRequeued=` | List |
| POST | `/api/dead-letters/{id}/requeue` | Put back in the queue |

## Monitoring (Monitor / Admin)

All accept `fromUtc`, `toUtc`, `smtpConfigurationId`, `status`, `recipient`.

| Route | Returns |
|---|---|
| `/api/monitoring/summary` | totals per status (queued, processing, pending retries, accepted, partially accepted, rejected, failed, unknown, cancelled, dead-lettered), active DLQ entries, total attempts, average SMTP processing time, connection failures, authentication failures |
| `/api/monitoring/response-codes` | SMTP reply codes returned by servers with their category and count |
| `/api/monitoring/configuration-health` | per configuration: enabled, last validation result/error, attempts, connection failures, average duration, last attempt |
| `/api/monitoring/connection-pool` | connections opened / reused / discarded, idle connections (this process) |

## Audit (Admin)

`GET /api/audit-logs?fromUtc=&toUtc=&action=&entityId=&page=&pageSize=`

## Health

`GET /health` – database connectivity.

## Engine API (in-process)

`IEmailDeliveryService` exposes exactly the operations of the task: `SendEmailAsync`, `SendBulkAsync`,
`ValidateSmtpConfigurationAsync`, `GetDeliveryStatusAsync`; `IEmailOperationsService` adds cancel, retry and DLQ requeue.
