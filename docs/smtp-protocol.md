# SMTP protocol implementation

## 1. Successful delivery – sequence

```mermaid
sequenceDiagram
    autonumber
    participant W as Worker (SmtpClientSession)
    participant S as SMTP server
    W->>S: TCP connect (ConnectionTimeout)
    S-->>W: 220 mx.example.test ESMTP ready
    W->>S: EHLO worker01.smtp-engine.local
    S-->>W: 250-… 250-SIZE 10485760 250-STARTTLS 250 AUTH PLAIN LOGIN
    W->>S: STARTTLS
    S-->>W: 220 2.0.0 Ready to start TLS
    Note over W,S: TLS handshake – certificate chain + host name validated (or SHA-256 pin)
    W->>S: EHLO worker01.smtp-engine.local   (capabilities re-learned over TLS)
    S-->>W: 250-… 250 AUTH PLAIN LOGIN
    W->>S: AUTH LOGIN
    S-->>W: 334 VXNlcm5hbWU6  ("Username:")
    W->>S: base64(username)  [redacted in transcript]
    S-->>W: 334 UGFzc3dvcmQ6  ("Password:")
    W->>S: base64(password)  [redacted in transcript]
    S-->>W: 235 2.7.0 Authentication successful
    W->>S: MAIL FROM:<engine@example.test> SIZE=2002
    S-->>W: 250 2.1.0 Sender OK
    W->>S: RCPT TO:<alice@example.org>
    S-->>W: 250 2.1.5 Recipient OK
    W->>S: RCPT TO:<bob@example.org>
    S-->>W: 250 2.1.5 Recipient OK
    W->>S: DATA
    S-->>W: 354 Start mail input; end with <CRLF>.<CRLF>
    W->>S: message bytes (CRLF-normalized, dot-stuffed)
    Note over W: persist COMMIT POINT (attempt row) ← before the end marker
    W->>S: .
    S-->>W: 250 2.0.0 OK queued as …   → status Accepted (not "delivered")
    Note over W,S: connection returned to the pool (next message starts at MAIL FROM)<br/>or QUIT → 221 when it is closed
```

## 2. The real transcript

Produced by the engine against the fake server (`GET /api/emails/{id}/attempts?includeTranscript=true` returns the same format):

```text
[0000.016s] *  Connecting to localhost:42429 (StartTls)
[0000.053s] S: 220 mx.example.test ESMTP FakeSmtpServer ready
[0000.056s] C: EHLO worker01.smtp-engine.local
[0000.062s] S: 250-mx.example.test greets worker01.smtp-engine.local
[0000.062s] S: 250-PIPELINING
[0000.062s] S: 250-SIZE 10485760
[0000.062s] S: 250-8BITMIME
[0000.062s] S: 250-ENHANCEDSTATUSCODES
[0000.062s] S: 250-STARTTLS
[0000.062s] S: 250 AUTH PLAIN LOGIN
[0000.064s] C: STARTTLS
[0000.067s] S: 220 2.0.0 Ready to start TLS
[0000.340s] *  TLS established (Tls13, TLS_AES_256_GCM_SHA384); certificate subject: CN=localhost
[0000.340s] C: EHLO worker01.smtp-engine.local
[0000.343s] S: 250-mx.example.test greets worker01.smtp-engine.local
[0000.343s] S: 250-PIPELINING
[0000.343s] S: 250-SIZE 10485760
[0000.343s] S: 250-8BITMIME
[0000.343s] S: 250-ENHANCEDSTATUSCODES
[0000.343s] S: 250 AUTH PLAIN LOGIN
[0000.347s] C: AUTH LOGIN
[0000.350s] S: 334 VXNlcm5hbWU6
[0000.351s] C: <redacted>
[0000.353s] S: 334 UGFzc3dvcmQ6
[0000.353s] C: <redacted>
[0000.355s] S: 235 2.7.0 Authentication successful
[0000.358s] C: MAIL FROM:<engine@example.test> SIZE=2002
[0000.361s] S: 250 2.1.0 Sender OK
[0000.362s] C: RCPT TO:<alice@example.org>
[0000.365s] S: 250 2.1.5 Recipient OK
[0000.365s] C: RCPT TO:<bob@example.org>
[0000.366s] S: 250 2.1.5 Recipient OK
[0000.366s] C: DATA
[0000.373s] S: 354 Start mail input; end with <CRLF>.<CRLF>
[0000.374s] C: <message content: 2002 bytes, dot-stuffed>
[0000.376s] C: .
[0000.378s] S: 250 2.0.0 OK queued as FAKE000001
```

With connection reuse, the next message on the same session starts directly at `MAIL FROM`:

```text
[0000.001s] *  Reusing pooled connection (idle 0.0s, 1 transaction(s) so far, TLS: Tls13)
[0000.001s] C: MAIL FROM:<a@x.test> SIZE=37
…
```

