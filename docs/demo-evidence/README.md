# Demo rehearsal evidence

Produced by `scripts/demo-rehearsal.ps1` on 2026-12-03 (Windows, SQL Server LocalDB, API + **two** Worker processes,
five fake SMTP servers: normal / tempfail-once / permfail / drop-after-data / latency).

**Result: 26 checks passed, 0 failed** – see [`checks.txt`](checks.txt).

| Demo requirement | Evidence |
|---|---|
| Direct SMTP connection without MailKit | `transcript-validate-login.txt`, `transcript-send-html.txt` (raw protocol from our client) |
| Command/response sequence with sensitive data redacted | `transcript-*.txt` – AUTH answers are `<redacted>` |
| AUTH LOGIN / AUTH PLAIN | `transcript-validate-login.txt`, `transcript-validate-plain.txt`; wrong password → 535 (checks.txt) |
| HTML e-mail with attachment | `status-html.json`, `transcript-send-html.txt` (MAIL FROM, RCPT TO incl. BCC, DATA, 250) |
| Arabic / UTF-8 e-mail | checks.txt "Arabic/UTF-8 message accepted"; real Gmail test in `../test-results/real-provider.trx` |
| 450 → retry worker processes it | `status-450-first.json` (RetryScheduled, nextAttemptAtUtc) → `status-450-final.json` (Accepted, attempts 450 then 250) |
| 550 not retried | `status-550.json` (Rejected, Permanent, 1 attempt, no next attempt) |
| Connection loss during delivery | `status-unknown.json` (Unknown, commitPointReached = true); manual retry without confirmation → 409 |
| Multiple workers | `bulk-worker-distribution.json` (40 messages split 19 / 21 between two worker processes, one attempt each) |
| Credentials encrypted, never in logs | checks.txt: DB column `v1:k1:…`, API returns only `hasPassword`, no password (plain or base64) in any log |
| Monitoring | `monitoring-summary.json`, `monitoring-response-codes.json`, `monitoring-configuration-health.json` |

Timing on loopback after the run: average SMTP attempt ≈ 96 ms; each worker opened 7 connections and reused them 16–18 times.
