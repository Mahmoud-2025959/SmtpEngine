# Review questions – answers with pointers to the code

### 1. What happens after opening a TCP connection to an SMTP server?
The client **waits**: the server speaks first with a greeting (`220 host ESMTP …`). Anything else (e.g. `554` "no
service") ends the session. With implicit TLS (port 465) the TLS handshake happens first and the greeting arrives over TLS.
Then the client identifies itself with EHLO and learns the server's extensions.
→ `SmtpConnection.OpenAsync`, `SmtpClientSession.OpenAsync`, test T01.

### 2. Difference between HELO and EHLO?
`HELO` is the original RFC 821 greeting: one-line `250`, no extensions. `EHLO` (Extended SMTP) gets a multiline `250`
listing capabilities: `SIZE`, `STARTTLS`, `AUTH PLAIN LOGIN`, `PIPELINING`, `8BITMIME`, `SMTPUTF8`, … Without EHLO there is
no STARTTLS and no AUTH. The engine sends EHLO and falls back to HELO only when the server answers 500/502/504.
→ `HelloAsync`, `SmtpCapabilities`, tests T02, `HeloFallback_WhenServerRejectsEhlo`.

### 3. Why is STARTTLS important?
Port 25/587 sessions start in plaintext. STARTTLS upgrades the same TCP connection to TLS so that credentials (AUTH) and
content are encrypted and the server is authenticated by its certificate. Pitfalls handled: a man-in-the-middle can strip
`STARTTLS` from the EHLO reply → with `TlsMode = StartTls` the engine **fails** instead of continuing in plaintext; bytes
injected before the handshake are rejected; capabilities are re-learned with a second EHLO after TLS (RFC 3207); the
certificate is always validated (optional pin for private CAs, never disabled).
→ `StartTlsAsync`, `TlsCertificateValidator`, `SmtpLineReader.SwitchStream`, tests T04, T05.

### 4. How does SMTP authentication work?
SASL over SMTP (RFC 4954), after TLS. **PLAIN**: `AUTH PLAIN base64("\0user\0password")` → `235`. **LOGIN**: `AUTH LOGIN`
→ `334 VXNlcm5hbWU6` ("Username:") → base64(user) → `334 UGFzc3dvcmQ6` ("Password:") → base64(password) → `235`.
Base64 is encoding, not encryption – that is why the engine refuses AUTH without TLS. `535` = bad credentials (never retried).
Passwords are AES-GCM encrypted at rest, decrypted only for the session, and written to transcripts as `<redacted>`.
→ `PlainAuthenticator`, `LoginAuthenticator`, tests T06, T07.

### 5. SMTP acceptance vs actual delivery?
`250` after the end of DATA means *this* server accepted responsibility for the message. After that it may relay it to
other servers, filter it as spam, put it in quarantine, or bounce it later (a DSN to the envelope sender). The client sees
none of that. So the engine reports `Accepted` – never "Delivered" – and says so in the status description. Real delivery
evidence would need DSN processing, bounce mailbox parsing or provider webhooks (out of scope, possible extension).
→ `EmailStatus.Accepted`, `DeliveryStatusDescriptions`.

### 6. Why does SMTP use response codes?
They are machine-readable and language-independent. The first digit is the class: 2 success, 3 "send more" (354, 334),
4 transient failure (try later), 5 permanent failure (do not retry). The second digit is the category (syntax,
connection, mail system), and enhanced status codes (`5.1.1` = bad mailbox, `4.2.0`, `5.7.8` auth) add detail. The engine
validates the code after **every** command before proceeding and classifies failures in one place.
→ `SmtpResponseParser`, `SmtpCommandExecutor.ExpectAsync`, `SmtpErrorClassifier`, test T03.

### 7. What happens if the connection drops after DATA?
Depends on *when*:
* after `DATA` but before the end marker `CRLF.CRLF` is sent → the server must discard the partial message → safe to retry (Network);
* after the end marker, before the reply → the server may already have accepted it → **Unknown**: not retried
  automatically, visible in monitoring, manual retry needs `acceptPossibleDuplicate=true`.
The engine persists a **commit point** right before sending the end marker, so even a worker crash is classified correctly
by lease recovery. After the commit point, cancellation is ignored so a shutdown does not create unknown outcomes.
→ `SmtpClientSession.SendMailAsync`, `IDeliveryCheckpoint`, `LeaseRecoveryService`, tests T16, T25.

### 8. How do you avoid duplicate emails during retries?
Idempotency key (unique index) for client resubmissions; one queue row per message; atomic claim with lease token so two
workers never send the same message; final-state check before sending; per-recipient status so only deferred recipients
are retried; commit point + `Unknown` so nothing is retried after possible acceptance; constant `Message-ID` for
downstream de-duplication. → docs/delivery-reliability.md §6, tests T19, T25.

### 9. How do MIME boundaries work?
A `multipart/*` body is split by a boundary declared in `Content-Type: multipart/mixed; boundary="…"`. Each part starts
with `--boundary` on its own line, has its own headers and body, and the last part is followed by `--boundary--`.
Parts can nest (mixed › related › alternative). The boundary must not appear in the content: ours is
`=_SmtpEngine_` + 32 random hex chars, and since every body is base64 (whose alphabet has neither `=_` combination nor
`_`), a collision is impossible. → `MimeMultipart`, tests T10, T11, `Boundaries_AreUniqueAndNeverAppearInsideEncodedContent`.

### 10. How are attachments encoded?
SMTP is a 7-bit line protocol with line-length limits, so binary data is **base64** encoded (3 bytes → 4 ASCII chars, ~33 %
larger), wrapped at 76 characters, `Content-Transfer-Encoding: base64`, with `Content-Disposition: attachment; filename=…`
(RFC 2231 for non-ASCII names) and a media type. Inline images use `Content-Disposition: inline` and a `Content-ID`
referenced from HTML as `cid:…`. → `MimeLeaf`, `MimeWriter.WriteBase64`, test T11.

### 11. Transient vs permanent errors?
Transient (4xx, plus network failures before the commit point): the same message may succeed later – mailbox busy (450),
local error (451), storage (452), service closing (421). Retried with exponential backoff and jitter, then dead-lettered.
Permanent (5xx): retrying cannot help – unknown user (550), size (552), policy (554); finalized as `Rejected`.
Authentication (535…) and configuration problems (certificate, missing STARTTLS) are also never retried automatically.
→ `SmtpErrorClassifier`, `ExponentialBackoffRetryPolicy`, tests T13, T14, T17, T18, T20.

### 12. How do you safely manage concurrent SMTP connections?
A pool per configuration with a semaphore of `MaxConcurrentConnections` (and a global cap); sessions are created only
when no idle one exists, so open sessions never exceed the server limit. A session is used by one transaction at a time
(lease), reused only in a clean state (after `250` or a successful `RSET`), health-checked with `NOOP` after idling,
expired after the idle timeout, retired after N messages, and always disposed (`await using`). A per-configuration rate
limiter respects provider quotas. → `SmtpConnectionPool`, docs/connection-management.md, tests T22, `ConnectionPool_*`.
