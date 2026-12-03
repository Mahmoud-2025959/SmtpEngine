# Mandatory demonstration – script

> **Automated rehearsal:** `powershell -ExecutionPolicy Bypass -File scripts\demo-rehearsal.ps1` runs every step below end-to-end
> (5 fake servers, API, two workers, LocalDB) and prints PASS/FAIL per step. Last run: 26/26 – see [demo-evidence](demo-evidence/README.md).

All requests are in [`requests.http`](requests.http) (VS Code REST Client / Rider / Visual Studio). Dev API key:
`dev-admin-key-change-me` (header `X-Api-Key`). Terminals:

| # | Terminal | Command |
|---|---|---|
| A | Fake SMTP server | `dotnet run --project tests/SmtpEngine.FakeSmtpServer -- --port 2525 --scenario normal` (prints the certificate pin) |
| B | API | `dotnet run --project src/SmtpEngine.API` → https://localhost:7180/swagger |
| C | Worker 1 | `dotnet run --project src/SmtpEngine.Worker` |
| D | Worker 2 (step 9) | `dotnet run --project src/SmtpEngine.Worker` |

## 1. Connecting directly to an SMTP server without MailKit
* Show `src/SmtpEngine.Infrastructure/Smtp/Connection/SmtpConnection.cs` (`TcpClient`, `NetworkStream`, `SslStream`)
  and `Client/SmtpClientSession.cs` (EHLO / STARTTLS / AUTH / MAIL / RCPT / DATA).
* Show `ArchitectureTests.NoAssembly_ReferencesAReadyMadeSmtpOrMimeLibrary` and the csproj files: no SMTP package.

## 2. The SMTP command/response sequence, redacted
* `POST /api/smtp-configurations` – "fake-local" (localhost:2525, StartTls, Login, pin from terminal A).
* `POST /api/smtp-configurations/{id}/validate` → the `transcript` field shows greeting, EHLO, STARTTLS, TLS 1.3,
  EHLO again, `AUTH LOGIN`, `334` prompts and **`<redacted>`** answers, `235`, `QUIT`.
* Terminal A shows the server side of the same conversation.

## 3. AUTH LOGIN / AUTH PLAIN
* Step 2 uses LOGIN; update the configuration to `"authMechanism": "Plain"` and validate again → `AUTH PLAIN <redacted>`.
* Wrong password → validate returns stage `Authentication`, SMTP 535, category `Authentication`.

## 4. HTML e-mail with an attachment
* `POST /api/emails` (request "HTML + attachment") → `202` with `messageId`.
* Worker C logs the delivery; `GET /api/emails/{id}` → `Accepted` + "not delivery to the inbox" description.
* `GET /api/emails/{id}/attempts?includeTranscript=true` → `MAIL FROM … RCPT TO … DATA … <message content: N bytes> … . … 250`.
* Optional: against a real provider (Gmail app password) – open the received mail and show the attachment.

## 5. Arabic / UTF-8 e-mail
* `POST /api/emails` (request "Arabic") – Arabic subject, sender name, body and file name.
* Received message (real provider or fake server log): `Subject: =?UTF-8?B?…?=` folded lines, base64 UTF-8 body,
  `filename*=UTF-8''%D8…`. Test `T12_ArabicSubjectBodyAndNames_AreEncodedAsUtf8` proves the round trip.

## 6. SMTP 450 → retry worker processes it
* Restart terminal A with `--scenario tempfail-once`.
* Send a mail → status `RetryScheduled`, `lastSmtpCode 450`, `nextAttemptAtUtc` ≈ +30 s.
* Wait: the **same worker loop** claims it when due → `Accepted`, `attemptCount 2`
  (attempt 1 `TransientFailure 450`, attempt 2 `Accepted 250`). Audit log shows `MessageRetryScheduled` then `MessageAccepted`.
* Automated proof: `T17_TransientFailure_IsRetriedByTheWorkerAfterTheBackoff`.
* (`--scenario tempfail-always` with `MaxAttempts` 5 shows the message ending in the dead letter queue → `GET /api/dead-letters`,
  then `POST /api/dead-letters/{id}/requeue`.)

## 7. Permanent 550 → not retried
* `--scenario permfail` → status `Rejected`, category `Permanent`, one attempt, no `nextAttemptAtUtc`; it never comes back.
* Automated proof: `T18_PermanentFailure_IsNotRetried`.

## 8. Connection loss during delivery
* `--scenario drop-during-data` (server hangs up mid-body) → `RetryScheduled`, category `Network` (safe: the end marker was never sent)
  — or `Unknown` if the socket buffers had already taken the whole body (both are correct, never "Accepted").
* `--scenario drop-after-data` (server hangs up after receiving `.`) → status **`Unknown`**, `commitPointReached: true`,
  no automatic retry. `POST /api/emails/{id}/retry` → `409`; with `?acceptPossibleDuplicate=true` it is requeued (audited).
* Explain the commit point (docs/delivery-reliability.md §5).

## 9. Queue processing with multiple workers
* Start worker D (or set `SmtpEngine__Queue__WorkerCount=3`).
* `POST /api/emails/bulk` with 50 messages ("Bulk").
* `GET /api/emails?pageSize=50` → all `Accepted`; attempts show different `workerId`s; each message has exactly one attempt.
* `GET /api/monitoring/connection-pool` → few connections opened, many reused. Automated proof: T19 / T22.

## 10. Credentials encrypted, never in logs
* `GET /api/smtp-configurations/{id}` → `hasPassword: true`, no password field.
* SQL: `SELECT Name, Username, EncryptedPassword FROM SmtpConfigurations` → `v1:k1:…` ciphertext.
* Search the worker/API logs (LogTranscript = true in Development) for the password → nothing; AUTH lines are `<redacted>`.
* Automated proof: `Credentials_AreNeverWrittenToLogsOrTranscripts`, `T06_*`, `CredentialProtector_*`.

## Monitoring wrap-up
`GET /api/monitoring/summary`, `/response-codes`, `/configuration-health` — filter with `fromUtc`, `toUtc`,
`smtpConfigurationId`, `status`, `recipient`.