## 3. Step by step

| Step | What the code does | Where |
|---|---|---|
| TCP connect | `TcpClient.ConnectAsync` bounded by `ConnectionTimeout`; DNS / refused / timeout mapped to `HostNotFound` / `ConnectionRefused` / `Timeout`. | `SmtpConnection.OpenAsync` |
| Implicit TLS (465) | TLS handshake **before** reading the greeting. | `SmtpConnection.NegotiateTlsAsync` |
| Greeting | Must be `220`; `554` or anything else ends the session (Configuration). | `SmtpClientSession.OpenAsync` |
| EHLO | Parses capabilities (`SIZE`, `STARTTLS`, `AUTH`, `PIPELINING`, `SMTPUTF8`; merges legacy `AUTH=`). On `500/502/504` falls back to `HELO` (no extensions). | `HelloAsync`, `SmtpCapabilities` |
| STARTTLS | Required if `TlsMode = StartTls`: fails with `TlsNotSupportedByServer` if not advertised (no silent downgrade). After `220` the line buffer must be empty (defence against STARTTLS response injection), then `SslStream` handshake, then **EHLO again** (RFC 3207 §4.2). | `StartTlsAsync`, `SmtpLineReader.SwitchStream` |
| AUTH | Refused unless TLS is active (`InsecureAuthenticationRefused`). Mechanism must be advertised. PLAIN sends `\0user\0pass` base64 as initial response; LOGIN answers the two `334` prompts. Transcript lines carrying credentials are written as `<redacted>`. | `PlainAuthenticator`, `LoginAuthenticator` |
| Size check | Message larger than the configuration limit or the server's `SIZE` → `MessageTooLarge` before MAIL FROM (nothing transmitted). | `EnsureSizeAllowed` |
| MAIL FROM | `MAIL FROM:<addr> SIZE=n` (SIZE only when advertised); `250` required. | `BuildMailFrom` |
| RCPT TO | One per pending recipient; replies recorded per recipient. If none is accepted → `RSET` and `AllRecipientsRejected`. `421` aborts. | `SendRecipientsAsync` |
| DATA | `354` required; content CRLF-normalized and dot-stuffed (`SmtpDataEncoder`); commit point persisted; `.` sent; final reply read **ignoring cancellation** (only the command timeout applies). | `SendMailAsync` |
| RSET | After a negative reply in a transaction the session is reset and returned to the pool. | `SmtpTransport.TryRecoverSessionAsync` |
| NOOP | Health check of a pooled session idle for more than `HealthCheckAfterIdleSeconds`. | `SmtpConnectionPool.TryTakeIdleAsync` |
| QUIT | When a session is closed (pool eviction, not reusable, probe). Best effort. | `QuitAsync` |

## 4. Reply parsing

* Every line must start with a 3-digit code in 200–599 followed by `-` (more lines), a space, or end of line (last line).
* All lines of a multiline reply must carry the same code; violations → `ProtocolViolation`.
* An enhanced status code (`x.y.z`, RFC 3463) is extracted only when its class digit matches the reply class.
* Limits: 200 lines per reply, 8 KiB per line (configurable) – a hostile server cannot exhaust memory.

## 5. Dot-stuffing

A line that starts with `.` is sent as `..`; the server strips the extra dot. Bare `LF` / `CR` are normalized to
`CRLF`, and the content always ends with `CRLF` so that `.` `CRLF` terminates DATA. Covered by
`DotStuffing_EncoderDoublesLeadingDotsAndNormalizesLineEndings` and a round-trip test through the fake server.

## 6. Reply codes → classification

| Code | Meaning | Category | Action |
|---|---|---|---|
| 220 / 221 / 235 / 250 / 334 / 354 | expected positive replies | — | continue |
| 421 | service closing | Transient | retry, session discarded |
| 450 / 451 / 452 / 454 | mailbox busy, local error, storage, TLS/auth temporarily unavailable | Transient | retry with backoff |
| 500 / 501 / 502 / 503 / 504 before MAIL FROM | server does not accept our session setup | Configuration | no retry |
| 500 / 501 / 503 / 550 / 551 / 552 / 553 / 554 in the transaction | rejected | Permanent | no retry (`Rejected`) |
| 530 / 534 / 535 / 538 | authentication required / too weak / invalid / encryption required | Authentication | no retry (`Failed`) |
| timeout, reset, refused, DNS **before** the end marker | network | Network | retry with backoff |
| timeout or reset **after** the end marker | outcome unknown | UnknownOutcome | **never automatic**; manual review |
| invalid / untrusted certificate, STARTTLS missing, AUTH mechanism missing, AUTH over plaintext | configuration | Configuration | no retry |
