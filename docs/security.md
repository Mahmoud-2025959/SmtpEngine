# Security implementation

## 1. TLS

| Control | Implementation |
|---|---|
| Certificate validation | `SslStream` with the OS chain + host-name validation (`TargetHost = Host`). Revocation checked online (`Transport:CheckCertificateRevocation`). There is **no** "accept any certificate" switch anywhere. |
| Private CA / self-signed internal servers | Optional `PinnedCertificateThumbprint` (SHA-256). An untrusted chain is tolerated **only** if the presented certificate matches the pin exactly, the host name matches and the certificate is within its validity period (`TlsCertificateValidator`). |
| No silent downgrade | `TlsMode = StartTls` fails with `TlsNotSupportedByServer` if STARTTLS is not advertised; it never continues in plaintext. |
| STARTTLS injection | Any bytes buffered after the `220` and before the handshake abort the session (`SmtpLineReader.SwitchStream`). |
| Protocols | `SslProtocols.None` = the OS default (TLS 1.2 / 1.3); no legacy protocol is forced on. |
| Tests | T04 (STARTTLS + implicit TLS), T05 (untrusted certificate, wrong pin), `T07_StartTlsRequiredButNotAdvertised`. |

## 2. Credentials

* **At rest**: AES-256-GCM (`AesGcmCredentialProtector`), random 96-bit nonce per value, 128-bit tag, key id bound as
  associated data. Stored format `v1:{keyId}:{base64(nonce‖tag‖ciphertext)}`. Tampering → `CryptographicException`.
* **Keys** come from configuration providers that are *not* committed: user-secrets in development, environment
  variables / a secret store (Azure Key Vault, Docker/K8s secrets) in production:
  `SmtpEngine__Security__CredentialEncryption__Keys__k1=<base64 32 bytes>`. Startup fails if the active key is
  missing or not 256 bits.
* **Rotation**: add `k2`, set `ActiveKeyId = k2`; old values (prefixed `v1:k1:`) still decrypt; re-save to re-encrypt.
* **In memory**: decrypted only in `SmtpEndpointFactory` when a session is opened; `SmtpCredentials.ToString()` masks
  the password; plaintext buffers are zeroed after encryption/decryption.
* **Never returned**: API DTOs expose `HasPassword` only; `PUT /password` is write-only.
* **Different credentials per configuration** – each configuration has its own username / encrypted password; T23 proves
  a message for configuration B authenticates as B's user on B's server.
* **TLS before credentials** – enforced twice: the domain refuses `AuthMechanism != None` with `TlsMode = None`, and the
  session refuses to send AUTH unless the stream is actually TLS (`InsecureAuthenticationRefused`).

## 3. Logs and transcripts never contain secrets

* Authenticators pass a redacted transcript line for every credential-bearing command: `AUTH PLAIN <redacted>`,
  `<redacted>` for both LOGIN answers. The connection records the redacted form; the real bytes are only written to the socket.
* Message content is summarized in the transcript (`<message content: N bytes, dot-stuffed>`), never copied.
* Tests: `T06_*` (no password / base64 password / base64 username in transcript), `Credentials_AreNeverWrittenToLogsOrTranscripts`
  (captures **every** log line of a full send + retry and asserts neither the password nor its base64 appear),
  `AuditLog_RecordsConfigurationAndMessageEventsWithoutSecrets`.

## 4. Input validation, header and SMTP injection

| Threat | Protection |
|---|---|
| CRLF in subject / display names / header values → extra headers (`Bcc:` injection) | `Guard.NoLineBreaks` in the domain, request validator reports it, MIME encoder re-checks every value (defence in depth). |
| CRLF in addresses → SMTP command smuggling (`RCPT TO:<a>\r\nRCPT TO:<b>`) | `EmailAddress` accepts only dot-atom local parts and IDNA domains; `<`, `>`, spaces, CR/LF/NUL rejected. |
| Overriding structural headers (`From`, `Content-Type`, `Bcc`, `DKIM-Signature`, …) | `ReservedHeaders` list; custom header names must be RFC 5322 `ftext`. |
| Header injection through file names / Content-ID | file names stripped of paths, CR/LF rejected, RFC 2231 encoding; Content-ID characters restricted. |
| Sender spoofing (From set to another organisation's address) | `Messages:RestrictFromToSenderDomain` (default on): a request may override From only within the configuration sender's domain. |
| BCC disclosure | BCC recipients only in the envelope, never in headers (test `T09_BccRecipients_AreNeverWrittenToHeaders`). |
| Tests | `T21_*` (subject, custom headers, reserved headers, addresses, display names). |

## 5. Attachments

* Count, per-file size and total size limits (`SmtpEngine:Messages`); message size vs configuration limit; server `SIZE`.
* Blocked extensions (`.exe`, `.js`, `.ps1`, `.vbs`, `.scr`, …).
* Content inspection: declared type must match the file signature for PNG / JPEG / GIF / BMP / WEBP / PDF / ZIP / OOXML;
  real Windows PE and ELF executables are refused whatever they claim to be (`AttachmentContentInspector`).
* Inline attachments must be images and need a unique Content-ID.
* SHA-256 of every attachment is stored for auditing.

## 6. API security

* **Authentication**: `X-Api-Key`; only SHA-256 hashes of keys are configured; comparison is constant time.
* **Authorization**: roles `Admin` (configurations, DLQ, retries, transcripts, audit), `Sender` (send, status, cancel),
  `Monitor` (read-only monitoring). Configuration access requires `Admin` ("secure configuration access").
* **Rate limiting**: fixed window per API client on the submission endpoints (`SmtpEngine:Api:RateLimit`); `429` when exceeded.
  Delivery itself is throttled per SMTP configuration (`MaxMessagesPerMinute`).
* **Errors**: RFC 7807 problem details; no stack traces; crypto failures return a generic message.
* **Audit log**: configuration created / updated / password changed / enabled / disabled / validated; message queued,
  accepted, rejected, failed, retry scheduled, dead-lettered, unknown outcome, cancelled, manually retried, requeued,
  duplicate submission, abandoned attempt recovered — each with actor (`api:<client>` or `worker:<id>`) and time.

## 7. Development keys

`appsettings.Development.json` contains hashes of two **development-only** API keys (`dev-admin-key-change-me`,
`dev-sender-key-change-me`). Production configuration ships with an empty key list; real keys are added through
secrets. Generate a hash with PowerShell:

```powershell
$k = "<your new key>"; -join ([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($k)) | % { $_.ToString("X2") })
```
